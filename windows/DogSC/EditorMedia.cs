using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace DogSC;

public sealed partial class EditorView
{
    public bool IsBusy { get; private set; }
    private CancellationTokenSource? _operationCancellation;
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1 };
    private readonly TextBlock _operationTitle = Label("", 17, Ink, true);
    private readonly TextBlock _percent = Label("", 14, Blue, true);
    private readonly TextBlock _outputPath = Label("", 12, Muted);
    private readonly Border _shade = new() { Background = Brush(0x07090e, 190), Visibility = Visibility.Collapsed };
    private readonly Button _cancelOperation = Tool(Symbol.Cancel, "取消当前操作  Esc", text: "取消");

    internal static async Task<string[]> PickMediaAsync(nint owner, bool projects)
    {
        var dialog = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary, ViewMode = PickerViewMode.List };
        dialog.FileTypeFilter.Add(".mp4");
        if (projects) dialog.FileTypeFilter.Add(".json");
        dialog.CommitButtonText = projects ? "添加到时间线" : "新建剪辑工程";
        InitializeWithWindow.Initialize(dialog, owner);
        var items = await dialog.PickMultipleFilesAsync();
        return items.Select(item => item.Path).ToArray();
    }

    private void EnableMediaDrop()
    {
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            if (IsBusy || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "添加 MP4 或 Windows 工程到时间线";
            e.Handled = true;
        };
        Drop += async (_, e) =>
        {
            if (IsBusy || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.Handled = true;
            var deferral = e.GetDeferral();
            string[] paths;
            try { paths = (await e.DataView.GetStorageItemsAsync()).Select(item => item.Path).ToArray(); }
            catch (Exception ex) { Status("读取拖入的文件失败，" + ex.Message, true); return; }
            finally { deferral.Complete(); }
            await RunMediaOperation(import: true, paths);
        };
    }

    private Border OperationOverlay()
    {
        var card = new StackPanel { Spacing = 18, Width = 360 };
        card.Children.Add(Pair(_operationTitle, _percent));
        card.Children.Add(_progress);
        _outputPath.TextWrapping = TextWrapping.Wrap;
        card.Children.Add(_outputPath);
        _cancelOperation.Click += (_, _) => _operationCancellation?.Cancel();
        _cancelOperation.HorizontalAlignment = HorizontalAlignment.Right;
        card.Children.Add(_cancelOperation);
        _shade.Child = new Border
        {
            Child = card, CornerRadius = new CornerRadius(12), Background = Brush(Surface),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            BorderBrush = Brush(Divider), BorderThickness = new Thickness(1), Padding = new Thickness(24)
        };
        return _shade;
    }

    private async void AddMedia() => await RunMediaOperation(import: true);
    private async void Export() => await RunMediaOperation(import: false);

    private async Task RunMediaOperation(bool import, string[]? paths = null, bool overlay = false,
        Func<IProgress<double>, CancellationToken, Task>? job = null, string title = "", string detail = "")
    {
        if (IsBusy || _disposed) return;
        StopPlayback();
        CancelTarget();
        IsBusy = true;
        var action = job != null ? title : overlay ? "添加画中画" : import ? "导入" : "导出";
        try
        {
            string? output = null;
            if (job == null && import)
            {
                if (overlay)
                {
                    var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
                    foreach (string ext in new[] { ".mp4", ".png", ".jpg", ".jpeg" }) picker.FileTypeFilter.Add(ext);
                    InitializeWithWindow.Initialize(picker, _hwnd);
                    var item = await picker.PickSingleFileAsync();
                    if (item == null || _disposed) return;
                    paths = [item.Path];
                }
                paths ??= await PickMediaAsync(_hwnd, projects: true);
                if (paths.Length == 0 || _disposed) return;
            }
            else if (job == null)
            {
                output = EditorSaveDialog.Choose(_hwnd, Path.GetDirectoryName(_project.ProjectFile)!,
                    _project.Name + " - 剪辑.mp4");
                if (output == null || _disposed) return;
                if (!Path.GetExtension(output).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
                {
                    Status("请将文件保存为 MP4 格式", true);
                    return;
                }
            }
            _shade.Visibility = Visibility.Visible;
            for (int i = 0; i < 3; i++) _layout.Children[i].IsHitTestVisible = false;
            _operationTitle.Text = job != null ? "正在" + title : import ? "正在添加素材" : "正在导出 MP4";
            _outputPath.Text = job != null ? detail : output ?? $"正在将 {paths!.Length} 项素材复制到工程目录";
            _progress.Value = 0;
            _percent.Text = "0%";
            using var cancel = _operationCancellation = new CancellationTokenSource();
            _cancelOperation.Focus(FocusState.Programmatic);
            var progress = new Progress<double>(v =>
            {
                if (_disposed || _operationCancellation != cancel) return;
                _progress.Value = Math.Clamp(v, 0, 1);
                _percent.Text = $"{_progress.Value:P0}";
            });
            if (job != null)
            {
                await job(progress, cancel.Token);
            }
            else if (overlay)
            {
                await MediaImport.AttachOverlayAsync(_project, VisualIndex, paths![0], _ffmpegPath, progress, cancel.Token);
                if (_disposed) return;
                EditApplied();
                Status("已添加画中画，声音沿用主画面");
            }
            else if (import)
            {
                var index = _project.Clips.Count;
                await MediaImport.AppendAsync(_project, paths!, _ffmpegPath, progress, cancel.Token);
                if (_disposed) return;
                _selection = index;
                _time = StartOf(index);
                _focusIndex = -1;
                EditApplied();
                Status($"已添加 {_project.Clips.Count - index} 个片段，拖动片段可调整顺序");
            }
            else
            {
                await Exporter.ExportAsync(_project, output!, _ffmpegPath, _options with { Canvas=_project.Canvas }, progress, cancel.Token);
                if (!_disposed) Status($"已导出至 {output}");
            }
        }
        catch (OperationCanceledException) { if (!_disposed) Status($"已取消{action}"); }
        catch (Exception ex) { if (!_disposed) Status($"{action}失败，{ex.Message}", true); }
        finally
        {
            _operationCancellation = null;
            IsBusy = false;
            if (!_disposed)
            {
                _shade.Visibility = Visibility.Collapsed;
                _progress.IsIndeterminate = false;
                for (int i = 0; i < 3; i++) _layout.Children[i].IsHitTestVisible = true;
                _play.Focus(FocusState.Programmatic);
            }
        }
    }
}
