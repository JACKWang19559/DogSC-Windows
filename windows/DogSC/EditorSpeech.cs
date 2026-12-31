using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace DogSC;

public sealed partial class EditorView
{
    private void ApplyCaptions(IReadOnlyList<Caption> cues, string origin)
    {
        if (_disposed) return;
        if (cues.Count == 0) { Status("没有找到有效字幕，已保留原字幕。", true); return; }
        if (!_project.SetCaptions(cues))
        {
            Status(_project.Captions.SequenceEqual(cues) ? "字幕与当前内容相同" : "时间或文字无效，已保留原字幕。");
            return;
        }
        _time = cues[0].Start;
        _selection = _project.ClipIndexAt(_time);
        _focusIndex = -1;
        EditApplied();
        RevealNeedle();
        Status($"{origin} {cues.Count} 条字幕，可用 Ctrl+Z 撤销");
    }

    private async void ReadSrt()
    {
        if (_disposed || IsBusy || _dialogOpen) return;
        StopPlayback();
        CancelTarget();
        IsBusy = true;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
            picker.FileTypeFilter.Add(".srt");
            InitializeWithWindow.Initialize(picker, _hwnd);
            var item = await picker.PickSingleFileAsync();
            if (item == null || _disposed) return;
            var duration = _project.TimelineDuration;
            var path = item.Path;
            var cues = await Task.Run(() =>
            {
                if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("SRT 文件超过 16 MB。");
                return SubRip.Parse(File.ReadAllText(path, new UTF8Encoding(false, true)), duration);
            });
            ApplyCaptions(cues, "已导入");
        }
        catch (DecoderFallbackException) { if (!_disposed) Status("请将字幕另存为 UTF-8 编码后重试。", true); }
        catch (Exception ex) { if (!_disposed) Status("字幕导入失败，" + ex.Message, true); }
        finally { IsBusy = false; }
    }

    private void WriteSrt()
    {
        if (_disposed || IsBusy || _project.Captions.Count == 0) return;
        StopPlayback();
        IsBusy = true;
        try
        {
            var name = EditorSaveDialog.Choose(_hwnd, Path.GetDirectoryName(_project.ProjectFile)!, _project.Name + ".srt", true);
            if (name == null || _disposed) return;
            if (!string.Equals(Path.GetExtension(name), ".srt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请使用 .srt 扩展名。");
            var text = SubRip.Format(_project.Captions, _project.CaptionStyle.Bilingual);
            var scratch = Path.Combine(Path.GetDirectoryName(name)!, $".dogsc-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(scratch, text, new UTF8Encoding(true));
                File.Move(scratch, name, true);
            }
            finally { File.Delete(scratch); }
            Status("已导出字幕至 " + name);
        }
        catch (Exception ex) { if (!_disposed) Status("字幕导出失败，" + ex.Message, true); }
        finally { IsBusy = false; }
    }

    private void Recognize() => Recognize(false);

    private async void Recognize(bool bilingual)
    {
        var body = new StackPanel { Spacing = 9, MinWidth = 310 };
        var language = new ComboBox { Header = "录音语言", HorizontalAlignment = HorizontalAlignment.Stretch };
        string[] codes = ["auto", "zh", "en", "ja", "ko", "fr", "de", "es", "ru", "pt", "it"];
        foreach (var name in new[] { "自动检测", "中文", "英语", "日语", "韩语", "法语", "德语", "西班牙语", "俄语", "葡萄牙语", "意大利语" })
            language.Items.Add(name);
        language.SelectedIndex = bilingual ? 1 : 0;
        var english = new CheckBox { Content = "同时生成英文译文", IsChecked = bilingual };
        language.SelectionChanged += (_, _) => english.IsEnabled = language.SelectedIndex != 2;
        body.Children.Add(language);
        body.Children.Add(english);
        body.Children.Add(Hint("使用随应用提供的 Whisper Base 在本机处理。\n只识别保留片段中的声音，翻译会多用一些时间。"));
        if (_project.Captions.Count > 0) body.Children.Add(Hint("识别成功后会替换当前字幕，可撤销。", 0xf8bf69));
        if (await AskAsync(Modal("本地语音识别", body, "开始识别")) != ContentDialogResult.Primary) return;
        var code = codes[language.SelectedIndex];
        var translate = english.IsEnabled && english.IsChecked == true;
        await RunMediaOperation(false, title: "识别字幕", detail: translate ? "本机处理原文和英文译文" : "本机处理音频",
            job: async (progress, token) =>
            {
                var directory = Path.Combine(AppContext.BaseDirectory, "speech");
                var cues = translate
                    ? await Transcription.BilingualAsync(_project, _ffmpegPath, directory, code, progress, token)
                    : await Transcription.RunAsync(_project, _ffmpegPath, directory, code, false, progress, token);
                token.ThrowIfCancellationRequested();
                ApplyCaptions(cues, "已识别");
            });
    }
}
