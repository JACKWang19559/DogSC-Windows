using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Windows.UI.Core;

namespace DogSC;

public sealed partial class EditorView
{
    private CancellationTokenSource? _assistantScan;
    private IReadOnlyList<AssistantTool> _assistants = [];
    private bool _detectingAssistants;
    private AssistantTool? ActiveAssistant { get; set; }
    private readonly Dictionary<AssistantProvider, (string? Model, string? Effort)> _assistantChoices = [];
    private string? SelectedAssistantModel => ActiveAssistant is { } t ? _assistantChoices.GetValueOrDefault(t.Provider).Model : null;
    private string? SelectedAssistantEffort => ActiveAssistant is { } t ?
        t.CompatibleEffort(SelectedAssistantModel, _assistantChoices.GetValueOrDefault(t.Provider).Effort) : null;
    private readonly TextBlock _assistantContext = Hint("");
    private readonly TextBlock _modelLabel = Label("检测中…", 12, Muted);
    private readonly Border _modelDot = new() { CornerRadius = new CornerRadius(4), Width = 6, Height = 6 };
    private readonly Button _modelButton = new();
    private readonly Button _assistantSend = new();
    private readonly TextBox _assistantInstruction = new()
    {
        TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxLength = 8192,
        PlaceholderText = "描述你想要的修改，Ctrl+V 粘贴截图…", MinHeight = 48, MaxHeight = 112,
        FontFamily = UiFont, FontSize = AppFonts.Size(13), BorderThickness = new Thickness(0),
        Padding = new Thickness(4,3,4,1), Background = Brush(0,0), Foreground = Brush(Ink)
    };
    private bool _translationOnly;
    private AssistantProvider? _directProvider;
    private readonly StackPanel _directNotice = new() { Visibility = Visibility.Collapsed };

    private FrameworkElement AssistantWelcome()
    {
        var body = new StackPanel { Spacing = 11, Margin = new Thickness(18, 15, 18, 15) };
        body.Children.Add(new Image
        {
            Source = new BitmapImage(new Uri("ms-appx:///dog.png")), Width = 43, Height = 43,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-3,0,0,0)
        });
        body.Children.Add(Label("想怎么改这段视频？", 17, Ink, true));
        body.Children.Add(_assistantContext);
        body.Children.Add(Hint("将要求、字幕和时间线发给助手。默认先预览，也可点「＋」选择本轮直接剪辑。"));
        body.Children.Add(Line());
        var actions = new StackPanel { Spacing = 2 };
        void Shortcut(FrameworkElement icon, string title, Action action)
        {
            var line = Columns(23, -1, 16);
            Place(line, icon);
            Place(line, Label(title, 13), column: 1);
            var next = Glyph(Symbol.Forward, 11);
            next.Foreground = Brush(Muted);
            Place(line, next, column: 2);
            var button = new Button { Height = 37, Content = line, Background = Brush(0,0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                BorderThickness = new Thickness(0), Padding = new Thickness(2,0,3,0), Foreground = Brush(Ink),
                CornerRadius = new CornerRadius(6) };
            button.Click += (_, _) => { if (!IsBusy && !_disposed) action(); };
            AutomationProperties.SetName(button, title);
            Feedback(button);
            actions.Children.Add(button);
        }
        Shortcut(Glyph(Symbol.Cut, 15), "智能剪辑", () =>
        {
            SetAssistantDraft("剪掉重复句、口误和明显的长停顿，保留完整句子和自然停顿。", false);
            if (_project.Captions.Count == 0)
            {
                if (_project.HasAudio) Recognize();
                else Status("这段视频没有音频，可以先导入字幕。");
            }
        });
        Shortcut(Glyph(Symbol.Caption, 15), "生成中英双语字幕", () =>
        {
            if (_project.Captions.Count > 0) SetAssistantDraft("英语", true);
            else if (_project.HasAudio) Recognize(true);
            else { ShowSide(Studio.Captions); Status("没有可识别的音频，请先导入字幕。"); }
        });
        Shortcut(AssistantMark(15, Ink), "在开头做一个标题动画", AssistantTitleAction);
        var waveform = Row(1.7);
        foreach (var height in new[] { 4, 9, 15, 7, 11, 5 })
            waveform.Children.Add(new Border { Width = 1.25, Height = height, CornerRadius = new CornerRadius(1),
                Background = Brush(Ink), VerticalAlignment = VerticalAlignment.Center });
        Shortcut(waveform, "加一段轻柔的背景音乐", AssistantMusicAction);
        body.Children.Add(actions);
        return body;
    }

    private void UpdateAssistantContext()
    {
        var details = new List<string> { "时长 " + Clock(_project.TimelineDuration, false),
            $"{_project.Captions.Count} 条字幕", $"{_project.Clips.Count} 个片段" };
        if (_project.ManualFocus.Count > 0) details.Add($"{_project.ManualFocus.Count} 处运镜");
        if (_flags.Count > 0) details.Add($"{_flags.Count} 个标记时间点");
        details.Add($"{_project.Sources.Count} 个素材");
        _assistantContext.Text = string.Join(" · ", details);
    }

    private void BuildAssistantComposer()
    {
        var column = new StackPanel { Spacing = 3 };
        _assistantCompose.CornerRadius = new CornerRadius(14);
        _assistantCompose.Margin = new Thickness(10,0,10,10);
        _assistantCompose.BorderThickness = new Thickness(1);
        _assistantCompose.BorderBrush = Brush(Divider);
        _assistantCompose.Background = Brush(RailSurface);
        _assistantCompose.Padding = new Thickness(8);
        _assistantCompose.Child = column;
        _assistantInstruction.GotFocus += (_, _) => _assistantCompose.BorderBrush = Brush(Blue, 145);
        _assistantInstruction.LostFocus += (_, _) => _assistantCompose.BorderBrush = Brush(Divider);
        foreach (var key in new[] { "TextControlBorderThemeThickness", "TextControlBorderThemeThicknessFocused" })
            _assistantInstruction.Resources[key] = new Thickness(0);
        foreach (var key in new[] { "TextControlBackgroundFocused", "TextControlBackgroundPointerOver",
            "TextControlBorderBrushFocused", "TextControlBorderBrushPointerOver" })
            _assistantInstruction.Resources[key] = Brush(0,0);
        _assistantInstruction.TextChanged += (_, _) => UpdateSendButton();
        _assistantInstruction.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != VirtualKey.Enter ||
                (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                    & CoreVirtualKeyStates.Down) == 0) return;
            e.Handled = true;
            await SendToAssistantAsync();
        };
        AutomationProperties.SetName(_assistantInstruction, "本机助手剪辑要求");
        _directNotice.Children.Add(Pair(Label("本轮直接剪辑 · 可撤销",12,Blue,true),
            Tool(Symbol.Cancel, "取消直接剪辑，改为预览", () => { _directProvider = null; UpdateSendButton(); })));
        column.Children.Add(_directNotice);
        BuildAttachmentRow(column);
        column.Children.Add(_assistantInstruction);
        var controls = Columns(30,-1,30);
        var add = Tool(Symbol.Add,"添加截图或打开更多助手设置");
        add.Click += (_, _) => OpenAssistantOptions(add);
        Place(controls,add);
        var caption = Columns(12,-1,16);
        _modelLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        Place(caption,_modelDot);
        Place(caption,_modelLabel,column:1);
        var chevron = Glyph((Symbol)0xE70D, 10);
        chevron.Foreground = Brush(Muted);
        Place(caption,chevron,column:2);
        _modelButton.Content = caption;
        _modelButton.CornerRadius = new CornerRadius(7);
        _modelButton.Padding = new Thickness(6,0,5,0);
        _modelButton.Height = 28;
        _modelButton.BorderThickness = new Thickness(0);
        _modelButton.Background = Brush(0,0);
        _modelButton.HorizontalAlignment = HorizontalAlignment.Right;
        _modelButton.Click += (_, _) => OpenAssistantPicker(_modelButton);
        AutomationProperties.SetAutomationId(_modelButton,"AssistantPickerButton");
        Place(controls,_modelButton,column:1);
        _assistantSend.Width = _assistantSend.Height = 28;
        _assistantSend.MinWidth = _assistantSend.MinHeight = 0;
        _assistantSend.Padding = _assistantSend.BorderThickness = new Thickness(0);
        _assistantSend.CornerRadius = new CornerRadius(14);
        _assistantSend.Click += async (_, _) => await SendToAssistantAsync();
        AutomationProperties.SetName(_assistantSend, "发送给所选助手并预览建议");
        Place(controls,_assistantSend,column:2);
        column.Children.Add(controls);
        UpdateAssistantButton();
    }

    private void OpenAssistantOptions(Button plus)
    {
        var menu = new MenuFlyout();
        void Option(string name, Action action)
        {
            var item = new MenuFlyoutItem { Text = name };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Option("添加截图", PickAssistantImage);
        if (_directProvider != null)
            Option("本轮改为先预览", () => { _directProvider = null; UpdateSendButton(); });
        else if (!_translationOnly && ActiveAssistant is { CanSend: true,
                     Provider: AssistantProvider.Codex or AssistantProvider.Claude } tool)
            Option("本轮直接剪辑", () =>
            {
                if (IsBusy || _disposed || ActiveAssistant?.Provider != tool.Provider) return;
                _directProvider = tool.Provider;
                UpdateSendButton();
                Status("本轮发送后将直接应用剪切和字幕修改，可一次撤销。");
            });
        Option("AI 设置", OpenAssistantSettings);
        Option(_translationOnly ? "恢复剪辑模式" : "只翻译字幕", () =>
            SetAssistantDraft(_translationOnly ? "" : "英语", !_translationOnly));
        if (_review.Text.Length != 0) Option("查看上次建议", () => ShowAssistantPage(_assistantReviewScroll));
        Option("本地规则、模型服务与 MCP", () => ShowAssistantPage(_assistantSettings));
        Option("重新检测本机助手", () => _ = RefreshAssistantsAsync());
        menu.ShowAt(plus);
    }

    private void SetAssistantDraft(string text, bool translate)
    {
        _translationOnly = translate;
        _assistantInstruction.Text = text;
        _assistantInstruction.PlaceholderText = translate ? "输入目标语言" : "描述你想要的修改，Ctrl+V 粘贴截图…";
        _assistantInstruction.Focus(FocusState.Programmatic);
        _assistantInstruction.SelectAll();
        UpdateSendButton();
    }

    private void UpdateSendButton()
    {
        bool ready = !string.IsNullOrWhiteSpace(_assistantInstruction.Text) && ActiveAssistant?.CanSend == true &&
            !_detectingAssistants && (_assistantImage == null || ActiveAssistant.Provider == AssistantProvider.Codex);
        _assistantSend.IsEnabled = ready;
        _assistantSend.Background = ready ? Brush(Blue) : Brush(0,0);
        _assistantSend.Content = Glyph(Symbol.Up, 14);
        _assistantSend.Foreground = ready ? Brush(Contrast) : Brush(Muted);
        if (_translationOnly || ActiveAssistant?.Provider != _directProvider) _directProvider = null;
        _directNotice.Visibility = _directProvider == null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(_assistantSend, _directProvider == null ? "发送给所选助手并预览建议" : "发送并直接剪辑本轮");
        var tip = _translationOnly ? "翻译字幕" : _directProvider == null ? "发送并预览建议" : "发送并直接剪辑本轮";
        ToolTipService.SetToolTip(_assistantSend, tip + "  Ctrl+Enter · 使用所选工具的账号或计费配置");
        UpdateAttachmentRow();
    }

    private async Task RefreshAssistantsAsync()
    {
        if (_disposed || _detectingAssistants) return;
        _assistantScan?.Dispose();
        _assistantScan = new CancellationTokenSource();
        var token = _assistantScan.Token;
        _detectingAssistants = true;
        UpdateAssistantButton();
        try
        {
            var tools = await AssistantCli.DetectAsync(token);
            if (_disposed || token.IsCancellationRequested) return;
            _assistants = tools;
            ActiveAssistant = tools.FirstOrDefault(t => t.Provider == ActiveAssistant?.Provider && t.CanSend)
                ?? tools.FirstOrDefault(t => t.Login == AssistantLogin.SignedIn)
                ?? tools.FirstOrDefault(t => t.CanSend) ?? tools.FirstOrDefault(t => t.Login != AssistantLogin.Missing)
                ?? tools.FirstOrDefault();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!_disposed) Status("未能完成检测，请检查安装情况后重新检测。", true); }
        finally
        {
            _detectingAssistants = false;
            if (!_disposed) UpdateAssistantButton();
        }
    }

    private void SwitchAssistant(AssistantTool tool)
    {
        ActiveAssistant = tool;
        UpdateAssistantButton();
    }

    private void ChooseAssistant(AssistantTool tool, string? model, string? effort)
    {
        _assistantChoices[tool.Provider] = (model,tool.CompatibleEffort(model,effort));
        SwitchAssistant(tool);
    }

    private static string AssistantAccountText(AssistantTool tool) => tool.Login switch
    {
        AssistantLogin.Missing => "未安装", AssistantLogin.SignedOut => "未登录",
        AssistantLogin.ApiKey => "密钥模式", AssistantLogin.SignedIn => "已登录", _ => "待确认登录"
    };

    private static string AssistantUsageHint(AssistantTool tool)
    {
        var command = tool.Provider switch
        {
            AssistantProvider.Codex => "codex login", AssistantProvider.Claude => "claude auth login",
            AssistantProvider.Gemini => "gemini", _ => "agy"
        };
        return tool.Login switch
        {
            AssistantLogin.Missing => $"请先安装 {tool.Name}，在终端运行 {command} 登录，再重新检测。",
            AssistantLogin.SignedOut => $"请在终端运行 {command} 登录，再重新检测。",
            AssistantLogin.ApiKey => $"要使用账号额度，请在终端运行 {command} 切换登录后重新检测。",
            AssistantLogin.SignedIn => "沿用本机登录，使用该工具的账号额度。",
            _ => "请先在该工具中确认登录状态及计费方式。"
        };
    }

    private static string AssistantModelTitle(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return "默认模型";
        if (!model.StartsWith("gpt-",StringComparison.OrdinalIgnoreCase))
            return model is "sonnet" or "opus" or "haiku" ? char.ToUpperInvariant(model[0]) + model[1..] : model;
        return "GPT-" + string.Join("-", model[4..].Split('-').Select(s =>
            s.Length > 0 && s is "astra" or "sol" or "terra" ? char.ToUpperInvariant(s[0]) + s[1..] : s));
    }

    private static string AssistantEffortTitle(string? effort) => effort switch
    {
        "low" => "低", "medium" => "中", "high" => "高", "xhigh" => "很高", "max" => "最高",
        "ultra" => "超高", "persistent" => "持续", _ => "默认"
    };

    private void UpdateAssistantButton()
    {
        var tool = ActiveAssistant;
        var label = _detectingAssistants ? "检测中…" : tool == null ? "选择助手" :
            !tool.CanSend ? tool.Name + " · " + AssistantAccountText(tool) :
            (SelectedAssistantModel == null ? tool.Name : AssistantModelTitle(SelectedAssistantModel)) +
            (tool.Provider is AssistantProvider.Codex or AssistantProvider.Claude ? " · " + AssistantEffortTitle(SelectedAssistantEffort) : "");
        _modelLabel.Text = label;
        _modelDot.Background = Brush(tool?.Login == AssistantLogin.SignedIn ? Blue : Muted);
        var status = tool == null ? label : $"{tool.Name} {tool.Version} · {AssistantAccountText(tool)} · {label}";
        AutomationProperties.SetName(_modelButton, "选择本机助手 · " + status);
        ToolTipService.SetToolTip(_modelButton, status);
        UpdateSendButton();
    }

    private async Task SendToAssistantAsync()
    {
        if (_disposed || IsBusy || !_assistantSend.IsEnabled || ActiveAssistant is not { CanSend: true } tool) return;
        var instruction = _assistantInstruction.Text.Trim();
        var model = SelectedAssistantModel;
        var effort = SelectedAssistantEffort;
        var translate = _translationOnly;
        var image = _assistantImage;
        bool direct = !translate && _directProvider == tool.Provider;
        _directProvider = null;
        UpdateSendButton();
        string waiting = direct ? $"等待 {tool.Name} 提交本轮剪辑…" : $"等待 {tool.Name} 返回建议…";
        ClearProposal(waiting);
        await RunMediaOperation(false, title: direct ? "直接剪辑" : "生成剪辑建议",
            detail: $"{tool.Name} 正在处理字幕和时间线",
            job: async (_, token) =>
            {
                _progress.IsIndeterminate = true;
                _percent.Text = "";
                var plan = await AssistantCli.RequestAsync(CaptureAssistantSnapshot(), instruction,
                    tool, model, effort, translate, token, image, direct ? ClientPath : null);
                token.ThrowIfCancellationRequested();
                if (_disposed) return;
                if (direct) ApplyAssistantEdit(plan);
                else PreviewProposal(plan);
                _assistantImage = null;
                _translationOnly = false;
                _assistantInstruction.Text = "";
                _assistantInstruction.PlaceholderText = "描述你想要的修改，Ctrl+V 粘贴截图…";
                UpdateSendButton();
                SaveAssistantTurn(instruction, plan, translate);
            });
        if (!_disposed && _review.Text == waiting) ClearProposal(_status.Text, true);
    }
}
