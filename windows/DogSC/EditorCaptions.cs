using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace DogSC;

public sealed partial class EditorView
{
    private enum Studio { None, Media, Titles, Captions, Audio, Assistant }
    private Studio _studio;
    private readonly ColumnDefinition _sideColumn = new();
    private readonly Dictionary<Studio,FrameworkElement> _sections = [];
    private readonly Grid _captionPane = new() { Margin = new Thickness(11, 0, 11, 8) };
    private readonly TextBlock _cueTitle = Label("字幕", 15, Ink, true);
    private readonly StackPanel _cueRows = new() { Spacing = 2 };
    private readonly ScrollViewer _cueScroll = new();
    private readonly Button _writeSrt = Tool(Symbol.Download, "导出 SRT 字幕", text: "导出 SRT");
    private readonly Button _recognize = Tool(Symbol.Microphone, "本地语音识别", text: "识别字幕", primary: true);
    private readonly Button _previousCues = Tool(Symbol.Back, "上一页字幕");
    private readonly Button _nextCues = Tool(Symbol.Forward, "下一页字幕");
    private readonly TextBlock _pageNumber = Label("", 12, Muted);
    private const int PageLength = 60;
    private int _cuePage;
    private Caption? _highlight;
    private Border? _highlightRow;
    private bool _dialogOpen;
    private static TextBlock Hint(string message, uint color = Muted)
    {
        var label = Label(message, 12, color);
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }

    private Border StudioSide()
    {
        var side = new Grid();
        _sections.Add(Studio.Media,MediaShelf());
        _sections.Add(Studio.Titles,TitleShelf());
        _sections.Add(Studio.Captions,_captionPane);
        _sections.Add(Studio.Audio,AudioShelf());
        _sections.Add(Studio.Assistant,AssistantPanel());
        foreach(var item in _sections.Values){item.Visibility=Visibility.Collapsed;side.Children.Add(item);}
        var header = new StackPanel { Spacing = 11 };
        var paneTitle = Pair(_cueTitle, Tool(Symbol.DockLeft,"收起字幕面板",()=>ShowSide(Studio.None)));
        paneTitle.Height=44;
        header.Children.Add(paneTitle);
        header.Children.Add(Line());
        var add = Plain("＋  在播放头添加","在播放头添加字幕",()=>EditCaption(null));
        add.HorizontalAlignment=HorizontalAlignment.Stretch;
        var more = Tool(Symbol.More,"字幕工具");
        var menu = new MenuFlyout();
        void Option(string name, Action action)
        {
            var item = new MenuFlyoutItem { Text=name };
            item.Click+=(_,_)=>action();
            menu.Items.Add(item);
        }
        Option("本地语音识别",Recognize);
        Option("导入 SRT 字幕",ReadSrt);
        Option("导出 SRT 字幕",WriteSrt);
        Option("字幕样式",CaptionOptions);
        more.Flyout=menu;
        var buttons=Pair(add,more);
        buttons.ColumnSpacing=6;
        header.Children.Add(buttons);
        header.Children.Add(DetailButton("全部字幕的样式","",()=>ShowInspector("字幕")));
        var navigation = Row(0);
        _previousCues.Click += (_, _) => FillCuePage(_cuePage - 1);
        _nextCues.Click += (_, _) => FillCuePage(_cuePage + 1);
        navigation.Children.Add(_previousCues);
        navigation.Children.Add(_pageNumber);
        navigation.Children.Add(_nextCues);
        _writeSrt.Click+=(_,_)=>WriteSrt();
        _recognize.Click+=(_,_)=>Recognize();
        _cueScroll.Content = _cueRows;
        _cueScroll.Margin = new Thickness(0, 8, 0, 8);
        _captionPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _captionPane.RowDefinitions.Add(new RowDefinition());
        _captionPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(_captionPane, header);
        Place(_captionPane, _cueScroll, 1);
        var footer = new StackPanel { Spacing=6 };
        footer.Children.Add(navigation);
        var tools = Row(5);
        tools.Children.Add(_recognize);
        tools.Children.Add(Tool(Symbol.OpenFile,"导入 SRT 字幕",ReadSrt));
        tools.Children.Add(_writeSrt);
        footer.Children.Add(tools);
        Place(_captionPane,footer,2);
        return new Border { Child = side, BorderBrush = Brush(Divider), BorderThickness = new Thickness(0,0,1,0),
            Background = Brush(Surface), Visibility = Visibility.Collapsed };
    }

    private void ToggleSide(Studio side) => ShowSide(_studio == side ? Studio.None : side);

    private void ShowSide(Studio side)
    {
        _studio = side;
        var container = (Border)_work.Children[2];
        container.Visibility = side == Studio.None ? Visibility.Collapsed : Visibility.Visible;
        foreach(var (key,section) in _sections)
        {
            section.Visibility = key==side ? Visibility.Visible : Visibility.Collapsed;
            if (key==side) Reveal(section);
        }
        UpdateRail(side);
        if (side == Studio.Assistant && _assistantScan == null) _ = RefreshAssistantsAsync();
        if (side==Studio.Captions) { _titleIndex=-1; SwitchInspector("字幕"); }
        else if (_inspectorName=="字幕") SwitchInspector("画布");
        if (side != Studio.None) _showOnNarrow = false;
        UpdateLayoutWidths();
        RefreshStudio();
    }

    private void RefreshStudio()
    {
        if (_studio == Studio.Assistant) UpdateAssistantContext();
        if (_proposal != null && !_proposal.Snapshot.Matches(_project)) ClearProposal("工程已变化，请重新生成建议。");
        RefreshTitles();
        if (_studio==Studio.Media) RefreshMedia();
        RefreshCaptionDetail();
        if (_studio != Studio.Captions) return;
        var total = _project.Captions.Count;
        _cueTitle.Text = _project.CaptionStyle.Visible ? "字幕" : "字幕 · 已隐藏";
        _recognize.IsEnabled = _project.HasAudio;
        ((TextBlock)((StackPanel)_recognize.Content).Children[1]).Foreground = Brush(_project.HasAudio ? Contrast : Muted);
        ToolTipService.SetToolTip(_recognize, _project.HasAudio ? "在本机识别剪辑后的声音" : "当前工程没有可识别的音频");
        _writeSrt.IsEnabled = total > 0;
        var cue = _project.CaptionAt(_time);
        FillCuePage(cue == null ? _cuePage : CaptionIndex(cue) / PageLength);
        HighlightCaption();
    }

    private int CaptionIndex(Caption cue)
    {
        var list = _project.Captions;
        int lo = 0, hi = list.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (list[mid].Start < cue.Start) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private void FillCuePage(int page)
    {
        _highlight = null;
        _highlightRow = null;
        _cueRows.Children.Clear();
        var cues = _project.Captions;
        int last = Math.Max(0, cues.Count - 1) / PageLength;
        _cuePage = Math.Clamp(page, 0, last);
        _previousCues.Visibility = _nextCues.Visibility = last > 0 ? Visibility.Visible : Visibility.Collapsed;
        _previousCues.IsEnabled = _cuePage > 0;
        _nextCues.IsEnabled = _cuePage < last;
        _pageNumber.Text = last > 0 ? $"{_cuePage+1} / {last+1}" : "";
        _cueScroll.ChangeView(null, 0, null, true);
        if (cues.Count == 0)
        {
            _cueRows.Margin = new Thickness(7, 14, 7, 0);
            _cueRows.Children.Add(Label("给视频加上字幕", 14, Ink, true));
            _cueRows.Children.Add(Hint(_project.HasAudio ? "识别语音，或导入已有的 SRT 文件。" : "工程没有音频，可导入 SRT 文件。"));
            _cueRows.Children.Add(Hint("也可以点 + 在当前画面写一句字幕。\n拖动时间线上字幕条的两端可以调整时间。"));
            return;
        }
        _cueRows.Margin = new Thickness(0, 0, 5, 0);
        for (int i = _cuePage * PageLength; i < Math.Min(cues.Count, (_cuePage + 1) * PageLength); i++)
        {
            var cue = cues[i];
            var body=Columns(76,-1);
            var clock=Label(Clock(cue.Start),12,Muted);
            clock.FontFamily=UiFont;
            Place(body,clock);
            var line=Label(cue.Text.Replace('\n',' '),12,Ink,true);
            line.TextTrimming=TextTrimming.CharacterEllipsis;
            Place(body,line,column:1);
            var jump=new Button { Content=body,Background=Brush(0,0),BorderThickness=new Thickness(0),Padding=new Thickness(9,4,6,4),
                Height=35, HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch };
            AutomationProperties.SetName(jump,$"定位字幕 {i+1}");
            ToolTipService.SetToolTip(jump,cue.Text+"\n"+cue.Translation);
            jump.Click+=(_,_)=>{JumpToCaption(cue);ShowInspector("字幕");RefreshCaptionDetail();};
            jump.DoubleTapped+=(_,_)=>EditCaption(cue);
            Feedback(jump);
            _cueRows.Children.Add(new Border{Child=jump,CornerRadius=new CornerRadius(6),Background=Brush(0,0)});
        }
    }

    private void HighlightCaption()
    {
        if (_studio != Studio.Captions) return;
        var cue = _project.CaptionAt(_time);
        if (_highlight == cue) return;
        if (_highlightRow != null)
        {
            _highlightRow.Background = Brush(0,0);
            _highlightRow.BorderBrush = Brush(0,0);
            _highlightRow = null;
        }
        _highlight = cue;
        if (cue == null) return;
        var index = CaptionIndex(cue);
        if (index / PageLength != _cuePage) FillCuePage(index / PageLength);
        _highlight = cue;
        if (index % PageLength >= _cueRows.Children.Count) return;
        _highlightRow = (Border)_cueRows.Children[index % PageLength];
        _highlightRow.Background = Brush(Raised);
        _highlightRow.BorderBrush = Brush(0,0);
        if (IsLoaded) _highlightRow.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private void JumpToCaption(Caption cue)
    {
        StopPlayback();
        CancelTarget();
        _titleIndex = -1;
        Seek(cue.Start);
        _selection = _runningClip;
        _focusIndex = -1;
        UpdateSelection();
        // Keep the captured pointer in the same track coordinates until the drag ends.
        if (!_scrubbing) RevealNeedle();
    }

    private ContentDialog Modal(string title, UIElement child, string accept) => new()
    {
        Title = title, Content = child, XamlRoot = XamlRoot, RequestedTheme = RequestedTheme,
        PrimaryButtonText = accept, CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary
    };

    private async Task<ContentDialogResult> AskAsync(ContentDialog dialog)
    {
        if (_disposed || _dialogOpen || IsBusy) return ContentDialogResult.None;
        StopPlayback();
        CancelTarget();
        _dialogOpen = true;
        try
        {
            var result = await dialog.ShowAsync();
            return _disposed ? ContentDialogResult.None : result;
        }
        catch (Exception ex) { if (!_disposed) Status(ex.Message, true); return ContentDialogResult.None; }
        finally { _dialogOpen = false; }
    }

    private async void EditCaption(Caption? old)
    {
        var cues = _project.Captions.Where(c => c != old).ToList();
        var from = old?.Start ?? _time;
        var to = old?.End ?? Math.Min(from + 2, cues.FirstOrDefault(c => c.Start > from)?.Start ?? _project.TimelineDuration);
        if (old == null && _project.CaptionAt(from) is { } occupied)
        {
            from = occupied.End;
            to = Math.Min(from + 2, cues.FirstOrDefault(c => c.Start >= from)?.Start ?? _project.TimelineDuration);
        }
        if (old == null && to - from < .001)
        {
            Status("这里没有空位，请先缩短已有字幕或移到空白处。", true);
            return;
        }
        var body = new StackPanel { Spacing = 9, MinWidth = 325 };
        var times = Columns(-1,-1);
        times.ColumnSpacing = 10;
        var start = new NumberBox { Header = "开始（秒）", Value = from, SmallChange = .1 };
        var end = new NumberBox { Header = "结束（秒）", Value = to, SmallChange = .1 };
        Place(times, start);
        Place(times, end, column: 1);
        body.Children.Add(times);
        var original = new TextBox { Header = "原文", Text = old?.Text ?? "", AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MaxLength = 4096, MinHeight = 70, MaxHeight = 135 };
        var translation = new TextBox { Header = "译文（选填）", Text = old?.Translation ?? "", AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MaxLength = 4096, MinHeight = 66, MaxHeight = 135 };
        var error = Hint("", 0xffa199);
        body.Children.Add(original);
        body.Children.Add(translation);
        body.Children.Add(error);
        var dialog = Modal(old == null ? "添加字幕" : "校对字幕", body, "保存字幕");
        if (old != null) dialog.SecondaryButtonText = "删除本条";
        Caption? replacement = null;
        dialog.PrimaryButtonClick += (_, e) =>
        {
            double a = start.Value, b = end.Value;
            if (string.IsNullOrWhiteSpace(original.Text)) error.Text = "请填写原文。";
            else if (!(a >= 0 && b > a && b <= _project.TimelineDuration + 1e-8)) error.Text = "时间需在视频范围内，结束时间要晚于开始时间。";
            else if (cues.Any(c => a < c.End - 1e-8 && b > c.Start + 1e-8)) error.Text = "这段时间和其他字幕重叠了。";
            else { replacement = new(a, b, original.Text.Trim(), translation.Text.Trim()); return; }
            e.Cancel = true;
        };
        var result = await AskAsync(dialog);
        if (result == ContentDialogResult.None) return;
        if (result == ContentDialogResult.Primary && replacement != null) cues.Add(replacement);
        if (_project.SetCaptions(cues))
        {
            _time = replacement?.Start ?? from;
            _selection = _project.ClipIndexAt(_time);
            _focusIndex = -1;
            EditApplied();
            RevealNeedle();
        }
    }

    private async void CaptionOptions()
    {
        var style = _project.CaptionStyle;
        var body = new StackPanel { Spacing = 6, MinWidth = 312 };
        var visible = new CheckBox { Content = "预览和成片显示字幕", IsChecked = style.Visible };
        var bilingual = new CheckBox { Content = "双语显示和导出 SRT", IsChecked = style.Bilingual };
        var box = new CheckBox { Content = "半透明底色，关闭后使用描边", IsChecked = style.Box };
        body.Children.Add(visible);
        body.Children.Add(bilingual);
        body.Children.Add(box);
        Slider Scale(string label, int min, int max, int value)
        {
            var slider = new Slider { Minimum = min, Maximum = max, Value = value, StepFrequency = 1 };
            var amount = Label($"{value}%", 13, Blue);
            AutomationProperties.SetName(slider, label);
            slider.ValueChanged += (_, e) => amount.Text = $"{e.NewValue:0}%";
            body.Children.Add(Pair(Label(label), amount));
            body.Children.Add(slider);
            return slider;
        }
        var size = Scale("字号占画面高度", 2, 9, style.Size);
        var bottom = Scale("距离画面底部", 0, 80, style.Bottom);
        if (await AskAsync(Modal("字幕样式", body, "应用样式")) != ContentDialogResult.Primary) return;
        _project.CaptionStyle = new(visible.IsChecked == true, bilingual.IsChecked == true,
            (int)size.Value, (int)bottom.Value, box.IsChecked == true, style.BoxOpacity,style.Motion,style.SoftPanel,style.TextColor,style.Bold);
        if (_project.CaptionStyle != style) EditApplied();
    }
}
