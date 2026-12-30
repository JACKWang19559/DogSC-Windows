using System.Globalization;
using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace DogSC;

public sealed partial class EditorView
{
    private int _titleIndex = -1;
    private readonly StackPanel _titleRows = new() { Spacing = 5 };
    private readonly TextBlock _titleCount = Label("0", 12, Muted);
    private readonly List<Action<TitleCue>> _titleFields = [];
    private bool _readingTitle;
    private int _shownTitleIndex = -2;
    private IReadOnlyList<TitleCue> _shownTitles = [];
    private TitleCue[]? _titleDraft;
    private TitleCue? _draftOriginal;
    private TitleCue? SelectedTitle => _titleIndex >= 0 && _titleIndex < _project.Titles.Count
        ? _project.Titles[_titleIndex] : null;
    private IReadOnlyList<TitleCue> PreviewTitles() =>
        _titleDraft != null && ReferenceEquals(_draftOriginal, SelectedTitle) ? _titleDraft : _project.Titles;

    private FrameworkElement TitleShelf()
    {
        var grid = new Grid { Background = Brush(Surface) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var header = Pair(Label("标题", 16, Ink, true), Tool(Symbol.Cancel, "收起标题面板", () => ShowSide(Studio.None)));
        header.Margin = new Thickness(15, 10, 10, 10);
        Place(grid, header);
        var body = new StackPanel { Spacing = 9, Margin = new Thickness(13, 1, 13, 16) };
        body.Children.Add(Line());
        void Full(Button button)
        {
            button.Height = 34;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            body.Children.Add(button);
        }
        Full(Tool(Symbol.Font, "添加标题", () => AddTitle(TitleKind.Heading), "添加标题"));
        var presets = Columns(-1, -1);
        presets.ColumnSpacing = presets.RowSpacing = 6;
        presets.RowDefinitions.Add(new RowDefinition());
        presets.RowDefinitions.Add(new RowDefinition());
        void Tile(int index, string name, TitleFont face, TitleMotion motion, bool bold)
        {
            var button = Tool(Symbol.Font, "添加标题 " + name,
                () => AddTitle(TitleKind.Heading, name, face, motion, bold));
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Height = 50;
            button.Background = Brush(Ink);
            button.Resources["ButtonBackgroundPointerOver"] = Brush(Blue);
            button.Resources["ButtonBackgroundPressed"] = Brush(Blue);
            button.Padding = new Thickness(1);
            var title = Label(name, index == 2 ? 15 : 17, Surface, bold);
            title.FontFamily = new FontFamily(face switch
            {
                TitleFont.Black => "SimHei", TitleFont.Serif => "SimSun", _ => bold ? AppFonts.Strong : AppFonts.Regular
            });
            button.Content = title;
            Place(presets, button, index / 2, index % 2);
        }
        Tile(0, "STUDIO", TitleFont.System, TitleMotion.Pop, true);
        Tile(1, "片 名", TitleFont.Black, TitleMotion.Fade, true);
        Tile(2, "01  /  开场", TitleFont.System, TitleMotion.Rise, true);
        Tile(3, "尾声", TitleFont.Serif, TitleMotion.Fade, false);
        body.Children.Add(presets);
        var step = Tool(Symbol.Add, "添加步骤卡片", () => AddTitle(TitleKind.Step));
        Full(step);
        step.Height = 55;
        var tile = Row(9);
        tile.Children.Add(new Border
        {
            Background = Brush(Blue), Width = 31, Height = 31, CornerRadius = new CornerRadius(7),
            Child = new TextBlock
            {
                Text = "01", Foreground = Brush(Surface), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.Bold
            }
        });
        var labels = new StackPanel();
        labels.Children.Add(Label("添加步骤卡片", 13, Ink, true));
        labels.Children.Add(Label("编号、标题与操作说明", 11, Muted));
        tile.Children.Add(labels);
        step.Content = tile;
        Full(Tool(Symbol.Add, "添加文字标签", () => AddTitle(TitleKind.Label), "添加文字标签"));
        Full(Tool(Symbol.Add, "手动添加按键提示", () => AddTitle(TitleKind.Keys), "添加按键提示"));
        body.Children.Add(Line());
        body.Children.Add(Pair(Label("时间线", 12, Muted, true), _titleCount));
        body.Children.Add(_titleRows);
        Place(grid, new ScrollViewer
        {
            Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false
        }, row: 1);
        return grid;
    }

    private void AddTitle(TitleKind kind, string? text = null, TitleFont face = TitleFont.System,
        TitleMotion motion = TitleMotion.Rise, bool bold = true)
    {
        StopPlayback();
        CancelTarget();
        var duration = _project.TimelineDuration;
        var start = Math.Max(0, Math.Min(_time, duration - .5));
        var end = Math.Min(duration, start + (kind == TitleKind.Keys ? 2 : 3));
        var cue = kind switch
        {
            TitleKind.Step => new TitleCue(start, end, "收藏到相册", kind, "把喜欢的风景留在一起",
                Math.Min(999, 1 + _project.Titles.Count(t => t.Kind == kind)), .251, .412),
            TitleKind.Heading => new TitleCue(start, end, text ?? "输入标题", kind, Color: 0xffffff,
                Motion: motion, Typeface: face, Bold: bold),
            TitleKind.Keys => new TitleCue(start, end, "Ctrl + S", kind, Y: .77),
            _ => new TitleCue(start, end, "操作说明", kind, Motion: TitleMotion.Fade)
        };
        InsertTitle(cue);
    }

    private void InsertTitle(TitleCue cue)
    {
        if (!_project.SetTitles(_project.Titles.Append(cue))) return;
        _titleIndex = _project.Titles.Count - 1;
        EditApplied();
        ShowSide(Studio.Titles);
        SelectTitle(_titleIndex);
    }

    private void SelectTitle(int index)
    {
        if (index < 0 || index >= _project.Titles.Count) return;
        StopPlayback();
        CancelTarget();
        _focusIndex = -1;
        _titleIndex = index;
        var cue = _project.Titles[index];
        Seek(cue.Start + Math.Min(.35, (cue.End - cue.Start) / 2));
        _selection = _runningClip;
        UpdateSelection();
        RefreshTitles();
        ShowInspector(cue.Kind == TitleKind.Keys ? "按键" : "动效");
    }

    private void DeleteTitle()
    {
        if (SelectedTitle == null) return;
        StopPlayback();
        CancelTarget();
        if (!_project.SetTitles(_project.Titles.Where((_, i) => i != _titleIndex))) return;
        _titleIndex = -1;
        EditApplied();
        RefreshTitles();
    }

    private void RefreshTitles()
    {
        if (_titleIndex >= _project.Titles.Count) _titleIndex = -1;
        var titles = _project.Titles;
        if (_shownTitleIndex != _titleIndex || !_shownTitles.SequenceEqual(titles))
        {
            _titleRows.Children.Clear();
            _titleCount.Text = titles.Count.ToString();
            if (titles.Count == 0) _titleRows.Children.Add(Hint("选一个模板，添加到当前播放位置。"));
            foreach (int index in Enumerable.Range(0, titles.Count).OrderBy(i => titles[i].Start))
            {
                var cue = titles[index];
                var selected = _titleIndex == index;
                var row = Tool(Symbol.Edit, "编辑 " + cue.Text, () => SelectTitle(index));
                row.HorizontalAlignment = row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                row.Height = 49;
                row.Padding = new Thickness(8, 3, 8, 3);
                row.Background = selected ? Brush(Blue, 29) : Brush(Raised);
                var content = Columns(36, -1);
                var badge = Label(cue.Kind switch
                {
                    TitleKind.Keys => "K", TitleKind.Step => $"{cue.Number:00}", _ => "T"
                }, 14, Blue, true);
                badge.HorizontalAlignment = HorizontalAlignment.Center;
                Place(content, new Border
                {
                    Child = badge, Background = Brush(Surface), CornerRadius = new CornerRadius(7),
                    Width = 31, Height = 31, HorizontalAlignment = HorizontalAlignment.Left
                });
                var details = new StackPanel { Margin = new Thickness(4, 0, 0, 0) };
                var name = Label((cue.Hidden ? "已隐藏 · " : "") + cue.Text, 13, selected ? Blue : Ink, true);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                details.Children.Add(name);
                details.Children.Add(Label($"{Clock(cue.Start)}     {cue.End - cue.Start:0.##} 秒", 11, Muted));
                Place(content, details, column: 1);
                row.Content = content;
                _titleRows.Children.Add(row);
            }
            _shownTitleIndex = _titleIndex;
            _shownTitles = titles;
        }
        if (!ReferenceEquals(SelectedTitle, _draftOriginal)) _titleDraft = null;
        ReadTitleFields();
        UpdateTitleSelection();
    }

    private void ReadTitleFields()
    {
        _readingTitle = true;
        try
        {
            _titleEmpty.Visibility = SelectedTitle == null ? Visibility.Visible : Visibility.Collapsed;
            _titleControls.Visibility = SelectedTitle != null ? Visibility.Visible : Visibility.Collapsed;
            if (SelectedTitle is { } cue)
                foreach (var read in _titleFields) read(cue);
        }
        finally { _readingTitle = false; }
    }

    private void ChangeTitle(Func<TitleCue, TitleCue> update, bool preview = false)
    {
        if (_readingTitle || _disposed || IsBusy || SelectedTitle is not { } original) return;
        StopPlayback();
        CancelTarget();
        var cue = update(original);
        var items = _project.Titles.ToArray();
        items[_titleIndex] = cue;
        _draftOriginal = original;
        _titleDraft = preview ? items : null;
        if (!preview && _project.SetTitles(items))
        {
            if (!cue.IsActive(_time))
            {
                _time = cue.Start + Math.Min(.35, (cue.End - cue.Start) / 2);
                _selection = _project.ClipIndexAt(_time);
            }
            EditApplied();
            RefreshTitles();
            if (_studio == Studio.Media) RefreshMedia();
        }
        else
        {
            if (!preview) ReadTitleFields();
            RenderViewport();
        }
    }

    private readonly StackPanel _titleControls = new() { Spacing = 9 };
    private readonly TextBlock _titleEmpty = Hint("先在时间线上选一个标题或按键提示。");
    private TextBox? _titleText;
    private ComboBox? _titleTypeface;

    private FrameworkElement TitleInspector()
    {
        var wrap = new StackPanel { Margin = new Thickness(15, 10, 15, 20) };
        wrap.Children.Add(_titleEmpty);
        wrap.Children.Add(_titleControls);
        var children = _titleControls.Children;
        void Only(FrameworkElement field, Func<TitleCue, bool> show) =>
            _titleFields.Add(c => field.Visibility = show(c) ? Visibility.Visible : Visibility.Collapsed);
        void Section(string label)
        {
            children.Add(Line());
            children.Add(Label(label, 13, Ink, true));
        }
        var actions = Row(3);
        var eye = Tool(Symbol.View, "切换标题显示", () => ChangeTitle(c => c with { Hidden = !c.Hidden }));
        _titleFields.Add(c => eye.Background = c.Hidden ? Brush(Blue, 55) : Brush(0, 0));
        actions.Children.Add(eye);
        actions.Children.Add(Tool(Symbol.Copy, "复制当前标题", () =>
        {
            if (SelectedTitle is { } cue)
                InsertTitle(cue with { X = Math.Min(.9, cue.X + .05), Y = Math.Min(.9, cue.Y + .08) });
        }));
        actions.Children.Add(Tool(Symbol.Delete, "删除当前标题或按键提示", DeleteTitle));
        var title = Label("", 14, Ink, true);
        _titleFields.Add(c => title.Text = c.Kind switch
        {
            TitleKind.Keys => "按键提示", TitleKind.Step => "步骤卡片",
            TitleKind.Label => "文字标签", _ => "标题"
        });
        children.Add(Pair(title, actions));
        var keysHint = Hint("手动输入组合键，用 + 分隔。示例为 Ctrl + S。");
        Only(keysHint, c => c.Kind == TitleKind.Keys);
        children.Add(keysHint);
        _titleText = TitleInput("标题或按键", 160, c => c.Text, (c, value) => c with { Text = value });
        children.Add(_titleText);
        var subtitle = TitleInput("可选说明", 240, c => c.Subtitle, (c, value) => c with { Subtitle = value });
        Only(subtitle, c => c.Kind != TitleKind.Keys);
        children.Add(subtitle);
        var ordinal = TitleNumber("步骤编号", 1, 999, c => c.Number, (c, value) => c with { Number = (int)Math.Round(value) });
        Only(ordinal, c => c.Kind == TitleKind.Step);
        children.Add(ordinal);
        var motion = MenuFor("入场动效", "无", "淡入淡出", "向上浮入", "弹出");
        _titleFields.Add(c => motion.SelectedIndex = (int)c.Motion);
        motion.SelectionChanged += (_, _) =>
        {
            if (motion.SelectedIndex >= 0) ChangeTitle(c => c with { Motion = (TitleMotion)motion.SelectedIndex });
        };
        children.Add(Pair(Label("动效"), motion));

        Section("布局");
        var anchor = Columns(22, 22, 22);
        for (int i = 0; i < 3; i++) anchor.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
        for (var i = 0; i < 9; i++)
        {
            double x = .16 + .34 * (i % 3), y = .16 + .34 * (i / 3);
            var button = Tool(Symbol.Add, $"定位到 {x:P0}，{y:P0}", () => ChangeTitle(c => c with { X = x, Y = y }));
            button.Width = button.Height = 21;
            button.MinWidth = button.MinHeight = 0;
            button.Padding = new Thickness(0);
            var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3) };
            button.Content = dot;
            _titleFields.Add(c => dot.Background = Brush(Math.Abs(x - c.X) + Math.Abs(y - c.Y) < .01 ? Blue : Muted));
            Place(anchor, button, i / 3, i % 3);
        }
        var layout = Columns(74, -1, -1);
        layout.ColumnSpacing = 5;
        Place(layout, anchor);
        Place(layout, TitleNumber("X %", 0, 100, c => c.X * 100, (c,v) => c with { X = v / 100 }), column: 1);
        Place(layout, TitleNumber("Y %", 0, 100, c => c.Y * 100, (c,v) => c with { Y = v / 100 }), column: 2);
        children.Add(layout);
        children.Add(TitleSlider("大小", 25, 300, c => c.Scale, (c,v) => c with { Scale = v }));
        children.Add(TitleSlider("不透明度", 0, 100, c => c.Opacity, (c,v) => c with { Opacity = v }));

        Section("文字与外观");
        var typeface = _titleTypeface = MenuFor("标题字体", "系统字体", "黑体", "宋体", "等宽");
        _titleFields.Add(c => typeface.SelectedIndex = (int)c.Typeface);
        typeface.SelectionChanged += (_, _) =>
        {
            if (typeface.SelectedIndex >= 0) ChangeTitle(c => c with { Typeface = (TitleFont)typeface.SelectedIndex });
        };
        var bold = Tool(Symbol.Bold, "切换粗体", () => ChangeTitle(c => c with { Bold = !c.Bold }));
        _titleFields.Add(c => bold.Background = c.Bold ? Brush(Blue, 48) : Brush(Raised));
        var fonts = Row(4); fonts.Children.Add(bold); fonts.Children.Add(typeface);
        children.Add(Pair(Label("字体"), fonts));
        children.Add(TitleColor("文字颜色", c => c.Color, (c,v) => c with { Color = v }));
        var fill = TitleColor("背景颜色", c => c.Fill, (c,v) => c with { Fill = v });
        var alpha = TitleSlider("背景透明度", 0, 100, c => 1 - c.BackgroundOpacity, (c,v) => c with { BackgroundOpacity = 1 - v });
        Only(fill, c => c.Kind != TitleKind.Heading);
        Only(alpha, c => c.Kind != TitleKind.Heading);
        children.Add(fill);
        children.Add(alpha);
        Section("显示时间");
        var times = Columns(-1, -1);
        times.ColumnSpacing = 8;
        Place(times, TitleNumber("开始秒数", 0, 8640000, c => c.Start, (c,v) =>
        {
            var start = Math.Min(v, Math.Max(0, _project.TimelineDuration - 1d / 30));
            return c with { Start = start, End = Math.Min(_project.TimelineDuration, start + c.End - c.Start) };
        }));
        Place(times, TitleNumber("持续秒数", 1d / 30, 8640000, c => c.End - c.Start,
            (c,v) => c with { End = Math.Min(_project.TimelineDuration, c.Start + v) }), column: 1);
        children.Add(times);
        children.Add(Hint("拖动画面中的选框调整位置。按回车或离开输入框保存文字。"));
        ReadTitleFields();
        return wrap;
    }

    private TextBox TitleInput(string label, int max, Func<TitleCue, string> read, Func<TitleCue, string, TitleCue> write)
    {
        var box = new TextBox { PlaceholderText = label, MaxLength = max, MinWidth = 0 };
        AutomationProperties.SetName(box, label);
        _titleFields.Add(c => { if (box.Text != read(c)) box.Text = read(c); });
        TitleCue? editing = null;
        void Apply()
        {
            if (editing == null || !ReferenceEquals(editing, SelectedTitle)) return;
            editing = null;
            var text = box.Text.Trim();
            var candidate = write(SelectedTitle!, text);
            if (!string.IsNullOrWhiteSpace(candidate.Text)) ChangeTitle(_ => candidate);
            else { Status("标题文字不能为空"); Reset(); }
        }
        void Reset()
        {
            editing = null;
            _titleDraft = null;
            ReadTitleFields();
            RenderViewport();
        }
        box.TextChanging += (_, _) =>
        {
            if (_readingTitle || SelectedTitle is not { } current) return;
            editing = current;
            var next = write(current, box.Text.Trim());
            if (!string.IsNullOrWhiteSpace(next.Text)) ChangeTitle(_ => next, true);
        };
        box.LostFocus += (_, _) => Apply();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { Apply(); e.Handled = true; }
            if (e.Key == VirtualKey.Escape) { Reset(); e.Handled = true; }
        };
        return box;
    }

    private FrameworkElement TitleNumber(string label, double min, double max, Func<TitleCue, double> read,
        Func<TitleCue, double, TitleCue> write)
    {
        var panel = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(Label(label, 12, Muted));
        var field = new NumberBox
        {
            Minimum = min, Maximum = max, MinWidth = 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            HorizontalAlignment = HorizontalAlignment.Stretch, SmallChange = 1
        };
        AutomationProperties.SetName(field, label);
        _titleFields.Add(c => field.Value = Math.Clamp(Math.Round(read(c), 3), min, max));
        field.ValueChanged += (_, e) =>
        {
            if (_readingTitle) return;
            if (double.IsFinite(e.NewValue)) ChangeTitle(c => write(c, e.NewValue));
            else ReadTitleFields();
        };
        panel.Children.Add(field);
        return panel;
    }

    private Grid TitleSlider(string label, int min, int max, Func<TitleCue, double> get,
        Func<TitleCue, double, TitleCue> set)
    {
        var grid = Columns(71, -1, 44);
        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = 1, IsThumbToolTipEnabled = false, MinWidth = 0 };
        var value = Label("", 12, Ink, true);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        Place(grid, Label(label, 12));
        Place(grid, slider, column: 1);
        Place(grid, value, column: 2);
        AutomationProperties.SetName(slider, label);
        _titleFields.Add(c =>
        {
            slider.Value = Math.Round(get(c) * 100);
            value.Text = $"{slider.Value:0}%";
        });
        var dragging = false;
        void Apply() => ChangeTitle(c => set(c, slider.Value / 100), dragging);
        void Finish(object sender, PointerRoutedEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            Apply();
        }
        slider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => dragging = true), true);
        slider.AddHandler(PointerReleasedEvent, new PointerEventHandler(Finish), true);
        slider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Finish), true);
        slider.ValueChanged += (_, _) =>
        {
            value.Text = $"{slider.Value:0}%";
            if (!_readingTitle) Apply();
        };
        return grid;
    }

    private Grid TitleColor(string name, Func<TitleCue, uint> read, Func<TitleCue, uint, TitleCue> write)
    {
        var sample = new Border { Width = 17, Height = 17, CornerRadius = new CornerRadius(5),
            BorderBrush = Brush(Divider), BorderThickness = new Thickness(1) };
        var code = new TextBox { Width = 104, MaxLength = 7, FontSize = 13 };
        AutomationProperties.SetName(code, name);
        _titleFields.Add(c =>
        {
            sample.Background = Brush(read(c));
            code.Text = $"#{read(c):X6}";
        });
        void Apply()
        {
            if (_readingTitle || SelectedTitle == null) return;
            var text = code.Text.Trim().TrimStart('#');
            if (text.Length == 6 && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var color))
                ChangeTitle(c => write(c, color));
            else { Status("请输入 6 位十六进制颜色"); ReadTitleFields(); }
        }
        code.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { Apply(); e.Handled = true; } };
        code.LostFocus += (_, _) => Apply();
        var entry = Row(8); entry.Children.Add(sample); entry.Children.Add(code);
        return Pair(Label(name), entry);
    }

    private readonly Canvas _titleChrome = new() { Visibility = Visibility.Collapsed };
    private readonly Border _titleToolbar = new()
    {
        Background = Brush(Surface), BorderBrush = Brush(Divider), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8), Padding = new Thickness(2), Height = 35, Width = 160
    };
    private readonly Border _titleOutline = new()
    {
        Background = Brush(0, 0), BorderBrush = Brush(Blue), BorderThickness = new Thickness(1.5),
        CornerRadius = new CornerRadius(5)
    };

    private void InitializeTitleDrag()
    {
        var handles = new Grid { IsHitTestVisible = false };
        foreach (var left in new[] { true, false })
        foreach (var top in new[] { true, false })
            handles.Children.Add(new Border
            {
                Width = 8, Height = 8, Background = Brush(Surface), BorderBrush = Brush(Blue),
                BorderThickness = new Thickness(1), Margin = new Thickness(-5), CornerRadius = new CornerRadius(2),
                HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom
            });
        _titleOutline.Child = handles;
        _titleChrome.Children.Add(_titleOutline);
        var actions = Row(1);
        void Edit(bool chooseFont)
        {
            ShowInspector(SelectedTitle?.Kind == TitleKind.Keys ? "按键" : "动效");
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_disposed || SelectedTitle == null) return;
                if (chooseFont && _titleTypeface != null)
                {
                    _titleTypeface.Focus(FocusState.Programmatic);
                    _titleTypeface.StartBringIntoView();
                    _titleTypeface.IsDropDownOpen = true;
                }
                else if (_titleText != null)
                {
                    _titleText.Focus(FocusState.Programmatic);
                    _titleText.SelectAll();
                }
            });
        }
        actions.Children.Add(Tool(Symbol.Edit, "编辑标题文字", () => Edit(false)));
        var weight = Tool(Symbol.Bold, "标题加粗", () => ChangeTitle(c => c with { Bold = !c.Bold }));
        actions.Children.Add(weight);
        var font = Tool(Symbol.Font, "选择标题字体", () => Edit(true));
        font.Content = Label("字体", 12, Ink, true);
        actions.Children.Add(font);
        var color = new Border { Width = 13, Height = 13, BorderThickness = new Thickness(1),
            BorderBrush = Brush(Divider), CornerRadius = new CornerRadius(4) };
        var swatch = Tool(Symbol.Edit, "切换深浅文字", () => ChangeTitle(
            c => c with { Color = c.Color == 0xffffff ? 0x10203Cu : 0xffffffu }));
        swatch.Content = color;
        actions.Children.Add(swatch);
        var view = Tool(Symbol.View, "显示或隐藏标题", () => ChangeTitle(c => c with { Hidden = !c.Hidden }));
        actions.Children.Add(view);
        _titleFields.Add(c =>
        {
            weight.Background = c.Bold ? Brush(Raised) : Brush(0, 0);
            color.Background = Brush(c.Color);
            view.Background = c.Hidden ? Brush(Blue, 50) : Brush(0, 0);
        });
        _titleToolbar.Child = actions;
        _titleToolbar.PointerPressed += (_, e) => e.Handled = true;
        _titleChrome.Children.Add(_titleToolbar);
        _outputFrame.Children.Add(_titleChrome);
        _outputFrame.SizeChanged += (_, _) => UpdateTitleSelection();

        // The outline is the only hit target. Its routed pointer events are handled
        // before the output frame's PiP drag handler can claim an overlapping hit.
        TitleCue? dragging = null;
        Point origin = default;
        double cx = 0, cy = 0;
        _titleOutline.PointerPressed += (_, e) =>
        {
            if (_placingMask || _settingFocus || IsBusy || _disposed || dragging != null ||
                SelectedTitle is not { } cue || !cue.IsActive(_time)) return;
            var p = e.GetCurrentPoint(_outputFrame);
            if (!p.Properties.IsLeftButtonPressed || !_titleOutline.CapturePointer(e.Pointer)) return;
            StopPlayback();
            dragging = cue;
            origin = p.Position;
            cx = Canvas.GetLeft(_titleOutline) + _titleOutline.Width * .5;
            cy = Canvas.GetTop(_titleOutline) + _titleOutline.Height * .5;
            e.Handled = true;
        };
        void Move(PointerRoutedEventArgs e, bool preview)
        {
            if (dragging == null || !ReferenceEquals(dragging, SelectedTitle)) return;
            var pt = e.GetCurrentPoint(_outputFrame).Position;
            var dx = pt.X - origin.X;
            var dy = pt.Y - origin.Y;
            if (Math.Abs(dx) + Math.Abs(dy) < 1 && _titleDraft == null) return;
            var x = Math.Clamp((cx + dx) / Math.Max(1, _outputFrame.ActualWidth), 0, 1);
            var y = Math.Clamp((cy + dy) / Math.Max(1, _outputFrame.ActualHeight), 0, 1);
            ChangeTitle(c => c with { X = x, Y = y }, preview);
            e.Handled = true;
        }
        _titleOutline.PointerMoved += (_, e) => Move(e, true);
        _titleOutline.PointerReleased += (_, e) =>
        {
            Move(e, false);
            dragging = null;
            _titleOutline.ReleasePointerCapture(e.Pointer);
        };
        _titleOutline.PointerCaptureLost += (_, _) =>
        {
            if (dragging == null) return;
            dragging = null;
            _titleDraft = null;
            RenderViewport();
        };
    }

    private void UpdateTitleSelection()
    {
        var w = (int)Math.Round(_outputFrame.ActualWidth);
        var h = (int)Math.Round(_outputFrame.ActualHeight);
        if (_disposed || _settingFocus || _placingMask || _playing || IsBusy || w < 4 || h < 4 ||
            SelectedTitle == null || !PreviewTitles()[_titleIndex].IsActive(_time))
        {
            _titleChrome.Visibility = Visibility.Collapsed;
            return;
        }
        var bounds = TitlePainter.Bounds(PreviewTitles()[_titleIndex], w, h, _time);
        _titleOutline.Width = bounds.Width + 6;
        _titleOutline.Height = bounds.Height + 6;
        Canvas.SetLeft(_titleOutline, bounds.Left - 3);
        Canvas.SetTop(_titleOutline, bounds.Top - 3);
        var top = bounds.Top >= 48 ? bounds.Top - 45 : bounds.Bottom + 9;
        _titleToolbar.Visibility = w >= 166 && top + 36 <= h ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetTop(_titleToolbar, top);
        Canvas.SetLeft(_titleToolbar, Math.Clamp(bounds.MidX - 80, 2, Math.Max(2, w - 162)));
        _titleChrome.Visibility = Visibility.Visible;
    }
}
