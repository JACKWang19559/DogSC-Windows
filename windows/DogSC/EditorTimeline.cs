using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text.Json;
using Windows.Media.Editing;
using Windows.Storage;

namespace DogSC;

public sealed partial class EditorView
{
    private const int RulerHeight = 28, VideoHeight = 90, TrackHeight = 37;
    private const int CueTop = RulerHeight;
    private int VideoTop => CueTop + (_showCues ? TrackHeight : 0);
    private int MotionTop => VideoTop + VideoHeight;
    private int ExtraTop => MotionTop + (_showMotion ? TrackHeight : 0);
    private int ExtraHeight => !_showExtra ? 0 :
        ((!_titlesOnTop && _project.Titles.Count > 0) || _project.MusicPath != null ||
         _project.Sources.Any(s => s.Visuals.Tilt != 0)) ? TrackHeight : RulerHeight;
    private int TracksHeight => ExtraTop + ExtraHeight;
    private readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Enabled,
        VerticalScrollMode = ScrollMode.Disabled, ZoomMode = ZoomMode.Disabled, IsTabStop = false
    };
    private readonly Canvas _tracks = new() { Background = Brush(Surface) };
    private readonly Grid _needle = new() { Width = 12, IsHitTestVisible = false };
    private readonly Slider _timelineZoom = new()
    {
        Minimum = 1, Maximum = 8, StepFrequency = .25, Value = 1, Width = 106, IsThumbToolTipEnabled = false
    };
    private readonly Button _undo = Tool(Symbol.Undo, "撤销  Ctrl+Z");
    private readonly Button _redo = Tool(Symbol.Redo, "重做  Ctrl+Y");
    private readonly Button _delete = Tool(Symbol.Delete, "删除选中片段  D 或 Delete");
    private readonly TextBlock _summary = Label("", 12, Muted);
    private readonly List<Border> _clipEdges = [];
    private readonly List<(double Time, int Index)> _clicks = [], _focusPoints = [];
    private readonly List<(double Time, int Index)> _flags = [];
    private readonly StackPanel _markerButtons = Row(2);
    private readonly Dictionary<string, double[]> _recordingMarkers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<BitmapImage>> _thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private bool _cutMode, _panMode, _panActive;
    private double _panX,_panOffset;
    private readonly Canvas _overview = new() { Height=16, Background=Brush(Raised) };
    private readonly Border _overviewCursor=new(){Height=14,CornerRadius=new CornerRadius(3), BorderThickness=new Thickness(1), BorderBrush=Brush(Muted)};
    private readonly StackPanel _names=new();
    private readonly Button _cutModeButton=Tool(Symbol.Cut,"刀片工具");
    private readonly Button _panModeButton=Tool((Symbol)0xe7c9,"抓手工具");
    private readonly Button _arrowModeButton=Tool((Symbol)0xe8b0,"选择工具");
    private bool _titlesOnTop => _project.Titles.Count>0 && _project.Captions.Count==0;
    private const uint HoldColor = 0xffbf68;
    private static readonly uint[] ClipColors = [Blue, Mint, 0xc9a1ff, 0xf68ca1, 0x6acef7];
    private static uint SourceColor(int index) => ClipColors[index % ClipColors.Length];
    private int _dragFrom = -1, _dragTo = -1;
    private double _dragX;
    private readonly Border _insertion = new()
    {
        Width = 4, Height = VideoHeight + 4, Background = Brush(Mint), CornerRadius = new CornerRadius(2)
    };
    private bool _scrubbing;
    private double _pps = 1;

    private Border Timeline()
    {
        SetTracksHeight();
        var panel = new StackPanel();
        var tools = Columns(0, -1, 0);
        tools.Margin = new Thickness(10, 5, 10, 5);
        var actions = Row(2);
        var modes=Row(1);
        void Mode(int mode)
        {
            _cutMode=mode==1;_panMode=mode==2;
            var buttons=new[]{_arrowModeButton,_cutModeButton,_panModeButton};
            for(int i=0;i<3;i++)buttons[i].Background=i==mode?Brush(Surface):Brush(0,0);
        }
        _arrowModeButton.Click+=(_,_)=>Mode(0);
        _cutModeButton.Click+=(_,_)=>Mode(1);
        _panModeButton.Content=Glyph((Symbol)0xe759,15);
        _panModeButton.Click+=(_,_)=>Mode(2);
        modes.Children.Add(_arrowModeButton);modes.Children.Add(_cutModeButton);modes.Children.Add(_panModeButton);
        Mode(0);
        actions.Children.Add(new Border{Background=Brush(Raised),Child=modes,CornerRadius=new CornerRadius(8),Padding=new Thickness(2)});
        actions.Children.Add(Rule());
        _undo.Click += (_, _) => History(false);
        _redo.Click += (_, _) => History(true);
        _delete.Click += (_, _) => DeleteSelection();
        actions.Children.Add(_undo);
        actions.Children.Add(_redo);
        actions.Children.Add(Rule());
        actions.Children.Add(Tool(Symbol.Switch, "在播放头处分割  S", Split));
        actions.Children.Add(_delete);
        _moveLeft.Click += (_, _) => MoveSelected(_selection - 1);
        _moveRight.Click += (_, _) => MoveSelected(_selection + 1);
        _freeze.Click += (_, _) => FreezeHere();
        actions.Children.Add(Rule());
        _secondaryTools.Children.Add(_moveLeft);
        _secondaryTools.Children.Add(_moveRight);
        _secondaryTools.Children.Add(_freeze);
        actions.Children.Add(_secondaryTools);
        actions.Children.Add(Tool(Symbol.Add,"添加素材",AddMedia));
        actions.Children.Add(Tool(Symbol.ZoomIn, "单击原画设置手动焦点  F", BeginTarget));
        actions.Children.Add(Rule());
        var ai=Tool(AssistantMark(15,Blue),"智能剪辑助手",()=>ToggleSide(Studio.Assistant),"AI 剪辑");
        ai.Background=Brush(0,0);ai.Foreground=Brush(Blue);
        actions.Children.Add(ai);
        _markerButtons.Children.Add(Rule());
        _markerButtons.Children.Add(Tool(Symbol.Back, "上一标记  Alt+←", () => JumpMarker(-1)));
        var flag = Glyph(Symbol.Flag, 13);
        flag.Foreground = Brush(0xff8b89);
        _markerButtons.Children.Add(flag);
        _markerButtons.Children.Add(Tool(Symbol.Forward, "下一标记  Alt+→", () => JumpMarker(1)));
        actions.Children.Add(_markerButtons);
        Place(tools, actions);
        _summary.Margin = new Thickness(16, 0, 0, 0);
        _summary.TextTrimming = TextTrimming.CharacterEllipsis;
        _summary.Visibility=Visibility.Collapsed;
        Place(tools,_summary,column:1);
        var zoom = Row(3);
        zoom.Children.Add(Tool(Symbol.Pictures,"项目素材",()=>ToggleSide(Studio.Media)));
        zoom.Children.Add(Tool(Symbol.Audio,"配乐与波形",()=>ToggleSide(Studio.Audio)));
        var snapper=Tool(Symbol.Attach,"切换时间线吸附");
        snapper.Click+=(_,_)=>{_snap=!_snap;snapper.Foreground=Brush(_snap?Blue:Muted);};
        zoom.Children.Add(snapper);
        zoom.Children.Add(Tool(Symbol.View,"显示或隐藏字幕",()=>{_project.CaptionStyle=_project.CaptionStyle with{Visible=!_project.CaptionStyle.Visible};EditApplied();}));
        zoom.Children.Add(Rule());
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_timelineZoom, "时间线缩放");
        zoom.Children.Add(Tool(Symbol.Remove, "缩小时间线", () => _timelineZoom.Value = Math.Max(1, _timelineZoom.Value - 1)));
        _timelineZoom.ValueChanged += (_, _) =>
        {
            DrawTracks();
            _ui.TryEnqueue(()=>{if(!_disposed)RevealNeedle();});
        };
        zoom.Children.Add(_timelineZoom);
        zoom.Children.Add(Tool(Symbol.Add, "放大时间线", () => _timelineZoom.Value = Math.Min(8, _timelineZoom.Value + 1)));
        zoom.Children.Add(Tool(Symbol.Zoom, "时间线适应窗口", () => _timelineZoom.Value = 1));
        Place(tools, zoom, column: 2);
        panel.Children.Add(tools);

        var body = Columns(98, -1);
        Place(body,_names);
        _scroll.Margin=new Thickness(11,0,11,0);
        _needle.Children.Add(new Border { Width = 2, Background = Brush(Blue) });
        _needle.Children.Add(new Border
        {
            Background = Brush(Blue), Height = 12, CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Top
        });
        _needle.Children.Add(new Border { Width=4,Height=4,CornerRadius=new CornerRadius(2),Background=Brush(Contrast),VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,4,0,0) });
        _tracks.PointerPressed += ScrubStart;
        _tracks.RightTapped+=(_,e)=>ClipMenu(e.GetPosition(_tracks));
        _tracks.PointerMoved += (_, e) =>
        {
            if (!_scrubbing) return;
            if (_panActive){_scroll.ChangeView(Math.Max(0,_panOffset+_panX-e.GetCurrentPoint(_scroll).Position.X),null,null,true);return;}
            if (_dragCue != null) DragCue(e.GetCurrentPoint(_tracks).Position.X, false);
            else if (_dragFrom >= 0) PreviewMove(e.GetCurrentPoint(_tracks).Position.X);
            else Scrub(e, false);
        };
        _tracks.PointerReleased += (_, e) =>
        {
            if (_dragCue != null) DragCue(e.GetCurrentPoint(_tracks).Position.X, true);
            if (_dragFrom >= 0) PreviewMove(e.GetCurrentPoint(_tracks).Position.X);
            int to = _dragTo;
            ResetDrag();
            _tracks.ReleasePointerCapture(e.Pointer);
            if (to >= 0 && to != _selection) MoveSelected(to);
        };
        _tracks.PointerCaptureLost += (_, _) => ResetDrag();
        _tracks.PointerCanceled += (_, _) => ResetDrag();
        ToolTipService.SetToolTip(_tracks, "拖动主画面调整顺序，拖动字幕条移动字幕，拖动两端调整起止时间");
        _scroll.Content = _tracks;
        _scroll.SizeChanged += (_, _) =>
        {
            DrawTracks();
            RevealNeedle();
        };
        Place(body, _scroll, column: 1);
        panel.Children.Add(body);
        var baseLine=Columns(98,-1);
        baseLine.Height=24;
        _overview.Margin=new Thickness(11,0,11,0);
        _overview.VerticalAlignment=VerticalAlignment.Center;
        Place(baseLine,TrackName("全览",24,Muted));
        Place(baseLine,_overview,column:1);
        _overview.SizeChanged+=(_,_)=>DrawOverview();
        _scroll.ViewChanged+=(_,_)=>PositionOverview();
        _overview.PointerPressed+=(_,e)=>{StopPlayback();Seek(e.GetCurrentPoint(_overview).Position.X/Math.Max(1,_overview.ActualWidth)*_project.TimelineDuration);_selection=_runningClip;UpdateSelection();};
        panel.Children.Add(baseLine);
        return new Border
        {
            Background = Brush(Surface), BorderBrush = Brush(Divider),
            BorderThickness = new Thickness(0, 1, 0, 0), Child = panel
        };
    }

    private void ResetDrag()
    {
        if (_dragCue != null) { _dragCue = null; DrawTracks(); }
        _panActive=false;
        _dragFrom = _dragTo = -1;
        _scrubbing = false;
        _tracks.Children.Remove(_insertion);
    }

    private void PreviewMove(double x)
    {
        if (Math.Abs(x - _dragX) < 5 && _dragTo < 0) return;
        _dragTo = _project.ClipIndexAt(x / _pps);
        if (_dragTo == _dragFrom)
        {
            _tracks.Children.Remove(_insertion);
            return;
        }
        var edge = StartOf(_dragTo + (_dragTo > _dragFrom ? 1 : 0)) * _pps;
        var left = Math.Clamp(edge - 2, 0, Math.Max(0, _tracks.Width - 4));
        if (!_tracks.Children.Contains(_insertion)) Put(_insertion, left, VideoTop - 2);
        else Canvas.SetLeft(_insertion, left);
        var relative = x - _scroll.HorizontalOffset;
        if (relative < 18 || relative > _scroll.ActualWidth - 18)
            _scroll.ChangeView(Math.Max(0, _scroll.HorizontalOffset + (relative < 18 ? -28 : 28)), null, null, true);
    }

    private void JumpMarker(int direction)
    {
        if (_flags.Count == 0) { Status("当前时间线没有录制标记"); return; }
        StopPlayback();
        CancelTarget();
        var index = direction > 0 ? _flags.FindIndex(p => p.Time > _time + .01) :
            _flags.FindLastIndex(p => p.Time < _time - .01);
        if (index < 0) index = direction > 0 ? 0 : _flags.Count - 1;
        _focusIndex = -1;
        Seek(_flags[index].Time);
        _selection = _runningClip;
        UpdateSelection();
    }

    private static Border TrackName(string name, double height, uint color)
    {
        var row = Row(3);
        var glyph=Glyph(name switch{"字幕"=>Symbol.Caption,"画面"=>Symbol.Video,"运镜"=>Symbol.ZoomIn,"动效"=>Symbol.Favorite,"配乐"=>Symbol.Audio,_=>Symbol.Library},12);
        glyph.Foreground=Brush(Muted);
        row.Children.Add(glyph);
        row.Children.Add(Label(name, 11,color,true));
        return new Border
        {
            Height = height, Child = row, Padding = new Thickness(7, 0, 0, 0),
            BorderBrush = Brush(Divider), BorderThickness = new Thickness(0, 1, 1, 0)
        };
    }

    private void ScrubStart(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(_tracks).Properties.IsLeftButtonPressed) return;
        StopPlayback();
        CancelTarget();
        _scrubbing = _tracks.CapturePointer(e.Pointer);
        var p = e.GetCurrentPoint(_tracks).Position;
        if(_panMode){_panX=e.GetCurrentPoint(_scroll).Position.X;_panOffset=_scroll.HorizontalOffset;_panActive=true;return;}
        if(_cutMode && !_lockVideo){Scrub(e,false);ResetDrag();Split();return;}
        if ((_titlesOnTop && p.Y >= CueTop && p.Y < VideoTop) || (!_titlesOnTop && p.Y>=ExtraTop && _project.Titles.Count>0))
        {
            int title=_project.Titles.ToList().FindLastIndex(c=>c.Start<=p.X/_pps&&c.End>p.X/_pps);
            if(title>=0){ResetDrag();ShowSide(Studio.Media);SelectTitle(title);e.Handled=true;return;}
        }
        if (p.Y>=ExtraTop && (_titlesOnTop||_project.Titles.Count==0))
        {
            if (_project.MusicPath!=null) ShowSide(Studio.Audio);
            else ShowInspector("背景");
        }
        if (p.Y >= CueTop && p.Y < VideoTop && !_titlesOnTop)
        {
            if (_studio != Studio.Captions) ShowSide(Studio.Captions);
            if (!_lockCues && _scrubbing && _project.CaptionAt(p.X / _pps) is { } cue)
            {
                _dragCue = cue;
                _dragX = p.X;
                var edge = Math.Min(10, (cue.End - cue.Start) * _pps * .28);
                _cueHandle = p.X - cue.Start * _pps < edge ? -1 : cue.End * _pps - p.X < edge ? 1 : 0;
                JumpToCaption(cue);
                e.Handled = true;
                return;
            }
        }
        Scrub(e, true);
        if (_scrubbing && p.Y >= VideoTop && p.Y < MotionTop)
        {
            _titleIndex=-1;UpdateTitleSelection();SwitchInspector("画布");
            if (!_lockVideo) _dragFrom = _selection;
            _dragX = p.X;
        }
        e.Handled = true;
    }

    private void Scrub(PointerRoutedEventArgs e, bool snap)
    {
        var point = e.GetCurrentPoint(_tracks).Position;
        var time = point.X / _pps;
        var track = point.Y - MotionTop;
        _focusIndex = -1;
        if (snap && _snap && (point.Y<RulerHeight || (_showMotion && track>=0 && track<TrackHeight)))
        {
            var points = point.Y < RulerHeight ? _flags : track<TrackHeight/2 ? _clicks : _focusPoints;
            var distance = 9 / _pps;
            foreach (var p in points)
            {
                var delta = Math.Abs(p.Time - point.X / _pps);
                if (delta >= distance) continue;
                distance = delta;
                time = p.Time;
                if (track >= TrackHeight/2) _focusIndex = p.Index;
            }
        }
        Seek(time);
        _selection = _runningClip;
        UpdateSelection();
    }

    private void MoveNeedle()
    {
        HighlightBars();
        Canvas.SetLeft(_needle, _time * _pps - 6);
        if (!_scrubbing) RevealNeedle();
    }

    private void RevealNeedle()
    {
        var width = _scroll.ActualWidth;
        if (width <= 0 || _timelineZoom.Value <= 1) return;
        var x = _time * _pps;
        if (x < _scroll.HorizontalOffset || x > _scroll.HorizontalOffset + width - 1)
            _scroll.ChangeView(Math.Max(0, x - width * .2), null, null, true);
    }

    private void Put(UIElement child, double x, double y)
    {
        Canvas.SetLeft(child, x);
        Canvas.SetTop(child, y);
        child.IsHitTestVisible = false;
        _tracks.Children.Add(child);
    }

    private void DrawTracks()
    {
        if (_disposed || _scroll.ActualWidth < 1) return;
        if (_tracks.Height != TracksHeight) SetTracksHeight();
        _tracks.Children.Clear();
        _cueBar=null;
        _clipEdges.Clear();
        var width = _tracks.Width = _scroll.ActualWidth * _timelineZoom.Value;
        _pps = (width - 2) / _project.TimelineDuration;
        DrawRuler(width);
        double start = 0;
        for (int i = 0; i < _project.Clips.Count; i++)
        {
            var clip = _project.Clips[i];
            DrawClip(i, clip, start * _pps, clip.Duration * _pps);
            start += clip.Duration;
        }
        DrawLanes();
        DrawOverview();
        Put(_needle, _time * _pps - 6, 0);
        HighlightSelection();
    }

    private void DrawRuler(double width)
    {
        var unit = Math.Pow(10, Math.Floor(Math.Log10(76 / _pps)));
        var step = unit * new[] { 1, 2, 5, 10 }.First(v => v * unit * _pps >= 75);
        for (int tick = 0; tick * step * _pps / 5 < width; tick++)
        {
            double t = tick * step / 5;
            bool major = tick % 5 == 0;
            Put(new Border { Width = 1, Height = major ? 11 : 5, Background = Brush(Divider) },
                t * _pps, RulerHeight - (major ? 11 : 5));
            if (major && t * _pps + 65 <= width)
                Put(Label(Clock(t, step < 1), 11, Muted), t * _pps + 5, 3);
        }
        double last = -20;
        foreach (var (time, _) in _flags)
        {
            var x = time * _pps;
            if (x - last < 8) continue;
            var flag = Glyph(Symbol.Flag, 13);
            flag.Foreground = Brush(0xff8b89);
            Put(flag, Math.Clamp(x - 3, 0, Math.Max(0, width - 14)), RulerHeight - 14);
            last = x;
        }
    }

    private void DrawClip(int index, DogSC.Core.Clip clip, double x, double width)
    {
        var w = Math.Max(1, width - 1);
        var bg = new Grid
        {
            Width = w, Height = VideoHeight - 4, Background = Brush(Raised),
            CornerRadius = new CornerRadius(5)
        };
        var video = _project.Sources[clip.SourceIndex];
        var color = clip.IsFreeze ? HoldColor : SourceColor(clip.SourceIndex);
        if (!video.Visuals.Masks.IsDefaultOrEmpty)
        {
            if (w > 42) bg.Children.Add(new Border
            {
                Child = Label("已遮挡", 10, Muted), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6)
            });
        }
        else if (_thumbnails.TryGetValue(video.VideoFile, out var thumbs) && thumbs.Count > 0 && w > 6)
        {
            var cells = new StackPanel { Orientation = Orientation.Horizontal };
            var count = Math.Max(1, (int)Math.Ceiling(w / 142));
            for (int i = 0; i < count; i++)
            {
                var source = clip.Start + (clip.End - clip.Start) * (i + .5) / count;
                var frame = Math.Clamp((int)(source / video.Duration * thumbs.Count), 0, thumbs.Count - 1);
                cells.Children.Add(new Image { Width = w / count, Height = VideoHeight - 4,
                    Stretch = Stretch.UniformToFill, Source = thumbs[frame] });
            }
            bg.Children.Add(cells);
        }
        void Badge(string text, HorizontalAlignment side)
        {
            bg.Children.Add(new Border
            {
                Child=Label(text,10,0xffffff,true),Padding=new Thickness(5,2,5,2),Margin=new Thickness(5),
                Background=Brush(0x0a1323,186),CornerRadius=new CornerRadius(5),
                HorizontalAlignment=side,VerticalAlignment=VerticalAlignment.Top
            });
        }
        if(w>55)Badge(clip.IsFreeze?"定格":$"第 {index+1} 段",HorizontalAlignment.Left);
        if(w>100)Badge($"{clip.Duration:0.0}s",HorizontalAlignment.Right);
        var edge = new Border { CornerRadius = new CornerRadius(5) };
        _clipEdges.Add(edge);
        bg.Children.Add(edge);
        Put(bg, x, VideoTop + 2);
    }

    private void HighlightSelection()
    {
        for (int i = 0; i < _clipEdges.Count; i++)
        {
            _clipEdges[i].BorderThickness = new Thickness(i == _selection ? 2 : 1);
            _clipEdges[i].BorderBrush = i == _selection && _inspectorName=="画布" ? Brush(Blue) : Brush(0,0);
        }
    }

    // Convert source markers once per edit. A long recording can have many thousands
    // of pointer samples, so only render distinct screen positions at the current scale.
    private void MapPoints()
    {
        _clicks.Clear();
        _flags.Clear();
        _focusPoints.Clear();
        double start = 0;
        foreach (var clip in _project.Clips)
        {
            if (!clip.IsFreeze)
            {
                var source = _project.Sources[clip.SourceIndex];
                double Timeline(double time) => start + (time - clip.Start) / clip.Speed;
                var samples = source.Samples;
                int lo = 0, hi = samples.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (samples[mid].Time < clip.Start) lo = mid + 1;
                    else hi = mid;
                }
                for (int i = lo; i < samples.Length && samples[i].Time < clip.End; i++)
                    if (samples[i].Click) _clicks.Add((Timeline(samples[i].Time), i));
                for (int i = 0; i < _project.ManualFocus.Count; i++)
                {
                    var point = _project.ManualFocus[i];
                    if (point.SourceIndex == clip.SourceIndex && point.Time >= clip.Start && point.Time < clip.End)
                        _focusPoints.Add((Timeline(point.Time), i));
                }
                if (!_recordingMarkers.TryGetValue(source.VideoFile, out var markers))
                {
                    try { markers = [.. MediaImport.ReadMarkers(_project, clip.SourceIndex)]; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                    {
                        markers = [];
                        Status("无法读取录制标记", true);
                    }
                    _recordingMarkers[source.VideoFile] = markers;
                }
                for (int i = 0; i < markers.Length; i++)
                    if (markers[i] >= clip.Start && markers[i] < clip.End)
                        _flags.Add((Timeline(markers[i]), i));
            }
            start += clip.Duration;
        }
        _markerButtons.Visibility = _flags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DrawPoints(List<(double Time, int Index)> points, int y, uint color)
    {
        double previous = -10;
        foreach (var (time, _) in points)
        {
            var x = time * _pps;
            if (x - previous < 5) continue;
            previous = x;
            Put(new Border
            {
                Width = 10, Height = 10, Background = Brush(color),
                CornerRadius = new CornerRadius(points == _clicks ? 5 : 2)
            }, Math.Clamp(x - 5, 0, Math.Max(0, _tracks.Width - 10)), y + 4);
        }
    }

    private async Task ReadThumbnailsAsync()
    {
        foreach (var video in _project.Sources)
        {
            if (_disposed) return;
            var frames = new List<BitmapImage>();
            if (!_thumbnails.TryAdd(video.VideoFile, frames)) continue;
            await LoadFramesAsync(video, frames);
            if (!_disposed && frames.Count > 0) { DrawTracks(); if(_studio==Studio.Media)RefreshMedia(); }
        }
    }

    private async Task LoadFramesAsync(VideoSource video, List<BitmapImage> frames)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(video.VideoFile);
            if (_disposed) return;
            var composition = new MediaComposition();
            var clip = await MediaClip.CreateFromFileAsync(file);
            composition.Clips.Add(clip);
            int count = Math.Clamp((int)Math.Ceiling(video.Duration * 2), 1, 24);
            for (int i = 0; i < count && !_disposed; i++)
            {
                var t = TimeSpan.FromSeconds(clip.OriginalDuration.TotalSeconds * (i + .5) / count);
                using var stream = await composition.GetThumbnailAsync(t, 192, 108, VideoFramePrecision.NearestKeyFrame);
                if (_disposed) return;
                var image = new BitmapImage();
                await image.SetSourceAsync(stream);
                frames.Add(image);
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("缩略图不可用：" + ex.Message); }
    }
}
