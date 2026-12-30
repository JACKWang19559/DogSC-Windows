using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace DogSC;

public sealed partial class EditorView
{
    private string? _laneKey;
    private bool _showCues=true, _showMotion=true, _showExtra=true, _lockVideo, _lockCues;

    private void SetTracksHeight()
    {
        _tracks.Height = _needle.Height = TracksHeight;
        _scroll.Height = TracksHeight + 6;
    }

    private void RefreshLanes()
    {
        _laneKey=null;
        SetTracksHeight();
        DrawTracks();
    }

    private void ShowLaneMenu(FrameworkElement origin)
    {
        var menu = new MenuFlyout();
        void Entry(string name,bool visible,Action<bool> apply)
        {
            var option = new ToggleMenuFlyoutItem { Text=name, IsChecked=visible };
            option.Click += (_,_) => { apply(option.IsChecked); RefreshLanes(); };
            menu.Items.Add(option);
        }
        Entry(_titlesOnTop ? "动效轨道" : "字幕轨道", _showCues, b=>_showCues=b);
        Entry("运镜轨道", _showMotion, b=>_showMotion=b);
        Entry("附加轨道", _showExtra, b=>_showExtra=b);
        menu.Items.Add(new MenuFlyoutSeparator());
        Entry("锁定画面拖动和刀片", _lockVideo, b=>_lockVideo=b);
        Entry("锁定字幕拖动", _lockCues, b=>_lockCues=b);
        menu.ShowAt(origin);
    }
    private static Button TrackButton(string text, Symbol symbol, Action action, bool active=false)
    {
        var button=Tool(symbol,text,action);
        button.Content=Glyph(symbol,12);
        button.Width=button.MinWidth=18;
        button.Height=23;
        button.Padding=new Thickness(0);
        button.Foreground=Brush(active?Blue:Muted);
        return button;
    }
    private void DrawLanes()
    {
        var titlesBelow = !_titlesOnTop && _project.Titles.Count > 0;
        var music = _project.MusicPath != null;
        var extra = titlesBelow ? "动效" : music ? "配乐" : "3D";
        var key = $"{_titlesOnTop}/{extra}/{_project.Sources.Any(s => s.Visuals.Tilt != 0)}";
        if (_laneKey != key)
        {
            _laneKey = key;
            _names.Children.Clear();
            var header=TrackName("轨道", RulerHeight, Muted);
            ((StackPanel)header.Child).Children.Add(TrackButton("选择显示的轨道",Symbol.More,()=>ShowLaneMenu(header)));
            header.Background=Brush(Surface);
            header.Tapped+=(_,e)=>{ if(e.OriginalSource is TextBlock)ShowLaneMenu(header); };
            _names.Children.Add(header);
            void Lane(string text, int height, Action action)
            {
                var name = TrackName(text, height, Ink);
                name.Background = Brush(Surface);
                var row=(StackPanel)name.Child;
                var label=(TextBlock)row.Children[1];
                label.Tapped += (_,_)=>action();
                row.Children[0].Tapped += (_,_)=>action();
                if(text is "画面" or "字幕")
                {
                    bool locked=text=="画面"?_lockVideo:_lockCues;
                    row.Children.Add(TrackButton((locked?"解锁":"锁定")+text+"拖动",locked?(Symbol)0xe72e:(Symbol)0xe785,()=>{
                        if(text=="画面")_lockVideo=!_lockVideo; else _lockCues=!_lockCues;
                        RefreshLanes();
                    },locked));
                }
                if(text!="画面")
                    row.Children.Add(TrackButton("收起"+text+"轨道",Symbol.View,()=>{
                        if(text=="运镜")_showMotion=false;
                        else if(text=="字幕" || (_titlesOnTop && text=="动效"))_showCues=false;
                        else _showExtra=false;
                        RefreshLanes();
                    }));
                _names.Children.Add(name);
            }
            if (_showCues) Lane(_titlesOnTop ? "动效" : "字幕", TrackHeight,
                () => ShowSide(_titlesOnTop ? Studio.Media : Studio.Captions));
            Lane("画面", VideoHeight, () => ShowInspector("画布"));
            if (_showMotion) Lane("运镜", TrackHeight, () => ShowInspector("运镜"));
            if (_showExtra && titlesBelow) Lane(extra, TrackHeight, () => ShowSide(Studio.Media));
            else if (_showExtra && music) Lane(extra, TrackHeight, () => ShowSide(Studio.Audio));
            else if (_showExtra && _project.Sources.Any(s => s.Visuals.Tilt != 0))
                Lane(extra, TrackHeight, () => ShowInspector("背景"));
            else if (_showExtra) _names.Children.Add(new Border { Height = ExtraHeight });
        }
        foreach (int y in new[] { VideoTop, MotionTop, ExtraTop })
            Put(new Border { Width = _tracks.Width, Height = 1, Background = Brush(Divider) }, 0, y);
        _bars.Clear();
        if (_showCues && !_titlesOnTop) DrawCues();
        void Span(double start, double end, int y, string name, uint color, bool highlight)
        {
            double width = (Math.Min(end, _project.TimelineDuration) - start) * _pps - 2;
            if (width < 1) return;
            var bar = new Border { Width = width, Height = TrackHeight - 7, Background = Brush(color),
                CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(2, 0, 2, 0) };
            if (width > 28)
            {
                var text = Label(name, 11, Ink, true);
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                text.Margin = new Thickness(7, 0, 7, 0);
                bar.Child = text;
            }
            if (highlight) _bars.Add((start, end, bar));
            Put(bar, start * _pps + 1, y + 4);
        }
        if (_titlesOnTop ? _showCues : _showExtra)
            foreach (var cue in _project.Titles)
                Span(cue.Start, cue.End, _titlesOnTop ? CueTop : ExtraTop, cue.Text, Raised, true);
        if (_showExtra && !titlesBelow && music)
        {
            var mix = _project.Mix;
            Span(Math.Max(0, mix.Offset), mix.Offset + mix.MusicDuration, ExtraTop,
                Path.GetFileName(_project.MusicPath)!, Tint, false);
        }
        else if (_showExtra && !titlesBelow)
        {
            double x = 0;
            foreach (var clip in _project.Clips)
            {
                var tilt = _project.Sources[clip.SourceIndex].Visuals.Tilt;
                if (tilt != 0) Span(x, x + clip.Duration, ExtraTop, $"3D  {tilt:0.#}°", Tint, false);
                x += clip.Duration;
            }
        }
        if (_showMotion && _clicks.Count + _focusPoints.Count > 0)
        {
            var curve = new Microsoft.UI.Xaml.Shapes.Polyline
            { Stroke = Brush(Blue, 158), StrokeThickness = 1.5 };
            double duration = _project.TimelineDuration;
            int steps = Math.Clamp((int)(_tracks.Width / 4), 1, 3000);
            for (int i = 0; i <= steps; i++)
            {
                double t = duration * i / steps;
                var scale = _project.ViewportAt(t).Scale;
                curve.Points.Add(new Point(t * _pps, 31 - (scale - 1) * 12));
            }
            Put(curve, 0, MotionTop);
            DrawPoints(_clicks, MotionTop, HoldColor);
            DrawPoints(_focusPoints, MotionTop + TrackHeight / 2, Mint);
        }
        HighlightBars();
    }

    private void DrawOverview()
    {
        var width = _overview.ActualWidth;
        if (_disposed || width < 1) return;
        _overview.Children.Clear();
        double x = 0;
        double pixels = width / _project.TimelineDuration;
        foreach (var clip in _project.Clips)
        {
            double extent = clip.Duration * pixels;
            var line = new Border { Height = 4, Width = Math.Max(1, extent - 2),
                CornerRadius = new CornerRadius(2), Background = Brush(Muted, 125) };
            Canvas.SetTop(line, 6);
            Canvas.SetLeft(line, x);
            _overview.Children.Add(line);
            x += extent;
        }
        _overview.Children.Add(_overviewCursor);
        PositionOverview();
    }

    private void PositionOverview()
    {
        if (_overview.ActualWidth <= 0 || !(_tracks.Width > 0)) return;
        _overviewCursor.Width = _overview.ActualWidth / _timelineZoom.Value;
        Canvas.SetLeft(_overviewCursor, _overview.ActualWidth * _scroll.HorizontalOffset / _tracks.Width);
        Canvas.SetTop(_overviewCursor, 1);
    }

    private void ClipMenu(Point p)
    {
        if (p.Y < VideoTop || p.Y >= MotionTop) return;
        StopPlayback();
        Seek(p.X / _pps);
        _selection = _runningClip;
        UpdateSelection();
        var menu = new MenuFlyout();
        void Add(string name, Action run)
        {
            var item = new MenuFlyoutItem { Text = name };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        Add("在此分割", Split);
        Add("插入定格", FreezeHere);
        foreach (var speed in new[] { .5, 1, 2 }) Add($"速度  {speed:0.#}×", () => SetSpeed(speed));
        Add("删除片段", DeleteSelection);
        menu.ShowAt(_tracks, p);
    }
}
