using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace DogSC;

public sealed partial class EditorView
{
    private int VisualIndex => _project.Clips[_project.ClipIndexAt(_time)].SourceIndex;
    private VideoSource CurrentSource => _project.Sources[VisualIndex];
    private VisualSettings? _draftVisuals;
    private readonly List<Action<VisualSettings>> _readVisuals = [];
    private readonly List<ComboBox> _visualMenus = [];
    private readonly Button _applyAll = Tool(Symbol.Copy, "复制外观到其他素材，保留各自的遮挡与画中画", text: "应用到全部素材");
    private readonly StackPanel _pipSettings = new() { Spacing = 10 };
    private readonly Button _pipButton = Tool(Symbol.Add, "添加或替换画中画", text: "添加画中画");
    private readonly Button _pipDelete = Tool(Symbol.Delete, "移除画中画");
    private readonly TextBlock _pipInfo = Label("", 12, Muted);
    private readonly StackPanel _pipTiming = new() { Spacing = 6 };
    private readonly TextBlock _pipOffset = Label("", 12, Muted);
    private bool _syncVisuals;

    private StackPanel PanelFor(string title)
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(17, 14, 17, 20) };
        var current = Label("", 12, Muted);
        _readVisuals.Add(_ => current.Text = $"素材 {VisualIndex + 1}");
        panel.Children.Add(Pair(Label(title, 15, Ink, true), current));
        return panel;
    }

    private static TextBlock InfoText(string text)
    {
        var label = Label(text, 12, Muted);
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }

    private void SyncVisualSettings()
    {
        _syncVisuals = true;
        try
        {
            var source = CurrentSource;
            foreach (var refresh in _readVisuals) refresh(source.Visuals);
            _applyAll.IsEnabled = _project.Sources.Count > 1;
            var picture = source.Overlay;
            _pipInfo.Text = picture == null ? "可叠加摄像头录像、MP4 或图片。" :
                $"{(picture.Still ? "图片" : $"视频 · {picture.Duration:0.00} 秒")}    {picture.Width} × {picture.Height}";
            ToolTipService.SetToolTip(_pipInfo, picture?.VideoFile);
            _pipSettings.Visibility = picture == null ? Visibility.Collapsed : Visibility.Visible;
            _pipTiming.Visibility = picture is { Still: false } ? Visibility.Visible : Visibility.Collapsed;
            _pipDelete.IsEnabled = picture != null;
            if (picture != null) _pipOffset.Text = $"原片起点偏移    {picture.Offset:0.00} 秒";
            RefreshMasks();
        }
        finally { _syncVisuals = false; }
    }

    private void ChangeVisual(Func<VisualSettings, VisualSettings> change)
    {
        if (_syncVisuals || _disposed || IsBusy) return;
        StopPlayback();
        CancelTarget();
        if (!_project.SetVisuals(VisualIndex, change(CurrentSource.Visuals))) return;
        MarkChanged();
        SyncVisualSettings();
        RenderViewport();
    }

    private Grid SwitchFor(string name, Func<VisualSettings, bool> read,
        Func<VisualSettings, bool, VisualSettings> write)
    {
        var toggle = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0 };
        AutomationProperties.SetName(toggle, name);
        toggle.Toggled += (_, _) => ChangeVisual(s => write(s, toggle.IsOn));
        _readVisuals.Add(s => toggle.IsOn = read(s));
        return Pair(Label(name), toggle);
    }

    private ComboBox MenuFor(string name, params string[] options)
    {
        var menu = new ComboBox { Width = 114, HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(menu, name);
        foreach (var option in options) menu.Items.Add(option);
        menu.SelectedIndex = 0;
        _visualMenus.Add(menu);
        return menu;
    }

    private Grid Choice(string name, string[] options, Func<VisualSettings, int> read,
        Func<VisualSettings, int, VisualSettings> write)
    {
        var combo = MenuFor(name, options);
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0) ChangeVisual(s => write(s, combo.SelectedIndex));
        };
        _readVisuals.Add(s => combo.SelectedIndex = read(s));
        return Pair(Label(name), combo);
    }

    private StackPanel VisualSlider(string name, double min, double max, string suffix,
        Func<VisualSettings, double> read, Func<VisualSettings, double, VisualSettings> write)
    {
        var scale = suffix == "%" ? 100d : 1;
        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = 1, Height = 30 };
        AutomationProperties.SetName(slider, name);
        var value = Label("", 12, Blue, true);
        var panel = new StackPanel();
        panel.Children.Add(Pair(Label(name), value));
        panel.Children.Add(slider);
        bool dragging = false;
        VisualSettings Apply(VisualSettings s) => write(s, slider.Value / scale);
        void Finish(object sender, PointerRoutedEventArgs args)
        {
            if (!dragging) return;
            dragging = false;
            _draftVisuals = null;
            ChangeVisual(Apply);
            RenderViewport();
        }
        slider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            StopPlayback();
            CancelTarget();
            dragging = true;
        }), true);
        slider.AddHandler(PointerReleasedEvent, new PointerEventHandler(Finish), true);
        slider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Finish), true);
        slider.ValueChanged += (_, _) =>
        {
            value.Text = $"{slider.Value:0}{suffix}";
            if (_syncVisuals) return;
            if (dragging)
            {
                _draftVisuals = Apply(CurrentSource.Visuals);
                RenderViewport();
            }
            else ChangeVisual(Apply);
        };
        _readVisuals.Add(s =>
        {
            slider.Value = read(s) * scale;
            value.Text = $"{slider.Value:0}{suffix}";
        });
        return panel;
    }

    private StackPanel AppearancePanel()
    {
        var panel = PanelFor("背景与布局");
        var swatches = Columns(-1,-1,-1);
        for(int row=0;row<4;row++)swatches.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        string[] names = ["黑色", "海湾", "极光", "落日", "雾白", "深蓝","深色网格","浅色网格","深色圆点","流体渐变","浅色圆点","等距网格"];
        uint[] starts = [0x000000, 0x1a519b, 0x502688, 0x932952, 0xf1f1e9, 0x101625,0x17171b,0xffffff,0x202028,0x2b9ccd,0xd6d6d6,0x171719];
        uint[] ends = [0x000000, 0x51d5c4, 0xe5a2ce, 0xffbb77, 0xb8cbe2, 0x495e85,0x444448,0xc9c9cc,0x07070b,0x061b50,0xffffff,0x676771];
        for (int i = 0; i < names.Length; i++)
        {
            var index = i;
            var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            gradient.GradientStops.Add(new GradientStop { Color = Brush(starts[i]).Color, Offset = 0 });
            gradient.GradientStops.Add(new GradientStop { Color = Brush(ends[i]).Color, Offset = 1 });
            var swatch = new Button
            {
                Padding = new Thickness(1), Margin = new Thickness(1), Height = 54, CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(2), Background = gradient, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            ToolTipService.SetToolTip(swatch, names[i]);
            AutomationProperties.SetName(swatch, "背景 " + names[i]);
            swatch.Content = Label(names[index],10,index is 4 or 7 or 10 ? 0x151515u : Contrast,true);
            swatch.Click += (_, _) => ChangeVisual(s => s with
            {
                Background = (Backdrop)index,
                Padding = index != 0 && s.Padding == 0 ? .07 : s.Padding
            });
            _readVisuals.Add(s => swatch.BorderBrush = (int)s.Background == index ? Brush(Ink) : Brush(0, 0));
            Place(swatches, swatch, index/3, index%3);
        }
        panel.Children.Add(swatches);
        panel.Children.Add(VisualSlider("图案大小",50,300,"%",s=>s.PatternScale,(s,v)=>s with{PatternScale=v}));
        panel.Children.Add(SwitchFor("窗口样机",s=>s.WindowFrame,(s,v)=>s with{WindowFrame=v}));
        panel.Children.Add(VisualSlider("远侧景深",0,100,"%",s=>s.DepthOfField,(s,v)=>s with{DepthOfField=v}));
        panel.Children.Add(VisualSlider("画面边距", 0, 30, "%", s => s.Padding, (s, v) => s with { Padding = v }));
        panel.Children.Add(VisualSlider("圆角", 0, 25, "%", s => s.Radius, (s, v) => s with { Radius = v }));
        panel.Children.Add(SwitchFor("投影", s => s.Shadow, (s, v) => s with { Shadow = v }));
        panel.Children.Add(Line());
        panel.Children.Add(Pair(Label("屏幕 3D", 14, Ink, true), Tool(Symbol.Refresh, "重置 3D 运镜",
            () => ChangeVisual(s => s with { Tilt = 0, Pitch = 0, Motion = false }))));
        panel.Children.Add(VisualSlider("左右旋转", -35, 35, "°", s => s.Tilt, (s, v) => s with { Tilt = v }));
        panel.Children.Add(VisualSlider("上下俯仰", -30, 30, "°", s => s.Pitch, (s, v) => s with { Pitch = v }));
        panel.Children.Add(SwitchFor("缓慢推进与环绕", s => s.Motion, (s, v) => s with { Motion = v }));
        panel.Children.Add(Line());
        _applyAll.HorizontalAlignment = HorizontalAlignment.Stretch;
        _applyAll.Click += (_, _) =>
        {
            StopPlayback();
            CancelTarget();
            if (_project.ApplyScene(VisualIndex)) EditApplied();
            Status("已统一背景、3D 和光标，保留各自画中画与遮挡");
        };
        panel.Children.Add(_applyAll);
        panel.Children.Add(InfoText("同一素材的所有片段共用外观。应用到全部时也会复制光标样式。"));
        return panel;
    }

    private StackPanel OverlayPanel()
    {
        var panel = PanelFor("光标与点击");
        panel.Children.Add(CursorPalette());
        panel.Children.Add(Choice("光标样式", ["关闭", "箭头", "高亮光圈", "聚光灯", "仅加光圈","纸飞机","圆润箭头","小狗","白色箭头","手套","棉兔","迎春","圣诞","铅笔","像素"],
            s => (int)s.Cursor, (s, i) => s with { Cursor = (CursorStyle)i }));
        panel.Children.Add(VisualSlider("光标大小", 50, 300, "%", s => s.CursorScale, (s, v) => s with { CursorScale = v }));
        panel.Children.Add(SwitchFor("点击波纹", s => s.ClickPulse, (s, v) => s with { ClickPulse = v }));
        var noTrack = InfoText("素材没有鼠标轨迹。请录制新画面或导入含鼠标记录的工程。");
        _readVisuals.Add(_ => noTrack.Visibility = CurrentSource.Samples.Length == 0 ? Visibility.Visible : Visibility.Collapsed);
        panel.Children.Add(noTrack);
        panel.Children.Add(Line());
        panel.Children.Add(Label("摄像头与画中画", 14, Ink, true));
        panel.Children.Add(_pipInfo);
        _pipInfo.TextWrapping = TextWrapping.Wrap;
        _pipButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        _pipButton.Click += async (_, _) => await RunMediaOperation(import: true, overlay: true);
        _pipDelete.Click += (_, _) => ReplacePicture(null);
        panel.Children.Add(Pair(_pipButton, _pipDelete));
        _pipSettings.Children.Add(SwitchFor("显示画中画", s => s.ShowOverlay, (s, v) => s with { ShowOverlay = v }));
        _pipSettings.Children.Add(Choice("外形", ["圆角矩形", "圆形", "矩形"],
            s => (int)s.Shape, (s, i) => s with { Shape = (OverlayShape)i }));
        _pipSettings.Children.Add(VisualSlider("小窗大小", 8, 75, "%", s => s.OverlayScale, (s, v) => s with { OverlayScale = v }));
        _pipSettings.Children.Add(VisualSlider("水平位置", 0, 100, "%", s => s.OverlayX, (s, v) => s with { OverlayX = v }));
        _pipSettings.Children.Add(VisualSlider("垂直位置", 0, 100, "%", s => s.OverlayY, (s, v) => s with { OverlayY = v }));
        _pipSettings.Children.Add(SwitchFor("左右镜像", s => s.Mirror, (s, v) => s with { Mirror = v }));
        _pipTiming.Children.Add(_pipOffset);
        var start = Tool(Symbol.Play, "在当前原片时间开始叠加视频", () =>
        {
            if (CurrentSource.Overlay is { } media)
                ReplacePicture(media with { Offset = _project.SourceTimeAt(_time) });
        }, "从此处开始");
        _pipTiming.Children.Add(Pair(start, Tool(Symbol.Refresh, "从原片开头开始", () =>
        {
            if (CurrentSource.Overlay is { } media) ReplacePicture(media with { Offset = 0 });
        })));
        _pipSettings.Children.Add(_pipTiming);
        panel.Children.Add(_pipSettings);
        return panel;
    }

    private void ReplacePicture(OverlayMedia? media)
    {
        StopPlayback();
        CancelTarget();
        if (_project.SetOverlay(VisualIndex, media)) EditApplied();
    }

    private void SetUpOverlayDrag()
    {
        Point anchor = default;
        VideoSource? origin = null;
        double freeX = 1, freeY = 1;
        _outputFrame.PointerPressed += (_, e) =>
        {
            if (_placingMask || _settingFocus || IsBusy || _disposed || origin != null) return;
            var point = e.GetCurrentPoint(_outputFrame);
            var source = CurrentSource;
            if (!point.Properties.IsLeftButtonPressed || !source.Visuals.ShowOverlay ||
                source.Overlay is not { } media || !media.IsActive(_project.SourceTimeAt(_time))) return;
            var w = (float)_outputFrame.ActualWidth;
            var h = (float)_outputFrame.ActualHeight;
            var bounds = source.Visuals.OverlayBounds(media, w, h);
            if (!new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height).Contains(point.Position)) return;
            StopPlayback();
            if (!_outputFrame.CapturePointer(e.Pointer)) return;
            origin = source;
            anchor = point.Position;
            freeX = Math.Max(1, w - bounds.Width - 2 * bounds.Margin);
            freeY = Math.Max(1, h - bounds.Height - 2 * bounds.Margin);
            e.Handled = true;
        };
        void MovePicture(PointerRoutedEventArgs e)
        {
            if (origin == null || CurrentSource != origin) return;
            var point = e.GetCurrentPoint(_outputFrame).Position;
            _draftVisuals = origin.Visuals with
            {
                OverlayX = Math.Clamp(origin.Visuals.OverlayX + (point.X - anchor.X) / freeX, 0, 1),
                OverlayY = Math.Clamp(origin.Visuals.OverlayY + (point.Y - anchor.Y) / freeY, 0, 1)
            };
            RenderViewport();
            e.Handled = true;
        }
        _outputFrame.PointerMoved += (_, e) => MovePicture(e);
        _outputFrame.PointerReleased += (_, e) =>
        {
            if (origin == null) return;
            // Some pointer devices coalesce the final move into the release event.
            MovePicture(e);
            var before = origin;
            var draft = _draftVisuals;
            origin = null;
            _draftVisuals = null;
            _outputFrame.ReleasePointerCapture(e.Pointer);
            if (CurrentSource == before && draft != null) ChangeVisual(_ => draft);
            _inspectorVisible = _showOnNarrow = true;
            UpdateLayoutWidths();
            ShowInspector("光标");
            RenderViewport();
            e.Handled = true;
        };
        _outputFrame.PointerCaptureLost += (_, _) =>
        {
            if (origin == null) return;
            origin = null;
            _draftVisuals = null;
            RenderViewport();
        };
    }
}
