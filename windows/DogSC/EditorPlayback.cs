using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.System;

namespace DogSC;

public sealed partial class EditorView
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _ui =
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private PreviewSource? _active, _standby;
    private readonly MediaPlayerElement _media = new()
    {
        AreTransportControlsEnabled = false, AutoPlay = false, Stretch = Stretch.Fill, IsHitTestVisible = false
    };
    private readonly Canvas _monitorArea = new();
    private readonly Grid _outputFrame = new() { Background = Brush(0) };
    private readonly Grid _screen = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly CompositeTransform _zoom = new();
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly TextBlock _positionLabel = Label("", 13, Ink, true);
    private readonly TextBlock _lengthLabel = Label("", 13, Muted);
    private readonly TextBlock _zoomLabel = Label("", 12, Blue, true);
    private readonly TextBlock _videoMessage = Label("正在打开视频…", 14, Muted);
    private readonly Button _play = Tool(Symbol.Play, "播放 / 暂停  空格");
    private readonly Button _mute = Tool(Symbol.Volume, "预览静音");
    private int _runningClip;
    private double _clipStart;
    private bool _initialized, _playing, _muted, _firstLoad = true;
    private long _lastSeek, _clockStarted;
    private double _seekTarget, _clockPosition;

    private Grid Monitor()
    {
        var content = new Grid { Margin = new Thickness(20, 2, 20, 0) };
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(105) });
        content.Background=Brush(BackgroundColor);
        _media.RenderTransform = _zoom;
        _screen.Children.Add(_media);
        _outputFrame.Children.Add(_screen);
        SetUpVisualPreview();
        _outputFrame.CornerRadius = new CornerRadius(9);
        _monitorArea.Children.Add(_outputFrame);
        _monitorArea.SizeChanged += (_, _) => FitVideo();
        _monitorArea.DoubleTapped += (_, _) => { if (!_settingFocus && !_placingMask) TogglePlayback(); };
        Place(content, _monitorArea);
        _videoMessage.HorizontalAlignment = HorizontalAlignment.Center;
        _videoMessage.TextWrapping = TextWrapping.Wrap;
        Place(content, _videoMessage);
        SetUpFocusTarget();

        var transport = Columns(-1, 0, -1);
        var times = Row(7);
        _positionLabel.FontFamily = AppFonts.Emphasis;
        _lengthLabel.FontFamily = UiFont;
        var jump = new Button { Content = _positionLabel, Padding = new Thickness(0), BorderThickness = new Thickness(0),
            Background = Brush(0,0), VerticalAlignment=VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(jump, "跳转到时间");
        ToolTipService.SetToolTip(jump,"输入秒数，精确跳转到播放位置");
        jump.Click += async (_,_) =>
        {
            StopPlayback();
            var position = new NumberBox { Header="播放位置（秒）", Minimum=0, Maximum=_project.TimelineDuration,
                Value=Math.Round(_time,3), SmallChange=1d/_options.Fps, LargeChange=1, MinWidth=240,
                SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(position, "播放位置（秒）");
            if (await AskAsync(Modal("跳转到时间",position,"跳转")) != ContentDialogResult.Primary ||
                !double.IsFinite(position.Value) || _disposed) return;
            CancelTarget();
            Seek(position.Value);
            _selection = _runningClip;
            UpdateSelection();
        };
        times.Children.Add(jump);
        times.Children.Add(_lengthLabel);
        Place(transport, times);
        var controls = Row(7);
        controls.Children.Add(Tool(Symbol.Previous, "上一帧  ←", () => Step(-1)));
        _play.Content = Glyph(Symbol.Play, 16);
        _play.Background = Brush(Ink);
        _play.Foreground=Brush(Contrast);
        _play.Resources["ButtonBackgroundPointerOver"]=Brush(Blue);
        _play.Resources["ButtonForegroundPointerOver"]=Brush(Contrast);
        _play.Resources["ButtonBackgroundPressed"]=Brush(Ink);
        _play.CornerRadius = new CornerRadius(19);
        _play.Width = _play.Height = 34;
        _play.IsEnabled = false;
        _play.Click += (_, _) => TogglePlayback();
        controls.Children.Add(_play);
        controls.Children.Add(Tool(Symbol.Next, "下一帧  →", () => Step(1)));
        Place(transport, controls, column: 1);
        var info = Row(9);
        info.HorizontalAlignment = HorizontalAlignment.Right;
        _zoomLabel.Visibility=Visibility.Collapsed;
        _mute.Click += (_, _) =>
        {
            _muted = !_muted;
            RefreshMute();
        };
        info.Children.Add(_mute);
        info.Children.Add(_volume);
        _volume.ValueChanged+=(_,_)=>{RefreshMute();SyncMusic();};
        Place(transport, info, column: 2);
        Place(content, TransportShelf(transport), row: 1);
        InitializeTitleDrag();
        return content;
    }

    private void FitVideo()
    {
        var size=CanvasSize;
        var scale = Math.Min(_monitorArea.ActualWidth / size.Width, _monitorArea.ActualHeight / size.Height);
        if (scale <= 0 || !double.IsFinite(scale)) return;
        var canvasWidth = _outputFrame.Width = scale * size.Width;
        var canvasHeight = _outputFrame.Height = scale * size.Height;
        Canvas.SetLeft(_outputFrame, (_monitorArea.ActualWidth - canvasWidth) / 2);
        Canvas.SetTop(_outputFrame, (_monitorArea.ActualHeight - canvasHeight) / 2);

        // The camera and the focus target live inside the fitted source, excluding the black bars.
        var source = _project.Sources[_project.Clips[_runningClip].SourceIndex];
        var fit = Math.Min(canvasWidth / source.Width, canvasHeight / source.Height);
        var width = _screen.Width = fit * source.Width;
        var height = _screen.Height = fit * source.Height;
        _screen.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, height) };
        RenderViewport();
    }

    private void RenderViewport()
    {
        if (_disposed) return;
        var view = _project.ViewportAt(_time);
        var aiming = _settingFocus || _placingMask;
        UpdateVisualPreview(view, aiming);
        UpdateTitleSelection();
        if (!double.IsFinite(_screen.Width)) return;
        _zoom.ScaleX = _zoom.ScaleY = aiming ? 1 : view.Scale;
        _zoom.TranslateX = aiming ? 0 : -view.OffsetX * _screen.Width;
        _zoom.TranslateY = aiming ? 0 : -view.OffsetY * _screen.Height;
        var speed = _project.Clips[_runningClip].Speed;
        _zoomLabel.Text = aiming ? "原画定位" :
            speed > 2 ? $"{speed:0.##}×  静音预览" : $"取景 {view.Scale:0.00}×";
        if (_settingFocus) PositionTarget();
    }

    private void RefreshMute()
    {
        var audio = _project.HasAudio || _project.MusicPath != null;
        var glyph = _muted || !audio ? Symbol.Mute : Symbol.Volume;
        if (_mute.IsEnabled != audio) _mute.IsEnabled = audio;
        if (_mute.Content is not FontIcon icon || icon.Glyph != char.ConvertFromUtf32((int)glyph))
            _mute.Content = Glyph(glyph);
        if (_active != null && _active.Player.IsMuted != _muted) _active.Player.IsMuted = _muted;
        SyncMusic();
    }

    private void OpenVideo()
    {
        _ticker.Tick += Tick;
        _initialized = true;
        Seek(_time);
    }

    private void CloseVideo()
    {
        StopVisualPreview();
        _ticker.Stop();
        _ticker.Tick -= Tick;
        _media.SetMediaPlayer(null);
        _active?.Dispose();
        _standby?.Dispose();
        _active = _standby = null;
    }

    // Each player belongs to exactly one file. This keeps delayed MediaOpened/Failed
    // callbacks from old files from affecting an edit that replaced the active source.
    private sealed class PreviewSource : IDisposable
    {
        private readonly EditorView _editor;
        private readonly MediaSource _source;
        private int _generation;
        private double? _cued;
        private bool _moving;

        public MediaPlayer Player { get; } = new() { AutoPlay = false };
        public string File { get; }
        public bool Ready { get; private set; }

        public PreviewSource(EditorView editor, string file)
        {
            _editor = editor;
            File = file;
            try
            {
                _source = MediaSource.CreateFromUri(new Uri(file));
                Player.MediaOpened += Opened;
                Player.MediaEnded += Ended;
                Player.MediaFailed += Failed;
                Player.Source = _source;
            }
            catch { Dispose(); throw; }
        }

        public void Cue(double time)
        {
            if (_cued == time) return;
            Pause();
            Interlocked.Increment(ref _generation);
            // A frame boundary such as 2/30 s falls between native 100 ns ticks.
            // Truncation would select the last tick of the previous frame on a hold.
            Player.PlaybackSession.Position = TimeSpan.FromTicks((long)Math.Ceiling(time * TimeSpan.TicksPerSecond));
            _cued = time;
        }

        public void Play(double speed)
        {
            _cued = null;
            Player.PlaybackSession.PlaybackRate = speed;
            Player.Play();
            _moving = true;
        }

        public void Pause()
        {
            if (!_moving) return;
            Interlocked.Increment(ref _generation);
            Player.Pause();
            _moving = false;
        }

        private void Opened(MediaPlayer sender, object args) => _editor._ui.TryEnqueue(() =>
        {
            if (_editor._disposed || Ready) return;
            Ready = true;
            // While the file was opening the user may have scrubbed or reordered clips.
            if (_editor._active == this) _editor.Seek(_editor._time);
            else if (_editor._standby == this && _editor._playing) _editor.PrepareNext();
        });

        private void Ended(MediaPlayer sender, object args)
        {
            var generation = Volatile.Read(ref _generation);
            _editor._ui.TryEnqueue(() =>
            {
                if (_editor._disposed || _editor._active != this || !_editor._playing ||
                    !_moving || generation != _generation) return;
                _editor.Advance();
            });
        }

        private void Failed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
        {
            string message = args.ErrorMessage;
            _editor._ui.TryEnqueue(() =>
            {
                if (_editor._disposed) return;
                if (_editor._active == this) _editor.ShowPlaybackError(message);
                else if (_editor._standby == this) _editor.DropStandby();
            });
        }

        public void Dispose()
        {
            Player.MediaOpened -= Opened;
            Player.MediaEnded -= Ended;
            Player.MediaFailed -= Failed;
            Player.Dispose();
            _source?.Dispose();
        }
    }

    private void DropStandby()
    {
        _standby?.Dispose();
        _standby = null;
    }

    // Warm up at most one other input. Its player remains paused and detached until the cut.
    private void PrepareNext()
    {
        for (int i = _runningClip + 1; i < _project.Clips.Count; i++)
        {
            var clip = _project.Clips[i];
            string file = _project.Sources[clip.SourceIndex].VideoFile;
            if (_active?.File == file) continue;
            try
            {
                if (_standby?.File != file)
                {
                    DropStandby();
                    _standby = new PreviewSource(this, file);
                }
                if (_standby.Ready) _standby.Cue(clip.Start);
            }
            catch { DropStandby(); }
            return;
        }
    }

    private void ShowPlaybackError(string details)
    {
        if (_disposed) return;
        _playing = _play.IsEnabled = false;
        _play.Content = Glyph(Symbol.Play, 16);
        _ticker.Stop();
        _media.SetMediaPlayer(null);
        _active?.Dispose();
        _active = null;
        _videoMessage.Text = "无法预览视频，请检查原片。\n" + details;
        _videoMessage.Visibility = Visibility.Visible;
    }

    private void TogglePlayback()
    {
        if (_disposed || IsBusy || _active == null) return;
        if (_playing) { StopPlayback(); return; }
        CancelTarget();
        _focusIndex = -1;
        if (_time >= _project.TimelineDuration - .001) Seek(0);
        _selection = _runningClip;
        UpdateSelection();
        if (_active == null) return;
        _playing = true;
        SyncMusic();
        _play.Content = Glyph(Symbol.Pause, 16);
        if (_active.Ready)
        {
            try { ResumeClip(); }
            catch (Exception ex) { ShowPlaybackError(ex.Message); }
        }
    }

    private void ResumeClip()
    {
        var clip = _project.Clips[_runningClip];
        if (clip.IsFreeze || clip.Speed > 2)
        {
            // Native rates above 2x depend on the decoder. For fast scanning, seek
            // a paused player on a wall clock, avoiding audio bursts or a stalled cut.
            _clockStarted = Stopwatch.GetTimestamp();
            _clockPosition = _time;
        }
        else _active!.Play(clip.Speed);
        _ticker.Start();
        PrepareNext();
    }

    private void StopPlayback()
    {
        if (!_playing) return;
        _playing = false;
        SyncMusic();
        _ticker.Stop();
        _active?.Pause();
        _play.Content = Glyph(Symbol.Play, 16);
        RenderViewport();
    }

    private void FinishPlayback()
    {
        StopPlayback();
        if(_loop){ Seek(0);TogglePlayback();return; }
        Seek(_project.TimelineDuration);
        _selection = _runningClip;
        UpdateSelection();
    }

    private void Advance()
    {
        if (_runningClip + 1 >= _project.Clips.Count) { FinishPlayback(); return; }
        Seek(_clipStart + _project.Clips[_runningClip].Duration);
        _selection = _runningClip;
        UpdateSelection();
    }

    private void Step(int direction)
    {
        StopPlayback();
        CancelTarget();
        var index = direction < 0 && _time <= _clipStart + 1e-8 && _runningClip > 0 ? _runningClip - 1 : _runningClip;
        Seek(_time + direction / (30.0 * _project.Clips[index].Speed));
        _selection = _runningClip;
        _focusIndex = FindFocus();
        UpdateSelection();
    }

    private void Seek(double time)
    {
        _visualSeek++;
        _time = Math.Clamp(time, 0, _project.TimelineDuration);
        _runningClip = _project.ClipIndexAt(_time);
        _clipStart = StartOf(_runningClip);
        UpdatePlayhead();
        if (!_initialized || _disposed) return;
        try
        {
            var clip = _project.Clips[_runningClip];
            var file = _project.Sources[clip.SourceIndex].VideoFile;
            if (_active?.File != file)
            {
                _ticker.Stop();
                _active?.Pause();
                if (_standby?.File != file)
                {
                    DropStandby();
                    _standby = new PreviewSource(this, file);
                }
                (_active, _standby) = (_standby, _active);
                _media.SetMediaPlayer(_active.Player);
                FitVideo();
            }
            RefreshMute();
            _play.IsEnabled = true;
            if (!_active.Ready)
            {
                _videoMessage.Text = "正在打开视频…";
                _videoMessage.Visibility = Visibility.Visible;
                return;
            }
            _videoMessage.Visibility = Visibility.Collapsed;
            if (_firstLoad)
            {
                _play.Focus(FocusState.Programmatic);
                _firstLoad = false;
            }
            // Seeking to the exact end of a video can reset its native player.
            _seekTarget = clip.IsFreeze ? clip.Start :
                Math.Min(_project.SourceTimeAt(_time), Math.Max(clip.Start, clip.End - .001));
            _lastSeek = Environment.TickCount64;
            _active.Cue(_seekTarget);
            if (_playing) ResumeClip();
        }
        catch (Exception ex) { ShowPlaybackError(ex.Message); }
    }

    private double StartOf(int index)
    {
        double start = 0;
        for (int i = 0; i < index; i++) start += _project.Clips[i].Duration;
        return start;
    }

    private void Tick(object? sender, object e)
    {
        if (!_playing || _disposed || _active is not { Ready: true }) return;
        try { AdvanceClock(); }
        catch (Exception ex) { ShowPlaybackError(ex.Message); }
    }

    private void AdvanceClock()
    {
        if (_active == null) return;
        var clip = _project.Clips[_runningClip];
        if (clip.IsFreeze || clip.Speed > 2)
        {
            var nextTime = _clockPosition + Stopwatch.GetElapsedTime(_clockStarted).TotalSeconds;
            if (nextTime >= _clipStart + clip.Duration) { Advance(); return; }
            _time = nextTime;
            if (!clip.IsFreeze && Environment.TickCount64 - _lastSeek >= 90)
            {
                _lastSeek = Environment.TickCount64;
                _active.Cue(_project.SourceTimeAt(_time));
            }
            UpdatePlayhead();
            return;
        }

        // Let the player's source clock own A/V sync, including at non-unit speeds.
        var session = _active.Player.PlaybackSession;
        var sourceTime = session.Position.TotalSeconds;
        if (_lastSeek != 0 && Environment.TickCount64 - _lastSeek < 700 &&
            (sourceTime < _seekTarget - .04 || sourceTime > _seekTarget + .25)) return;
        _lastSeek = 0;
        var previous = _runningClip;
        while (sourceTime >= clip.End)
        {
            if (_runningClip + 1 >= _project.Clips.Count) { FinishPlayback(); return; }
            var next = _project.Clips[_runningClip + 1];
            if (next.IsFreeze || next.Speed > 2 || next.SourceIndex != clip.SourceIndex || Math.Abs(next.Start - clip.End) > .00001)
            {
                Advance();
                return;
            }
            _clipStart += clip.Duration;
            _runningClip++;
            session.PlaybackRate = next.Speed;
            clip = next;
        }
        _time = _clipStart + Math.Max(0, sourceTime - clip.Start) / clip.Speed;
        if (previous != _runningClip)
        {
            _selection = _runningClip;
            UpdateSelection();
        }
        UpdatePlayhead();
    }

    private void UpdatePlayhead()
    {
        _positionLabel.Text = Clock(_time);
        HighlightCaption();
        UpdateSeekLine();
        SyncMusic();
        if(_inspectorName=="字幕" && _captionEditing!=_project.CaptionAt(_time))RefreshCaptionDetail();
        RenderViewport();
        MoveNeedle();
    }

    // Focus points are stored in normalized source coordinates. Temporarily show
    // the uncropped original while dragging so that its entire surface is reachable.
    private bool _settingFocus, _draggingTarget;
    private double _targetX = .5, _targetY = .5;
    private readonly Border _target = new()
    {
        Width = 28, Height = 28, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(2),
        BorderBrush = Brush(0xffffff), Background = Brush(Blue, 180), IsHitTestVisible = false,
        Child = Glyph(Symbol.Add, 13)
    };
    private readonly Canvas _targetLayer = new() { Visibility = Visibility.Collapsed, Background = Brush(0, 0) };

    private void SetUpFocusTarget()
    {
        _targetLayer.Children.Add(_target);
        _screen.Children.Add(_targetLayer);
        _targetLayer.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_targetLayer).Properties.IsLeftButtonPressed) return;
            _draggingTarget = true;
            _targetLayer.CapturePointer(e.Pointer);
            Aim(e);
        };
        _targetLayer.PointerMoved += (_, e) => { if (_draggingTarget) Aim(e); };
        _targetLayer.PointerReleased += (_, e) =>
        {
            if (!_draggingTarget) return;
            Aim(e);
            _draggingTarget = false;
            _targetLayer.ReleasePointerCapture(e.Pointer);
            ConfirmTarget();
        };
        _targetLayer.PointerCaptureLost += (_, _) => _draggingTarget = false;
    }

    private bool HandleTargetKey(VirtualKey key)
    {
        switch (key)
        {
            case VirtualKey.Enter: ConfirmTarget(); return true;
            case VirtualKey.Left: _targetX = Math.Max(0, _targetX - .01); break;
            case VirtualKey.Right: _targetX = Math.Min(1, _targetX + .01); break;
            case VirtualKey.Up: _targetY = Math.Max(0, _targetY - .01); break;
            case VirtualKey.Down: _targetY = Math.Min(1, _targetY + .01); break;
            default: return false;
        }
        PositionTarget();
        return true;
    }

    private void ConfirmTarget()
    {
        bool changed = _focusIndex < 0
            ? _project.AddFocus(_time, _targetX, _targetY)
            : _project.MoveFocus(_focusIndex, _targetX, _targetY);
        CancelTarget();
        if (!changed) return;
        _focusIndex = FindFocus();
        EditApplied();
    }

    private void Aim(PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(_targetLayer).Position;
        _targetX = Math.Clamp(point.X / _screen.Width, 0, 1);
        _targetY = Math.Clamp(point.Y / _screen.Height, 0, 1);
        PositionTarget();
        args.Handled = true;
    }

    private void PositionTarget()
    {
        Canvas.SetLeft(_target, _targetX * _screen.Width - 14);
        Canvas.SetTop(_target, _targetY * _screen.Height - 14);
    }

    private int FindFocus()
    {
        var clip = _project.Clips[_runningClip];
        if (clip.IsFreeze) return -1;
        var sourceTime = _project.SourceTimeAt(_time);
        for (int i = 0; i < _project.ManualFocus.Count; i++)
        {
            var focus = _project.ManualFocus[i];
            if (focus.SourceIndex == clip.SourceIndex && focus.Time >= clip.Start && focus.Time < clip.End &&
                Math.Abs(focus.Time - sourceTime) < .01) return i;
        }
        return -1;
    }

    private void BeginTarget()
    {
        CancelMaskPlacement();
        if (_settingFocus) { CancelTarget(); return; }
        StopPlayback();
        if (_project.Clips[_runningClip].IsFreeze)
        {
            Status("定格画面保留插入时的取景，请在视频片段上添加焦点。");
            return;
        }
        _focusIndex = FindFocus();
        if (_focusIndex >= 0)
        {
            var focus = _project.ManualFocus[_focusIndex];
            _targetX = focus.X;
            _targetY = focus.Y;
        }
        else _targetX = _targetY = .5;
        _settingFocus = true;
        _targetLayer.Visibility = Visibility.Visible;
        Status("点击画面定位，或用方向键微调后按回车。Esc 取消");
        UpdateFocusTools();
        RenderViewport();
    }

    private void CancelTarget()
    {
        CancelMaskPlacement();
        if (!_settingFocus) return;
        _settingFocus = _draggingTarget = false;
        _targetLayer.Visibility = Visibility.Collapsed;
        UpdateFocusTools();
        Status("");
        RenderViewport();
    }
}
