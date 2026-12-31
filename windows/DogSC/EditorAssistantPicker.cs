using System.Text.RegularExpressions;
using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;

namespace DogSC;

public sealed partial class EditorView
{
    private void OpenAssistantPicker(FrameworkElement anchor)
    {
        if (_disposed || anchor.XamlRoot is not { } root) return;
        // Keep the provider tabs stationary when switching tools, even if the next
        // tool returns no models. Only the list below the tabs needs to scroll.
        var above = anchor.TransformToVisual(null).TransformPoint(default).Y;
        var height = Math.Min(Math.Clamp(above - 14, 285, 466), root.Size.Height - 20);
        var panel = new Grid
        {
            Width = Math.Min(330, root.Size.Width - 20), Height = height,
            Padding = new Thickness(10, 8, 10, 5), RequestedTheme = RequestedTheme
        };
        AutomationProperties.SetName(panel, "选择助手、模型和思考强度");
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brush(Surface)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brush(Divider)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(12)));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 340d));
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.Top, Content = panel,
            FlyoutPresenterStyle = style
        };
        var closed = false;
        var expanded = false;
        var refreshing = false;
        flyout.Closed += (_, _) => closed = true;

        void Render()
        {
            if (closed || _disposed) return;
            panel.Children.Clear();
            var tool = ActiveAssistant;
            var detecting = refreshing || _detectingAssistants;
            var installed = _assistants.Count(t => t.Login != AssistantLogin.Missing);
            var top = new StackPanel { Spacing = 6 };
            var count = detecting ? "正在检测…" : _assistants.Count == 0 ? "尚未检测" : $"已安装 {installed} 个";
            var details = Row(5);
            details.Children.Add(PickerStatus(count, detecting ? Blue : installed > 0 ? Mint : Muted));
            details.Children.Add(Tool(Symbol.Setting, "AI 设置", () =>
            {
                flyout.Hide();
                _ui.TryEnqueue(OpenAssistantSettings);
            }));
            top.Children.Add(Pair(Label("AI", 11, Muted, true), details));

            var tabs = Columns(1, 1, 1, 1);
            var providers = new[]
            {
                (AssistantProvider.Codex, "Codex", 1d), (AssistantProvider.Claude, "Claude", 1d),
                (AssistantProvider.Antigravity, "Antigravity", 1.38), (AssistantProvider.Gemini, "Gemini", 1d)
            };
            for (int i = 0; i < providers.Length; i++)
            {
                var (provider, label, weight) = providers[i];
                tabs.ColumnDefinitions[i].Width = new GridLength(weight, GridUnitType.Star);
                var candidate = _assistants.FirstOrDefault(t => t.Provider == provider);
                var selected = tool?.Provider == provider;
                var caption = candidate == null ? label : candidate.Name + " · " + AssistantAccountText(candidate);
                var tab = PickerSegment(label, caption, selected, () =>
                {
                    if (candidate == null || selected) return;
                    SwitchAssistant(candidate);
                    expanded = false;
                    Render();
                });
                tab.IsEnabled = !detecting && candidate != null;
                Place(tabs, tab, column: i);
            }
            top.Children.Add(PickerStrip(tabs));
            top.Children.Add(Line());
            Place(panel, top);

            var list = new StackPanel { Spacing = 2, Margin = new Thickness(0, 5, 4, 6) };
            var scroll = new ScrollViewer
            {
                Content = list, HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            AutomationProperties.SetName(scroll, "模型列表");
            Place(panel, scroll, 1);
            if (detecting || tool == null)
                list.Children.Add(Hint(detecting ? "正在检测本机助手和模型…" : "点击下方刷新按钮，检测本机可用的助手。"));
            else
            {
                if (!tool.CanSend || tool.Login == AssistantLogin.Unknown)
                {
                    var note = Hint(AssistantUsageHint(tool));
                    note.FontSize = AppFonts.Size(10);
                    list.Children.Add(new Border { Child = note, Background = Brush(Tint),
                        Padding = new Thickness(9), CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 2, 0, 5) });
                }
                if (tool.Login != AssistantLogin.Missing)
                {
                    PickerModels(list, tool, expanded, show => expanded = show, Render);
                    if (tool.Provider is AssistantProvider.Codex or AssistantProvider.Claude)
                        Place(panel, PickerEffort(tool, height >= 405, Render), 2);
                }
            }

            var account = tool == null ? "本机助手" : tool.Name + " · " + AssistantAccountText(tool);
            var status = PickerStatus(account, tool?.Login switch
            {
                AssistantLogin.SignedIn => Blue,
                AssistantLogin.SignedOut or AssistantLogin.ApiKey => 0xc97726u,
                _ => Muted
            });
            if (tool != null) ToolTipService.SetToolTip(status, AssistantUsageHint(tool));
            var refresh = Tool(Symbol.Refresh, "重新检测本机助手和模型");
            refresh.IsEnabled = !detecting;
            refresh.Click += async (_, _) => await Refresh();
            var bottom = new StackPanel { Spacing = 2 };
            bottom.Children.Add(Line());
            bottom.Children.Add(Pair(status, refresh));
            Place(panel, bottom, 3);
        }

        async Task Refresh()
        {
            if (refreshing || _disposed || closed) return;
            refreshing = true;
            Render();
            try
            {
                // The editor can already be scanning while the popup is opening.
                if (_detectingAssistants)
                {
                    while (!closed && !_disposed && _detectingAssistants) await Task.Delay(120);
                }
                else await RefreshAssistantsAsync();
            }
            catch (OperationCanceledException) { }
            finally { refreshing = false; Render(); }
        }
        Render();
        flyout.ShowAt(anchor);
        if (_detectingAssistants || _assistants.Count == 0) _ = Refresh();
    }

    private static StackPanel PickerStatus(string text, uint color)
    {
        var row = Row(6);
        row.Margin = new Thickness(3, 0, 3, 0);
        row.Children.Add(new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = Brush(color) });
        row.Children.Add(Label(text, 10.5, Muted));
        AutomationProperties.SetName(row, text);
        return row;
    }

    private static Border PickerStrip(Grid row) => new()
    {
        Child = row, Padding = new Thickness(3), Background = Brush(Raised), CornerRadius = new CornerRadius(9)
    };

    private void PickerModels(StackPanel list, AssistantTool tool, bool expanded, Action<bool> remember, Action update)
    {
        var selected = SelectedAssistantModel;
        var models = (tool.Models ?? (tool.Provider == AssistantProvider.Claude && tool.CanSend
            ? new[] { "sonnet", "opus", "haiku" } : [])).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToArray();
        var custom = selected != null && !models.Contains(selected);
        var more = models.Length > 3;
        void Select(string? model)
        {
            ChooseAssistant(tool, model, tool.CompatibleEffort(model, SelectedAssistantEffort));
            update();
        }

        var normal = PickerSegment(selected == null ? "默认模型  ✓" : "使用默认模型",
            "使用助手默认模型", selected == null, () => Select(null));
        normal.Background = Brush(0, 0);
        normal.Padding = new Thickness(7, 0, 6, 0);
        normal.HorizontalAlignment = HorizontalAlignment.Right;
        var title = Label("模型", 10.5, Muted, true);
        title.Margin = new Thickness(5, 0, 0, 0);
        list.Children.Add(Pair(title, normal));

        Button ModelRow(string model, bool typed = false)
        {
            var active = model == selected;
            var display = AssistantModelTitle(model);
            var summary = typed ? "自定义 ID  ·  " + model : model switch
            {
                "gpt-6.2-sol" => "响应快，适合字幕校对和日常剪辑",
                "gpt-6.2-astra" => "适合复杂指令和多步修改",
                "gpt-6-astra" => "上一代模型，适合复杂任务",
                "gpt-6.1-terra" => "适合结合截图理解画面",
                "sonnet" => "兼顾速度与理解能力",
                "opus" => "适合复杂的多步任务",
                "haiku" => "适合快速处理简单请求",
                _ => display == model ? $"来自 {tool.Name} 的模型列表" : "模型 ID  ·  " + model
            };
            var texts = new StackPanel { Spacing = 1 };
            var name = Label(display, 12, Ink, true);
            var note = Label(summary, 10, Muted);
            name.TextTrimming = note.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(name);
            texts.Children.Add(note);
            var check = Glyph(Symbol.Accept, 13);
            check.Foreground = Brush(Blue);
            check.Opacity = active ? 1 : 0;
            var row = new Button
            {
                Content = Pair(texts, check), Padding = new Thickness(7, 4, 8, 4),
                Background = Brush(0, 0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(7),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(row, "选择模型 " + display);
            AutomationProperties.SetItemStatus(row, active ? "已选择" : "");
            ToolTipService.SetToolTip(row, model);
            row.Click += (_, _) => Select(model);
            Feedback(row);
            return row;
        }

        if (custom) list.Children.Add(ModelRow(selected!, true));
        foreach (var model in models.Take(3)) list.Children.Add(ModelRow(model));
        if (models.Length == 0)
        {
            var text = Hint("助手未返回模型列表。可以使用默认模型，或填写模型 ID。");
            text.FontSize = AppFonts.Size(10.5);
            text.Margin = new Thickness(6, 7, 6, 10);
            list.Children.Add(text);
        }
        if (more)
        {
            var extra = new StackPanel { Spacing = 2 };
            var caption = Label("", 10.5, Muted);
            var chevron = Glyph((Symbol)0xE70D, 11);
            chevron.Foreground = Brush(Muted);
            var toggle = new Button
            {
                Content = Pair(caption, chevron), Padding = new Thickness(7, 3, 8, 3),
                Background = Brush(0, 0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            Feedback(toggle);
            var current = Array.IndexOf(models, selected);
            var shown = expanded || current >= 3;
            void Expand(bool show)
            {
                shown = show;
                extra.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                chevron.Glyph = char.ConvertFromUtf32(show ? 0xE70E : 0xE70D);
                caption.Text = show ? "收起更多模型" : $"更多模型   {models.Length - 3}";
                AutomationProperties.SetName(toggle, caption.Text);
                if (!show || extra.Children.Count != 0) return;
                for (int index = 3; index < models.Length; index++)
                {
                    var row = ModelRow(models[index]);
                    if (index == current) row.Loaded += (_, _) => row.StartBringIntoView();
                    extra.Children.Add(row);
                }
            }
            toggle.Click += (_, _) =>
            {
                Expand(!shown);
                remember(shown);
                if (shown) extra.Children[0].StartBringIntoView();
            };
            Expand(shown);
            list.Children.Add(toggle);
            list.Children.Add(extra);
        }

        var id = new TextBox
        {
            Text = custom ? selected! : "", PlaceholderText = "自定义模型 ID", MaxLength = 128,
            MinWidth = 0, FontFamily = UiFont, FontSize = AppFonts.Size(10.5),
            Padding = new Thickness(7, 4, 6, 4), Margin = new Thickness(0, 0, 6, 0)
        };
        AutomationProperties.SetName(id, "自定义模型 ID");
        var error = Hint("ID 须以字母或数字开头，可包含 _ . / : + @ -", 0xc97726);
        error.FontSize = AppFonts.Size(10);
        error.Visibility = Visibility.Collapsed;
        void Apply()
        {
            var value = id.Text.Trim();
            if (Regex.IsMatch(value, @"\A[a-zA-Z0-9][a-zA-Z0-9_./:+@-]{0,127}\z"))
                Select(value);
            else
            {
                error.Visibility = Visibility.Visible;
                id.Focus(FocusState.Programmatic);
                error.StartBringIntoView();
            }
        }
        var use = Plain("使用", "使用自定义模型 ID", Apply);
        use.IsEnabled = custom;
        id.TextChanged += (_, _) =>
        {
            use.IsEnabled = !string.IsNullOrWhiteSpace(id.Text);
            error.Visibility = Visibility.Collapsed;
        };
        id.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            Apply();
        };
        var edit = Pair(id, use);
        edit.Margin = new Thickness(5, 5, 4, 0);
        list.Children.Add(edit);
        list.Children.Add(error);
    }

    private StackPanel PickerEffort(AssistantTool tool, bool showHelp, Action update)
    {
        var levels = tool.EffortLevels(SelectedAssistantModel);
        var selected = tool.CompatibleEffort(SelectedAssistantModel, SelectedAssistantEffort);
        var section = new StackPanel { Spacing = 5, Margin = new Thickness(0, 0, 0, 7) };
        section.Children.Add(Line());
        section.Children.Add(Pair(Label("思考强度", 11, Ink, true), Label(AssistantEffortTitle(selected), 11, Muted)));
        if (levels.Count == 1)
        {
            if (showHelp) section.Children.Add(Label("当前模型未提供可选档位，将使用默认强度。", 10, Muted));
            return section;
        }
        var choices = Columns(Enumerable.Repeat(-1d, levels.Count).ToArray());
        for (int i = 0; i < levels.Count; i++)
        {
            var level = levels[i];
            var label = AssistantEffortTitle(level);
            Place(choices, PickerSegment(label, "思考强度 " + label, selected == level, () =>
            {
                ChooseAssistant(tool, SelectedAssistantModel, level);
                update();
            }), column: i);
        }
        section.Children.Add(PickerStrip(choices));
        if (showHelp)
            section.Children.Add(Label(tool.Provider == AssistantProvider.Claude ? "实际可用强度以所选 Claude 模型为准。" :
                selected == null ? "由助手按当前模型的默认设置处理。" :
                "可用强度取决于所选模型。", 10, Muted));
        return section;
    }

    private static Button PickerSegment(string title, string name, bool selected, Action click)
    {
        var label = Label(title, 10.5, selected ? Ink : Muted, selected);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        var button = new Button
        {
            Content = label, Height = 26, MinHeight = 0, MinWidth = 0, Padding = new Thickness(2, 0, 2, 0),
            Background = selected ? Brush(RailSurface) : Brush(0, 0), BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetItemStatus(button, selected ? "已选择" : "");
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => click();
        Feedback(button);
        return button;
    }
}
