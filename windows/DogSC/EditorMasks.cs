using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace DogSC;

public sealed partial class EditorView
{
    private bool _placingMask, _draggingMask;
    private Point _maskOrigin;
    private readonly Canvas _maskLayer = new() { Background = Brush(0, 0), Visibility = Visibility.Collapsed };
    private readonly Border _maskBox = new()
    {
        Background = Brush(0x10141e, 220), BorderBrush = Brush(0xffbd68),
        BorderThickness = new Thickness(2), IsHitTestVisible = false
    };
    private readonly StackPanel _maskList = new() { Spacing = 6 };
    private readonly Button _maskAction = Tool(Symbol.Add, "在原画上拖出遮挡区域  B", text: "框选遮挡区域");
    private readonly TextBlock _maskCount = Label("", 12, Muted);
    private ComboBox _maskStyle = null!, _maskScope = null!;
    private static readonly string[] MaskNames = ["实色", "马赛克", "柔化"];

    private StackPanel MaskPanel()
    {
        var panel = PanelFor("隐私遮挡");
        panel.Children.Add(Pair(Label("遮挡方式"), _maskStyle = MenuFor("遮挡方式", MaskNames)));
        panel.Children.Add(Pair(Label("生效范围"), _maskScope = MenuFor("生效范围", "整份素材", "当前片段")));
        _maskAction.HorizontalAlignment = HorizontalAlignment.Stretch;
        _maskAction.Click += (_, _) => PlaceMask();
        panel.Children.Add(_maskAction);
        panel.Children.Add(InfoText("先选遮挡方式和范围，再拖出矩形。遮挡跟随原画面一起放大、转动和定格。按 Esc 取消框选。"));
        panel.Children.Add(Line());
        panel.Children.Add(Pair(Label("已添加", 14, Ink, true), _maskCount));
        panel.Children.Add(_maskList);
        panel.Children.Add(InfoText("涉及密码、账号时建议用实色。框选和定位焦点时会暂时显示原片。请分享导出的 MP4，工程仍包含原始内容。"));
        _maskLayer.Children.Add(_maskBox);
        _screen.Children.Add(_maskLayer);
        _maskLayer.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(_maskLayer);
            if (!_placingMask || !point.Properties.IsLeftButtonPressed) return;
            _maskOrigin = point.Position;
            _draggingMask = _maskLayer.CapturePointer(e.Pointer);
            UpdateMaskBox(e);
        };
        _maskLayer.PointerMoved += (_, e) => { if (_draggingMask) UpdateMaskBox(e); };
        _maskLayer.PointerReleased += (_, e) =>
        {
            if (!_draggingMask || !_placingMask) return;
            UpdateMaskBox(e);
            _draggingMask = false;
            _maskLayer.ReleasePointerCapture(e.Pointer);
            if (_maskBox.Width < 3 || _maskBox.Height < 3) { Status("请拖出稍大一些的矩形"); return; }
            var source = CurrentSource;
            var clip = _project.Clips[_runningClip];
            bool partial = _maskScope.SelectedIndex == 1 && !clip.IsFreeze;
            var mask = new PrivacyMask(Canvas.GetLeft(_maskBox) / _screen.Width,
                Canvas.GetTop(_maskBox) / _screen.Height, _maskBox.Width / _screen.Width,
                _maskBox.Height / _screen.Height, partial ? Math.Floor(clip.Start * 30) / 30 : 0,
                partial ? Math.Min(source.Duration, Math.Ceiling(clip.End * 30) / 30) : source.Duration,
                (MaskStyle)_maskStyle.SelectedIndex);
            _project.SetVisuals(VisualIndex, source.Visuals with { Masks = source.Visuals.Masks.Add(mask) });
            CancelMaskPlacement();
            EditApplied();
            Status("已添加遮挡，导出将使用相同位置");
        };
        _maskLayer.PointerCaptureLost += (_, _) => _draggingMask = false;
        return panel;
    }

    private void UpdateMaskBox(PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(_maskLayer).Position;
        var x = Math.Clamp(p.X, 0, _screen.Width);
        var y = Math.Clamp(p.Y, 0, _screen.Height);
        Canvas.SetLeft(_maskBox, Math.Min(x, _maskOrigin.X));
        Canvas.SetTop(_maskBox, Math.Min(y, _maskOrigin.Y));
        _maskBox.Width = Math.Abs(x - _maskOrigin.X);
        _maskBox.Height = Math.Abs(y - _maskOrigin.Y);
        e.Handled = true;
    }

    private void PlaceMask()
    {
        if (_placingMask) { CancelMaskPlacement(); return; }
        StopPlayback();
        CancelTarget();
        _inspectorVisible = _showOnNarrow = true;
        UpdateLayoutWidths();
        ShowInspector("遮挡");
        _placingMask = true;
        _maskAction.Content = Label("取消框选  Esc");
        _maskBox.Width = _maskBox.Height = 0;
        _maskLayer.Visibility = Visibility.Visible;
        Status("正在显示原片，请拖出需要遮挡的矩形");
        RenderViewport();
    }

    private void CancelMaskPlacement()
    {
        if (!_placingMask) return;
        _placingMask = _draggingMask = false;
        _maskLayer.ReleasePointerCaptures();
        _maskLayer.Visibility = Visibility.Collapsed;
        _maskAction.Content = Label("框选遮挡区域");
        Status("");
        RenderViewport();
    }

    private void RefreshMasks()
    {
        _maskScope.IsEnabled = !_project.Clips[_project.ClipIndexAt(_time)].IsFreeze;
        if (!_maskScope.IsEnabled) _maskScope.SelectedIndex = 0;
        _maskList.Children.Clear();
        var source = CurrentSource;
        var masks = source.Visuals.Masks;
        _maskCount.Text = $"{masks.Length} 处";
        for (int i = 0; i < masks.Length; i++)
        {
            int index = i;
            var mask = masks[i];
            var span = mask.Start == 0 && mask.End == source.Duration ? "整份素材" :
                $"{Clock(mask.Start, false)} – {Clock(mask.End, false)}";
            var description = new StackPanel { Spacing = 2 };
            description.Children.Add(Label($"{i + 1}    {MaskNames[(int)mask.Style]}", 13, Ink, true));
            description.Children.Add(Label(span, 11, Muted));
            var remove = Tool(Symbol.Delete, $"移除遮挡 {i + 1}", () =>
            {
                StopPlayback();
                CancelTarget();
                if (CurrentSource != source) return;
                if (_project.SetVisuals(VisualIndex, source.Visuals with { Masks = masks.RemoveAt(index) }))
                    EditApplied();
            });
            _maskList.Children.Add(Pair(description, remove));
        }
    }
}
