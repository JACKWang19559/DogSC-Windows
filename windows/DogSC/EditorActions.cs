using DogSC.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace DogSC;

public sealed partial class EditorView
{
    private readonly ToggleSwitch _autoZoom = new() { OnContent = "", OffContent = "", MinWidth = 0 };
    private readonly Slider _scale = new() { Minimum = 1, Maximum = 3, StepFrequency = .05 };
    private readonly Slider _transition = new() { Minimum = .1, Maximum = 2, StepFrequency = .05 };
    private readonly Button _focus = Tool(Symbol.Add, "选择或调整焦点  F", text: "添加焦点");
    private readonly Button _removeFocus = Tool(Symbol.Delete, "移除选中的手动焦点");
    private readonly TextBlock _motionInfo = Label("", 12, Muted);
    private readonly TextBlock _clipName = Label("", 14, Ink, true);
    private readonly TextBlock _clipInfo = Label("", 12, Muted);
    private readonly TextBlock _sourceLabel = Label("", 12, Blue, true);
    private readonly TextBlock _projectInfo = Label("", 12, Muted);
    private readonly Button _moveLeft = Tool(Symbol.Back, "选中片段前移  Ctrl+←");
    private readonly Button _moveRight = Tool(Symbol.Forward, "选中片段后移  Ctrl+→");
    private readonly Button _freeze = Tool(Symbol.Pause, "定格当前画面  H", text: "定格");
    private readonly NumberBox _holdSeconds = new()
    {
        Width = 112, Minimum = 1d / 30, Maximum = 3600, SmallChange = .5, LargeChange = 5,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
    };
    private Grid _speedRow = null!, _holdRow = null!;
    private static readonly double[] Speeds = [.5, .75, 1, 1.25, 1.5, 1.75, 2, 4, 8, 12, 20, 50, 100];
    private readonly ComboBox _speed = new() { Width = 102, HorizontalAlignment = HorizontalAlignment.Right };
    private bool _syncing;

    private Border Inspector()
    {
        AutomationProperties.SetName(_autoZoom, "跟随点击自动放大");
        AutomationProperties.SetName(_speed, "选中片段播放速度");
        AutomationProperties.SetName(_holdSeconds, "定格时长（秒）");
        var stack = new StackPanel { Spacing = 12, Margin = new Thickness(18) };
        stack.Children.Add(Pair(_clipName, _clipInfo));
        _sourceLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        stack.Children.Add(_sourceLabel);
        foreach (var v in Speeds) _speed.Items.Add($"{v:0.##}×");
        _speed.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _speed.SelectedIndex >= 0) SetSpeed(Speeds[_speed.SelectedIndex]);
        };
        _holdSeconds.ValueChanged += (_, _) =>
        {
            if (_syncing || !_project.Clips[_selection].IsFreeze) return;
            var seconds = _holdSeconds.Value;
            if (!double.IsFinite(seconds)) { UpdateSelection(); return; }
            StopPlayback();
            var elapsed = _time - StartOf(_selection);
            if (!_project.SetFreezeDuration(_selection, seconds)) { UpdateSelection(); return; }
            _time = StartOf(_selection) + Math.Clamp(elapsed, 0, seconds - .001);
            EditApplied();
        };
        stack.Children.Add(_speedRow = Pair(Label("播放速度"), _speed));
        stack.Children.Add(_holdRow = Pair(Label("定格秒数"), _holdSeconds));
        stack.Children.Add(Line());
        stack.Children.Add(Label("画面与运镜", 15, Ink, true));
        stack.Children.Add(_projectInfo);
        stack.Children.Add(Line());
        _autoZoom.Toggled += (_, _) =>
        {
            if (_syncing || _project.AutoZoom == _autoZoom.IsOn) return;
            _project.AutoZoom = _autoZoom.IsOn;
            MotionChanged();
        };
        stack.Children.Add(Pair(Label("跟随点击自动放大", 13, Ink, true), _autoZoom));
        stack.Children.Add(Adjuster("放大倍率", _scale, "×", v => _project.ZoomScale = v));
        stack.Children.Add(Adjuster("过渡时间", _transition, " 秒", v => _project.TransitionDuration = v));
        stack.Children.Add(Line());
        stack.Children.Add(Pair(Label("手动运镜", 14, Ink, true), _motionInfo));
        var focusActions = Columns(-1, 42);
        _focus.HorizontalAlignment = HorizontalAlignment.Stretch;
        _focus.Click += (_, _) => BeginTarget();
        _removeFocus.HorizontalAlignment = HorizontalAlignment.Right;
        _removeFocus.Click += (_, _) => RemoveFocus();
        Place(focusActions, _focus);
        Place(focusActions, _removeFocus, column: 1);
        stack.Children.Add(focusActions);
        var help = Label("单击时间线上的绿色焦点可重新定位。关闭自动放大后，手动焦点仍会生效。", 12, Muted);
        help.TextWrapping = TextWrapping.Wrap;
        stack.Children.Add(help);
        return InspectorTabs(stack);
    }

    private static Border Line() => new() { Height = 1, Background = Brush(Divider) };

    private static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var grid = Columns(-1, 0);
        Place(grid, left);
        Place(grid, right, column: 1);
        return grid;
    }

    private StackPanel Adjuster(string title, Slider slider, string unit, Action<double> update)
    {
        AutomationProperties.SetName(slider, title);
        var panel = new StackPanel { Spacing = 3 };
        var value = Label("", 13, Blue, true);
        panel.Children.Add(Pair(Label(title), value));
        panel.Children.Add(slider);
        // A continuous drag should create just one entry in the project's undo history.
        bool dragging = false;
        void Commit()
        {
            if (_syncing) return;
            update(Math.Round(slider.Value, 2));
            MotionChanged();
        }
        void Finish(object sender, PointerRoutedEventArgs args)
        {
            if (!dragging) return;
            dragging = false;
            Commit();
        }
        slider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => dragging = true), true);
        slider.AddHandler(PointerReleasedEvent, new PointerEventHandler(Finish), true);
        slider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Finish), true);
        slider.ValueChanged += (_, _) =>
        {
            value.Text = $"{slider.Value:0.00}{unit}";
            if (!dragging) Commit();
        };
        value.Text = $"{slider.Value:0.00}{unit}";
        return panel;
    }

    private void UpdateSelection()
    {
        _selection = Math.Clamp(_selection, 0, _project.Clips.Count - 1);
        var clip = _project.Clips[_selection];
        _clipName.Text = clip.IsFreeze ? $"定格 {_selection + 1}" : $"片段 {_selection + 1}";
        _clipInfo.Text = $"{clip.Duration:0.00} 秒";
        var source = _project.Sources[clip.SourceIndex];
        var name = Path.GetFileNameWithoutExtension(source.VideoFile);
        // Drop the importer-generated disambiguator for display only.
        name = System.Text.RegularExpressions.Regex.Replace(name, @"( \[[a-f0-9]{8}\])+$", "");
        _sourceLabel.Text = $"素材 {clip.SourceIndex + 1}    {name}";
        _sourceLabel.Foreground = Brush(clip.IsFreeze ? HoldColor : SourceColor(clip.SourceIndex));
        ToolTipService.SetToolTip(_sourceLabel, $"{source.Width} × {source.Height} · {(source.HasAudio ? "有声" : "静音")}\n{source.VideoFile}");
        _moveLeft.IsEnabled = _selection > 0;
        _moveRight.IsEnabled = _selection + 1 < _project.Clips.Count;
        _speedRow.Visibility = clip.IsFreeze ? Visibility.Collapsed : Visibility.Visible;
        _holdRow.Visibility = clip.IsFreeze ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(_speed, clip.Speed > 2 ? "高速预览跳帧静音，导出保留变速后的声音" : "单独调整选中片段的播放速度");
        _syncing = true;
        _speed.SelectedIndex = Array.IndexOf(Speeds, clip.Speed);
        if (clip.IsFreeze) _holdSeconds.Value = clip.Duration;
        _syncing = false;
        UpdateSegment();
        HighlightSelection();
        UpdateFocusTools();
        SyncVisualSettings();
    }

    private void UpdateFocusTools()
    {
        _focus.IsEnabled = _freeze.IsEnabled = !_project.Clips[_project.ClipIndexAt(_time)].IsFreeze;
        _focus.Content = Label(_settingFocus ? "取消定位" : _focusIndex < 0 ? "添加焦点" : "移动焦点");
        _removeFocus.IsEnabled = !_settingFocus && _focusIndex >= 0;
        _motionInfo.Text = $"{_project.ManualFocus.Count} 个焦点";
    }

    private void RefreshEditor()
    {
        _syncing = true;
        _autoZoom.IsOn = _project.AutoZoom;
        _scale.Value = _project.ZoomScale;
        _transition.Value = _project.TransitionDuration;
        _syncing = false;
        _undo.IsEnabled = _project.CanUndo;
        _redo.IsEnabled = _project.CanRedo;
        _delete.IsEnabled = _project.Clips.Count > 1;
        _lengthLabel.Text = "/ " + Clock(_project.TimelineDuration);
        _projectInfo.Text = $"{_project.Width} × {_project.Height}    ·    {_options.Fps} fps    ·    {(_project.HasAudio ? "有声" : "静音")}";
        MapPoints();
        _summary.Text = $"{_project.Clips.Select(c => c.SourceIndex).Distinct().Count()} 个素材    ·    {_project.Clips.Count} 段    ·    {_clicks.Count} 次点击";
        if (_flags.Count > 0) _summary.Text += $"    ·    {_flags.Count} 个标记";
        _projectName.Text=_project.Name;
        RefreshAudio();
        RefreshStudio();
        RefreshCanvas();
        UpdateSegment();
        DrawTracks();
        Seek(_time);
        UpdateSelection();
        if (IsLoaded) _ = ReadThumbnailsAsync();
    }

    private void MarkChanged()
    {
        _dirty = true;
        _undo.IsEnabled = _project.CanUndo;
        _redo.IsEnabled = _project.CanRedo;
        Status("已修改");
    }

    private void MotionChanged()
    {
        MarkChanged();
        RenderViewport();
    }

    private void EditApplied()
    {
        MarkChanged();
        RefreshEditor();
    }

    private void Split()
    {
        StopPlayback();
        CancelTarget();
        if (!_project.Split(_time)) { Status("请在片段内部选择切点"); return; }
        _selection = _project.ClipIndexAt(_time);
        _focusIndex = -1;
        EditApplied();
    }

    private void DeleteSelection()
    {
        if(_titleIndex>=0 && _inspectorName is "动效" or "按键"){DeleteTitle();return;}
        StopPlayback();
        CancelTarget();
        var start = StartOf(_selection);
        if (!_project.Delete(_selection)) { Status("至少需要保留一个片段"); return; }
        _time = Math.Min(start, _project.TimelineDuration);
        _focusIndex = -1;
        EditApplied();
    }

    private void RemoveFocus()
    {
        StopPlayback();
        CancelTarget();
        if (!_project.RemoveFocus(_focusIndex)) return;
        _focusIndex = -1;
        EditApplied();
    }

    private void SetSpeed(double speed)
    {
        StopPlayback();
        CancelTarget();
        var elapsed = _time - StartOf(_runningClip);
        var source = _project.SourceTimeAt(_time);
        if (!_project.SetSpeed(_selection, speed))
        {
            UpdateSelection();
            Status("片段太短，无法使用此速度");
            return;
        }
        var clip = _project.Clips[_runningClip];
        _time = StartOf(_runningClip) + (clip.IsFreeze ? elapsed : (source - clip.Start) / clip.Speed);
        EditApplied();
        if (speed > 2) Status("高速预览跳帧静音，导出保留变速后的声音");
    }

    private void MoveSelected(int to)
    {
        StopPlayback();
        CancelTarget();
        var elapsed = _runningClip == _selection ? _time - StartOf(_selection) : 0;
        if (!_project.MoveClip(_selection, to)) return;
        _selection = to;
        _time = StartOf(to) + Math.Clamp(elapsed, 0, Math.Max(0, _project.Clips[to].Duration - .001));
        _focusIndex = -1;
        EditApplied();
    }

    private void FreezeHere()
    {
        StopPlayback();
        CancelTarget();
        if (!_project.Freeze(_time)) { Status("请在视频片段上选择定格位置"); return; }
        _selection = _project.ClipIndexAt(_time);
        if (!_project.Clips[_selection].IsFreeze) _selection++;
        _time = StartOf(_selection);
        _focusIndex = -1;
        EditApplied();
        Status("已定格 2 秒，可在右侧调整时长");
    }

    private void History(bool redo)
    {
        StopPlayback();
        CancelTarget();
        if (!(redo ? _project.Redo() : _project.Undo())) return;
        _focusIndex = -1;
        _selection = _project.ClipIndexAt(_time);
        EditApplied();
    }

    private void SetUpKeys()
    {
        // A Button consumes Space before a global KeyboardAccelerator sees it.
        // Handle transport keys on the tunnelling route, including after a mouse
        // click has moved keyboard focus to Back, Split, or another toolbar item.
        PreviewKeyDown += (_, e) =>
        {
            if (_disposed || IsBusy || _speed.IsDropDownOpen || _visualMenus.Any(m => m.IsDropDownOpen) ||
                _dialogOpen || e.Handled || FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox ||
                Held(VirtualKey.Control) || Held(VirtualKey.Menu) || Held(VirtualKey.Shift)) return;
            if (_settingFocus && HandleTargetKey(e.Key)) { e.Handled = true; return; }
            switch (e.Key)
            {
                case VirtualKey.Space:
                    e.Handled = true;
                    if (!e.KeyStatus.WasKeyDown) TogglePlayback();
                    break;
                case VirtualKey.Left: e.Handled = true; Step(-1); break;
                case VirtualKey.Right: e.Handled = true; Step(1); break;
            }
        };
        static bool Held(VirtualKey key) =>
            (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
        void Bind(VirtualKey key, Action action, VirtualKeyModifiers modifiers = VirtualKeyModifiers.None)
        {
            var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            shortcut.Invoked += (_, e) =>
            {
                if (_disposed) return;
                if (_dialogOpen || FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox) return;
                e.Handled = true;
                if (!_disposed && (!IsBusy || key == VirtualKey.Escape)) action();
            };
            KeyboardAccelerators.Add(shortcut);
        }
        Bind(VirtualKey.Left, () => JumpMarker(-1), VirtualKeyModifiers.Menu);
        Bind(VirtualKey.Right, () => JumpMarker(1), VirtualKeyModifiers.Menu);
        Bind(VirtualKey.Left, () => MoveSelected(_selection - 1), VirtualKeyModifiers.Control);
        Bind(VirtualKey.Right, () => MoveSelected(_selection + 1), VirtualKeyModifiers.Control);
        Bind(VirtualKey.I, AddMedia, VirtualKeyModifiers.Control);
        Bind(VirtualKey.H, FreezeHere);
        Bind(VirtualKey.B, PlaceMask);
        Bind(VirtualKey.S, Split);
        Bind(VirtualKey.D, DeleteSelection);
        Bind(VirtualKey.Delete, () => { if (_focusIndex < 0) DeleteSelection(); else RemoveFocus(); });
        Bind(VirtualKey.F, BeginTarget);
        Bind(VirtualKey.Escape, () => { if (IsBusy) _operationCancellation?.Cancel(); else CancelTarget(); });
        Bind(VirtualKey.Z, () => History(false), VirtualKeyModifiers.Control);
        Bind(VirtualKey.Y, () => History(true), VirtualKeyModifiers.Control);
        Bind(VirtualKey.Z, () => History(true), VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift);
        Bind(VirtualKey.S, () => SaveProject(), VirtualKeyModifiers.Control);
        Bind(VirtualKey.E, Export, VirtualKeyModifiers.Control);
    }

    private bool SaveProject()
    {
        try
        {
            _project.Save();
            _dirty = false;
            Status("已保存");
            return true;
        }
        catch (Exception ex)
        {
            Status($"保存失败，{ex.Message}", true);
            return false;
        }
    }
}
