using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;

namespace DogSC;

public sealed partial class EditorView
{
    private async void AssistantTitleAction()
    {
        if (_disposed || IsBusy || _dialogOpen || _project.TimelineDuration <= 0) return;
        var before = CaptureAssistantSnapshot();
        int index = -1;
        for (int i = 0; i < _project.Titles.Count; i++)
            if (_project.Titles[i] is { Kind: TitleKind.Heading, Start: 0, Hidden: false, Opacity: > 0 }) index = i;

        var seed = index >= 0 ? _project.Titles[index] :
            new TitleCue(0, Math.Min(3, _project.TimelineDuration), _project.Name, TitleKind.Heading,
                Color: 0xffffff, Motion: TitleMotion.Rise);
        var text = new TextBox { Text = seed.Text, PlaceholderText = "输入标题", MaxLength = 160 };
        AutomationProperties.SetName(text, "片头标题");
        var motion = new ComboBox { Width = 128, ItemsSource = new[] { "淡入淡出", "向上浮入", "弹出" },
            SelectedIndex = seed.Motion == TitleMotion.None ? 1 : (int)seed.Motion - 1 };
        AutomationProperties.SetName(motion, "入场动效");
        TitleCue Draft() => seed with { Text = text.Text.Trim(), Motion = (TitleMotion)(motion.SelectedIndex + 1) };

        // Render the same entrance as the exported title without touching the timeline or undo stack.
        const int width = 640, height = 360;
        var image = new WriteableBitmap(width, height);
        using var pixels = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(pixels);
        var color = new SKColor(0xff000000u | seed.Color);
        var background = color.Red * .299 + color.Green * .587 + color.Blue * .114 > 150
            ? new SKColor(0xff1c2b49) : new SKColor(0xffe9effb);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        var clock = new Stopwatch();
        bool closed = false;
        void Draw(double time)
        {
            if (closed || _disposed) return;
            canvas.Clear(background);
            var cue = Draft();
            if (cue.Text.Length > 0)
                TitlePainter.Draw(canvas, width, height, [cue], Math.Min(time, cue.End / 2));
            using (var stream = image.PixelBuffer.AsStream()) stream.Write(pixels.GetPixelSpan());
            image.Invalidate();
        }
        void Play()
        {
            if (closed || _disposed) return;
            clock.Restart();
            Draw(0);
            timer.Start();
        }
        timer.Tick += (_, _) =>
        {
            var time = clock.Elapsed.TotalSeconds;
            Draw(time);
            if (time >= .35) timer.Stop();
        };
        var body = new StackPanel { Width = 320, Spacing = 10 };
        body.Children.Add(new Image { Source = image, Width = 320, Height = 180 });
        body.Children.Add(text);
        body.Children.Add(Pair(Plain("重播", "重播入场动效", Play), motion));
        body.Children.Add(Hint(index < 0 ? $"从片头开始，持续 {seed.End:0.##} 秒。添加后可调整位置和时长。"
            : "将更新片头已有的标题，保留原来的位置和时长。"));
        var dialog = Modal("片头标题动画", body, index < 0 ? "添加标题" : "更新标题");
        void Refresh()
        {
            string value = text.Text.Trim();
            dialog.IsPrimaryButtonEnabled = value.Length is > 0 and <= 160 && !value.Any(char.IsControl);
            timer.Stop();
            Draw(.35);
        }
        text.TextChanged += (_, _) => Refresh();
        motion.SelectionChanged += (_, _) => Play();
        dialog.Opened += (_, _) => { text.Focus(FocusState.Programmatic); text.SelectAll(); Play(); };
        Refresh();
        try
        {
            if (await AskAsync(dialog) != ContentDialogResult.Primary) return;
        }
        finally { closed = true; timer.Stop(); }
        if (_disposed || IsBusy || !before.Matches(_project)) return;
        var title = Draft();
        if (index < 0) InsertTitle(title);
        else
        {
            ShowSide(Studio.Titles);
            SelectTitle(index);
            if (title != seed) ChangeTitle(_ => title);
        }
    }

    private void AssistantMusicAction()
    {
        if (_disposed || IsBusy || _dialogOpen) return;
        StopPlayback();
        CancelTarget();
        ShowSide(Studio.Audio);
        RefreshAudio();
        if (_project.MusicPath != null)
        {
            Status("已有配乐。可调低音量、延长淡入淡出，或点「替换本地配乐」换一首。");
            return;
        }
        Status("选择一首本地音乐，建议把配乐音量设在 15% 到 25%，再试听。");
        ChooseSong();
    }
}
