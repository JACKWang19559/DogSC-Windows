using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using Windows.ApplicationModel.DataTransfer;

namespace DogSC;

public sealed partial class EditorView
{
    private readonly ScrollViewer _aiScroll = new() { Visibility = Visibility.Collapsed };
    private readonly PasswordBox _apiKey = new() { PlaceholderText = "API 密钥（按需填写）", MaxLength = 8192 };
    private readonly TextBlock _review = Hint("先预览建议，确认后才会修改工程。");
    private readonly StackPanel _confirm = Row(5);
    private readonly ToggleSwitch _mcpToggle = new() { OnContent = "已开启", OffContent = "已关闭" };
    private readonly Button _copySession = Tool(Symbol.Copy, "复制当前 MCP 会话配置", text: "复制配置");
    private AssistantPlan? _proposal;
    private AssistantBridge? _bridge;

    private ScrollViewer AssistantPanel()
    {
        var body = new StackPanel { Spacing = 9, Margin = new Thickness(14,10,14,16) };
        body.Children.Add(Pair(Label("AI 剪辑", 15, Ink, true),
            Tool(Symbol.Cancel, "收起 AI 剪辑面板", () => ShowSide(Studio.None))));
        _review.IsTextSelectionEnabled = true;
        var review = new ScrollViewer { Content = _review, MaxHeight = 188, Padding = new Thickness(10) };
        body.Children.Add(new Border { Child = review, Background = Brush(0x242c3b), CornerRadius = new CornerRadius(6) });
        _confirm.Children.Add(Tool(Symbol.Accept, "应用剪辑建议", ApplyProposal, "应用建议", true));
        _confirm.Children.Add(Tool(Symbol.Clear, "放弃剪辑建议", () => ClearProposal("已放弃建议，工程未修改。"), "放弃"));
        _confirm.Visibility = Visibility.Collapsed;
        body.Children.Add(_confirm);
        body.Children.Add(Line());
        body.Children.Add(Label("本地规则", 14, Ink, true));
        var trim = new CheckBox { Content = "裁掉首尾无字幕部分", IsChecked = true };
        var repeats = new CheckBox { Content = "剪掉相邻的重复句", IsChecked = true };
        var pad = new NumberBox { Minimum = 0, Maximum = 10, Value = .25, SmallChange = .05, Width = 110,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        AutomationProperties.SetName(pad, "首尾各留秒数");
        body.Children.Add(trim);
        body.Children.Add(Pair(Label("首尾各留（秒）"), pad));
        body.Children.Add(repeats);
        body.Children.Add(Tool(Symbol.Find, "预览本地剪辑建议", () =>
        {
            if (IsBusy || _disposed) return;
            StopPlayback();
            try
            {
                PreviewProposal(AssistantService.Suggest(AssistantSnapshot.Capture(_project),
                    double.IsFinite(pad.Value) ? pad.Value : .25, trim.IsChecked == true, repeats.IsChecked == true));
            }
            catch (Exception ex) { ClearProposal(ex.Message, true); }
        }, "预览本地建议"));
        body.Children.Add(Line());

        var remote = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        var toggle = new ToggleSwitch { OnContent = "已开启", OffContent = "已关闭" };
        AutomationProperties.SetName(toggle, "启用模型服务");
        toggle.Toggled += (_, _) =>
        {
            remote.Visibility = toggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
            if (!toggle.IsOn) _apiKey.Password = "";
        };
        body.Children.Add(Pair(Label("模型服务", 14, Ink, true), toggle));
        var endpoint = new TextBox { PlaceholderText = "服务地址，如 https://…/v1", IsSpellCheckEnabled = false };
        var model = new TextBox { PlaceholderText = "模型名称", MaxLength = 256, IsSpellCheckEnabled = false };
        var instruction = new TextBox { PlaceholderText = "例如，剪掉重复句，保留中间停顿", MaxLength = 8192,
            AcceptsReturn = true, MinHeight = 80, TextWrapping = TextWrapping.Wrap };
        var translate = new CheckBox { Content = "只翻译字幕" };
        translate.Click += (_, _) => instruction.PlaceholderText = translate.IsChecked == true ?
            "填写目标语言，如简体中文" : "例如，剪掉重复句，保留中间停顿";
        remote.Children.Add(Hint("支持 OpenAI 兼容接口。点击发送后，服务会收到指令、剪辑时间和字幕。密钥只在本次编辑中保留。"));
        remote.Children.Add(endpoint);
        remote.Children.Add(model);
        remote.Children.Add(_apiKey);
        remote.Children.Add(translate);
        remote.Children.Add(instruction);
        var send = Tool(Symbol.Send, "发送字幕和时间线给模型", text: "发送并预览建议");
        send.Click += async (_, _) =>
        {
            if (_disposed || IsBusy || !toggle.IsOn) return;
            ClearProposal("等待模型返回建议…");
            await RunMediaOperation(false, title: "生成剪辑建议", detail: "模型服务正在处理字幕和时间线",
                job: async (_, token) =>
                {
                    _progress.IsIndeterminate = true;
                    _percent.Text = "";
                    var plan = await AssistantService.RequestAsync(AssistantSnapshot.Capture(_project),
                        instruction.Text, endpoint.Text, model.Text, _apiKey.Password, translate.IsChecked == true, token);
                    token.ThrowIfCancellationRequested();
                    if (!_disposed) PreviewProposal(plan);
                });
            if (!_disposed && _review.Text == "等待模型返回建议…") ClearProposal(_status.Text, true);
        };
        remote.Children.Add(send);
        body.Children.Add(remote);
        body.Children.Add(Line());
        AutomationProperties.SetName(_mcpToggle, "启用 MCP");
        _mcpToggle.Toggled += (_, _) => ConfigureBridge();
        _copySession.IsEnabled = false;
        _copySession.Click += (_, _) => CopySession();
        body.Children.Add(Pair(Label("MCP", 14, Ink, true), _mcpToggle));
        body.Children.Add(Hint("允许持有本次配置的本机客户端读取时间线和字幕、提交建议。关闭后配置失效。"));
        body.Children.Add(_copySession);
        _aiScroll.Content = body;
        return _aiScroll;
    }

    private void ClearProposal(string message, bool error = false)
    {
        _proposal = null;
        _confirm.Visibility = Visibility.Collapsed;
        _review.Text = message;
        _review.Foreground = Brush(error ? 0xff968bu : Muted);
        _aiScroll.ChangeView(null, 0, null, true);
    }

    private void PreviewProposal(AssistantPlan plan)
    {
        if (!plan.Snapshot.Matches(_project)) { ClearProposal("工程已变化，请重新生成建议。"); return; }
        ClearProposal(plan.Describe());
        if (!plan.HasChanges) return;
        _proposal = plan;
        _review.Foreground = Brush(Ink);
        _confirm.Visibility = Visibility.Visible;
        ShowSide(Studio.Assistant);
        Status("请确认建议，应用后可撤销");
    }

    private void ApplyProposal()
    {
        if (_disposed || IsBusy || _proposal is not { } plan) return;
        StopPlayback();
        CancelTarget();
        try
        {
            var time = _time - plan.Cuts.Sum(c => Math.Clamp(_time - c.Start, 0, c.End - c.Start));
            if (!plan.Apply(_project)) { ClearProposal("未修改工程。"); return; }
            ClearProposal("已应用全部建议，按 Ctrl+Z 可一次撤销。");
            _time = Math.Clamp(time, 0, _project.TimelineDuration);
            _selection = _project.ClipIndexAt(_time);
            _focusIndex = -1;
            EditApplied();
            RevealNeedle();
        }
        catch (Exception ex) { ClearProposal(ex.Message, true); }
    }

    private Task<T> WithEditor<T>(AssistantBridge? owner, CancellationToken token, Func<T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_ui.TryEnqueue(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                if (_disposed || owner == null || _bridge != owner || IsBusy || _dialogOpen || _scrubbing || _settingFocus)
                    throw new InvalidOperationException("编辑器正忙或已关闭。");
                completion.TrySetResult(action());
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        })) completion.TrySetCanceled();
        return completion.Task;
    }

    private static string ClientPath => Path.Combine(AppContext.BaseDirectory, "mcp", "DogSC.Mcp.exe");

    private void ConfigureBridge()
    {
        _bridge?.Dispose();
        _bridge = null;
        _copySession.IsEnabled = false;
        if (_disposed || !_mcpToggle.IsOn) return;
        try
        {
            if (!File.Exists(ClientPath)) throw new FileNotFoundException("找不到 mcp 目录下的 DogSC.Mcp.exe。");
            AssistantBridge? owner = null;
            _bridge = owner = new AssistantBridge(
                token => WithEditor(owner, token, () => AssistantSnapshot.Capture(_project)),
                (plan, token) => WithEditor(owner, token, () =>
                {
                    if (_proposal != null || !plan.Snapshot.Matches(_project)) return false;
                    StopPlayback();
                    PreviewProposal(plan);
                    return true;
                }));
            _copySession.IsEnabled = true;
        }
        catch (Exception ex)
        {
            _mcpToggle.IsOn = false;
            Status(ex.Message, true);
        }
    }

    private void CopySession()
    {
        if (_bridge == null || _disposed) return;
        try
        {
            var config = new { mcpServers = new { dogsc = new { command = ClientPath, env = new { DOGSC_MCP_SESSION = _bridge.Session } } } };
            var data = new DataPackage();
            data.SetText(JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
            if (Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false }))
                Status("已复制当前工程的 MCP 配置");
            else Status("剪贴板暂时不可用，请重试。", true);
        }
        catch (Exception ex) { Status($"无法复制配置，{ex.Message}", true); }
    }
}
