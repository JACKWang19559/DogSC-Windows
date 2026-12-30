using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DogSC;

public sealed partial class EditorView
{
    private const uint CueColor = Blue;
    private readonly List<(double Start, double End, Border Bar)> _bars = [];
    private void HighlightBars()
    {
        foreach (var (start, end, bar) in _bars)
        {
            var active = _time >= start && _time < end;
            if (bar.Tag is bool old && old == active) continue;
            bar.Tag = active;
            bar.Background = Brush(active ? Blue : Raised);
            bar.BorderBrush = active ? Brush(Contrast, 180) : Brush(0, 0);
            if (bar.Child is TextBlock text) text.Foreground = Brush(active ? Contrast : Ink);
        }
    }
    private Caption? _dragCue;
    private int _cueHandle;
    private Border? _cueBar;

    private void DrawCues()
    {
        _cueBar = null;
        Put(new Border { Width = _tracks.Width, Height = 1, Background = Brush(Divider) }, 0, CueTop);
        if (_project.Captions.Count == 0)
        {
            Put(Label("点此添加或导入字幕", 11, 0x798599), 10, CueTop + 5);
            return;
        }
        double previous = -2;
        foreach (var cue in _project.Captions)
        {
            var x = cue.Start * _pps;
            if (x - previous < 1 && cue != _dragCue) continue;
            previous = x;
            var w = (cue.End - cue.Start) * _pps;
            var bar = new Border
            {
                Height = TrackHeight - 6, Width = Math.Max(1, w - 2),
                CornerRadius = new CornerRadius(4), Background = Brush(Raised),
                BorderBrush = Brush(CueColor), BorderThickness = new Thickness(w > 10 ? 3 : 0,0,w > 10 ? 3 : 0,0),
                Opacity = _project.CaptionStyle.Visible ? 1 : .55
            };
            if (w > 28)
            {
                var label = Label(cue.Text.Replace('\n', ' '), 11, Ink, true);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.Margin = new Thickness(6,0,6,0);
                bar.Child = label;
            }
            _bars.Add((cue.Start, cue.End, bar));
            if (cue == _dragCue) _cueBar = bar;
            Put(bar, x+1, CueTop+3);
        }
    }

    private void DragCue(double x, bool commit)
    {
        if (_dragCue is not { } cue) return;
        var cues = _project.Captions;
        var index = CaptionIndex(cue);
        if (index >= cues.Count || cue != cues[index]) return;
        var min = index == 0 ? 0 : cues[index-1].End;
        var max = index+1 == cues.Count ? _project.TimelineDuration : cues[index+1].Start;
        var delta = Math.Abs(x - _dragX) < 3 ? 0 : (x - _dragX) / _pps;
        var length = Math.Min(.05, cue.End - cue.Start);
        var a = cue.Start;
        var b = cue.End;
        if (_cueHandle < 0) a = Math.Clamp(a + delta, min, Math.Max(min, b - length));
        else if (_cueHandle > 0) b = Math.Clamp(b + delta, Math.Min(max, a + length), max);
        else
        {
            delta = Math.Clamp(delta, Math.Min(0, min - a), Math.Max(0, max - b));
            a += delta;
            b += delta;
        }
        if (_cueBar == null) DrawTracks();
        if (_cueBar != null)
        {
            Canvas.SetLeft(_cueBar, a * _pps + 1);
            _cueBar.Width = Math.Max(1, (b - a) * _pps - 2);
            _cueBar.Background = Brush(0x685195);
        }
        if (!commit)
        {
            Status($"字幕  {Clock(a)} – {Clock(b)}");
            return;
        }
        if (Math.Abs(a - cue.Start) + Math.Abs(b - cue.End) < 1e-8) return;
        var updated = cues.ToArray();
        updated[index] = cue with { Start = a, End = b };
        if (!_project.SetCaptions(updated)) return;
        _time = a;
        _selection = _project.ClipIndexAt(a);
        _dragCue = null;
        EditApplied();
    }
}
