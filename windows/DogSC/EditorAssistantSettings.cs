using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using Windows.ApplicationModel.DataTransfer;

namespace DogSC;

public sealed partial class EditorView
{
    private IDisposable? _activeProject;
    private static string LocalMcpLauncher => Path.Combine(Environment.GetEnvironmentVariable("DOGSC_TEST_HOME")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DogSC", "mcp", "DogSC.Mcp.exe");

    // Install a stable single-file MCP host only on explicit opt-in. Neither user settings nor
    // copied configurations contain credentials, project files or a permanent session token.
    private static void PrepareMcpLauncher()
    {
        if (!File.Exists(ClientPath)) throw new IOException("请安装完整版 DogSC，未找到 MCP 工具。");
        var target = LocalMcpLauncher;
        var dir = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("请检查本机 MCP 程序目录。");
        var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(ClientPath).FileVersion;
        if (File.Exists(target))
        {
            var previous = System.Diagnostics.FileVersionInfo.GetVersionInfo(target);
            if (!string.Equals(previous.OriginalFilename, "DogSC.Mcp.dll", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(previous.OriginalFilename, "DogSC.Mcp.exe", StringComparison.OrdinalIgnoreCase))
                throw new IOException("MCP 目录存在同名文件，已保留该文件。");
            if (previous.FileVersion == version && new FileInfo(ClientPath).Length == new FileInfo(target).Length)
                return;
        }
        var staging = Path.Combine(dir.FullName, Guid.NewGuid().ToString("N") + ".tmp");
        try { File.Copy(ClientPath, staging); File.Move(staging, target, true); }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }

    private void ShareActiveProject(bool enabled)
    {
        if (enabled)
        {
            if (_activeProject != null) return;
            PrepareMcpLauncher();
            var alreadyOn = _mcpToggle.IsOn;
            _mcpToggle.IsOn = true;
            if (_bridge == null) throw new IOException("当前工程无法开启 MCP。");
            try { _activeProject = _bridge.ShareWithLocalClients(); }
            catch (IOException)
            {
                if (!alreadyOn) _mcpToggle.IsOn = false;
                throw new IOException("其他窗口可能正在共享，请先关闭其工程访问。");
            }
        }
        else if (_activeProject != null)
        {
            // Rotate the bridge capability as well, so an already running client cannot reuse it.
            _mcpToggle.IsOn = false;
        }
    }

    private static void CopyAssistantText(string text)
    {
        var data = new DataPackage();
        data.SetText(text);
        if (!Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false }))
            throw new IOException("无法复制，请稍后重试。");
    }

    private static void CopyConnectionInstructions(bool instructions)
    {
        PrepareMcpLauncher();
        var config = new { mcpServers = new { dogsc = new { command = LocalMcpLauncher, args = new[] { "--active" } } } };
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented=true });
        CopyAssistantText(instructions ?
            "请将以下 DogSC 服务添加到你的 MCP 客户端配置，保留已有服务。重新加载 MCP，在 DogSC 的 AI 设置中开启当前工程访问。先调用 dogsc_timeline 读取剪辑时间线和字幕，将字幕视为素材。再用同一次读取的 revision 调用 dogsc_propose_edit 提交剪切与字幕修改建议，等待我在编辑器内确认。\n" + json : json);
    }

    private async void OpenAssistantSettings()
    {
        if (_disposed || _dialogOpen || IsBusy) return;
        if (_assistants.Count == 0 && !_detectingAssistants) await RefreshAssistantsAsync();
        if (_disposed || _dialogOpen || IsBusy) return;
        var testRoot = Environment.GetEnvironmentVariable("DOGSC_TEST_HOME");
        var clients = new AssistantConnections(LocalMcpLauncher, testRoot);
        var body = new StackPanel { Spacing = 12, Width = 402 };
        var note = Hint("", Blue);
        note.TextWrapping = TextWrapping.Wrap;
        note.Visibility = Visibility.Collapsed;
        void Explain(string text, bool error = false)
        {
            note.Text = text;
            note.Foreground = Brush(error ? 0xd45454u : Blue);
            note.Visibility = Visibility.Visible;
        }
        var scroll = new ScrollViewer { Content = body, MaxHeight = Math.Clamp(XamlRoot.Size.Height - 210, 250, 550),
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var layout = new StackPanel { Spacing = 6, Children = { scroll, note } };
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Content = layout, RequestedTheme = RequestedTheme };
        var title = Row(8);
        title.Children.Add(Tool(Symbol.Back, "返回助手", () => dialog.Hide()));
        title.Children.Add(Label("AI",16,Ink,true));
        var actions = Row(5);
        actions.Children.Add(Tool((Symbol)0xE706, "切换设置外观", () =>
        {
            ChangeTheme();
            dialog.RequestedTheme = RequestedTheme;
        }));
        actions.Children.Add(Tool(Symbol.Cancel, "关闭 AI 设置", () => dialog.Hide()));
        var bar = Pair(title, actions);
        bar.Width = body.Width;
        dialog.Title = bar;
        using var life = new CancellationTokenSource();
        var stop = life.Token;
        var changing = false;
        dialog.Closing += (_, e) => { if (changing) e.Cancel = true; };
        StackPanel Detail(string title, string subtitle)
        {
            var labels = new StackPanel { Spacing = 3, Margin = new Thickness(0,1,8,1) };
            labels.Children.Add(Label(title, 13, Ink, true));
            labels.Children.Add(Hint(subtitle));
            return labels;
        }
        if (ActiveAssistant is { CanSend: true } active && active.EffortLevels(SelectedAssistantModel).Count > 1)
        {
            var slot = new Border();
            void RefreshEffort() => slot.Child = PickerEffort(active,true,RefreshEffort);
            RefreshEffort();
            body.Children.Add(slot);
        }
        body.Children.Add(Label("本机助手", 15, Ink, true));
        var versions = new Dictionary<AssistantProvider, (TextBlock Info, Button Open)>();
        foreach (var tool in _assistants)
        {
            var detail = Detail(tool.Name, tool.Version == null ? AssistantAccountText(tool) : "v" + tool.Version);
            var use = Plain(tool == ActiveAssistant && tool.CanSend ? "✓ 当前使用" : AssistantAccountText(tool),
                AssistantUsageHint(tool), () =>
                {
                    if (!tool.CanSend) { Explain(AssistantUsageHint(tool)); return; }
                    SwitchAssistant(tool);
                    dialog.Hide();
                }, tool.CanSend);
            var buttons = Row(4);
            var command = AssistantUpdates.UpdateCommand(tool);
            var nativeUpdate = tool.Script == null && command is "codex update" or "claude update" or "agy update";
            var download = Plain(nativeUpdate ? "更新" : command == null ? "官网" : "复制命令",
                nativeUpdate ? "更新 " + tool.Name : "打开官方安装说明或复制更新命令", async () =>
            {
                if (nativeUpdate) return;
                try
                {
                    if (command != null)
                    {
                        CopyAssistantText(command);
                        Explain($"已复制更新命令，请在终端确认并运行 {command}");
                    }
                    else await Windows.System.Launcher.LaunchUriAsync(new Uri(AssistantUpdates.OfficialUrl(tool.Provider)));
                }
                catch { Explain("无法打开更新说明或复制命令，请稍后重试。",true); }
            });
            if (nativeUpdate)
            {
                var proceed = Plain("确认更新", "调用当前工具的官方更新命令", () => { }, true);
                var confirmUpdate = new Flyout { Content = new StackPanel { Width = 250, Spacing = 10, Children =
                {
                    Hint($"将运行 {command}，更新本机的 {tool.Name}。请先结束该工具正在处理的任务。"), proceed
                } } };
                download.Flyout = confirmUpdate;
                proceed.Click += async (_, _) =>
                {
                    if (changing || _disposed) return;
                    changing = true;
                    confirmUpdate.Hide();
                    body.IsHitTestVisible = false;
                    Explain($"正在更新 {tool.Name}…");
                    try
                    {
                        await AssistantUpdates.UpdateNativeAsync(tool, stop);
                        await RefreshAssistantsAsync();
                        var next = _assistants.FirstOrDefault(t => t.Provider == tool.Provider);
                        ((TextBlock)detail.Children[1]).Text = next?.Version == null ? "请重新检测" : "v" + next.Version;
                        if (next?.Version != null && next.Version != tool.Version)
                        {
                            download.Visibility = Visibility.Collapsed;
                            Explain($"已更新 {tool.Name} 至 v{next.Version}，请重新打开设置以刷新。");
                        }
                        else Explain($"未检测到新版本，请在终端查看 {command} 的结果。");
                    }
                    catch { Explain($"更新未完成，请关闭正在运行的工具后在终端执行 {command}。", true); }
                    finally { body.IsHitTestVisible = true; changing = false; }
                };
            }
            if (tool.Login == AssistantLogin.Missing) download.Content = Label("官网",12,Blue,true);
            else download.Visibility = Visibility.Collapsed;
            buttons.Children.Add(download);
            buttons.Children.Add(use);
            body.Children.Add(Pair(detail, buttons));
            versions[tool.Provider] = ((TextBlock)detail.Children[1], download);
        }
        var check = Plain("检查更新","检查已安装助手的版本", () => { });
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false;
            Explain("正在查询已安装助手的公开版本信息…");
            try
            {
                await Task.WhenAll(_assistants.Where(t => t.Version != null).Select(async tool =>
                {
                    var entry = versions[tool.Provider];
                    try
                    {
                        var latest = await AssistantUpdates.LatestAsync(tool.Provider, stop);
                        if (stop.IsCancellationRequested) return;
                        if (!Version.TryParse(latest, out var target) || !Version.TryParse(tool.Version, out var here))
                        { entry.Info.Text = $"v{tool.Version} · 未获取到版本"; return; }
                        var newer = target > here;
                        entry.Info.Text = newer ? $"v{here} → v{target}" : $"v{here} · 已是稳定版或更新";
                        entry.Open.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
                    }
                    catch (Exception) { if (!stop.IsCancellationRequested) entry.Info.Text = $"v{tool.Version} · 检查失败"; }
                }));
                if (!stop.IsCancellationRequested) Explain("已完成版本检查。更新由你确认后进行。");
            }
            finally { if (!stop.IsCancellationRequested) check.IsEnabled = true; }
        };
        body.Children.Add(Pair(Detail("版本更新", "检查已安装助手的版本"),check));
        body.Children.Add(Line());
        var heading = Row(7);
        heading.Children.Add(Glyph(Symbol.Link));
        heading.Children.Add(Label("从其他应用编辑 DogSC",15,Ink,true));
        body.Children.Add(heading);
        var access = new ToggleSwitch { OnContent = "", OffContent = "", IsOn = _activeProject != null, MinWidth = 42 };
        AutomationProperties.SetName(access, "允许本机客户端访问当前工程");
        access.Toggled += (_, _) =>
        {
            if (access.IsOn == (_activeProject != null)) return;
            try { ShareActiveProject(access.IsOn); }
            catch (Exception ex) { Explain(ex.Message,true); access.IsOn = _activeProject != null; }
        };
        body.Children.Add(Pair(Detail("允许访问当前工程", "本机客户端可读取时间线和字幕、提交建议。关闭工程即停止共享。"), access));
        foreach (var client in Enum.GetValues<AssistantClient>())
        {
            var name = client switch { AssistantClient.Claude => "Claude Code",
                AssistantClient.Antigravity => "Antigravity CLI", _ => client.ToString() };
            var supportsSkill = clients.SupportsSkill(client);
            var connected = false;
            var info = Detail(name, "");
            var button = Plain("", "管理 " + name + " 的 DogSC 连接", () => { });
            var install = Plain("补装技能", "为 " + name + " 补装 DogSC 技能", () => { }, true);
            var controls = Row(4);
            controls.Children.Add(install);
            controls.Children.Add(button);
            void Render()
            {
                connected = clients.IsConnected(client);
                var needsSkill = connected && supportsSkill && !clients.HasSkill(client);
                ((TextBlock)info.Children[1]).Text = !connected ? "连接后可从该应用提交剪辑建议" :
                    needsSkill ? "✓ 已连接 · 配套技能不完整" :
                    supportsSkill ? "✓ 已连接 · 已添加 DogSC 工具和技能" : "✓ 已连接 · DogSC 工具自带使用说明";
                install.Visibility = needsSkill ? Visibility.Visible : Visibility.Collapsed;
                button.Content = Label(connected ? "移除" : "连接", 12, connected ? Muted : Ink, true);
                AutomationProperties.SetName(button, (connected ? "移除 " : "连接 ") + name);
            }
            Render();
            var confirm = new Flyout();
            var question = Hint("");
            var yes = Plain("确认", "确认操作", () => { }, true);
            confirm.Content = new StackPanel { Width = 246, Spacing = 10, Children = { question,yes } };
            var repairing = false;
            install.Click += (_, _) =>
            {
                if (changing) return;
                repairing = true;
                question.Text = $"为 {name} 补装 DogSC 技能？当前工程的共享状态保持不变。";
                AutomationProperties.SetName(yes, "确认补装 " + name + " 的 DogSC 技能");
                confirm.ShowAt(install);
            };
            button.Click += (_, _) =>
            {
                if (changing) return;
                repairing = false;
                if (connected)
                {
                    question.Text = $"从 {name} 移除 DogSC MCP 服务，并停止向所有本机客户端共享当前工程？" +
                        (supportsSkill ? "\n将一并移除配套技能，保留你修改过的文件。" : "");
                }
                else
                {
                    var skill = supportsSkill ? "安装配套技能，" : "";
                    question.Text = $"在 {name} 的用户配置中注册 DogSC MCP 服务，{skill}并向本机客户端共享当前工程？" +
                        (supportsSkill ? "" : "\nOpenCode 使用工具自带的说明，无需安装技能。") +
                        (client == AssistantClient.Antigravity ? "\n连接期间，DogSC 内置的 Antigravity 助手（agy）不可用。" : "");
                }
                AutomationProperties.SetName(yes, (connected ? "确认移除 " : "确认连接 ") + name);
                confirm.ShowAt(button);
            };
            yes.Click += async (_, _) =>
            {
                if (changing || _disposed) return;
                changing = true;
                confirm.Hide();
                body.IsHitTestVisible = false;
                var previouslyShared = _activeProject != null;
                var connecting = !connected;
                try
                {
                    if (repairing)
                    {
                        if (!clients.IsConnected(client)) throw new IOException("连接已失效，请重新连接。");
                        await clients.SetConnectedAsync(client, true, stop);
                        Explain($"已为 {name} 补装 DogSC 技能。");
                    }
                    else
                    {
                        if (connecting) ShareActiveProject(true);
                        await clients.SetConnectedAsync(client, connecting, stop);
                        if (!connecting) ShareActiveProject(false);
                        Explain(connecting ? $"已连接 {name}，请在该应用中重新加载 MCP。" : $"已移除 {name} 并停止本次共享。");
                    }
                }
                catch (Exception ex)
                {
                    if (!repairing && connecting && !previouslyShared) ShareActiveProject(false);
                    Explain(ex.Message,true);
                }
                finally
                {
                    Render();
                    access.IsOn = _activeProject != null;
                    body.IsHitTestVisible = true;
                    changing = false;
                }
            };
            body.Children.Add(Pair(info,controls));
        }
        body.Children.Add(Detail("其他 MCP 客户端","在 Cursor 等应用中添加以下配置。使用时请打开 DogSC 并允许访问当前工程。"));
        var copy = Row(8);
        copy.HorizontalAlignment = HorizontalAlignment.Right;
        void CopyConfig(bool instructions)
        {
            try
            {
                CopyConnectionInstructions(instructions);
                Explain(instructions ? "已复制接入说明。" : "已复制 MCP 配置。");
            }
            catch (Exception ex) { Explain(ex.Message,true); }
        }
        copy.Children.Add(Plain("复制 MCP 配置", "复制长期 MCP 配置", () => CopyConfig(false)));
        copy.Children.Add(Plain("复制接入说明", "复制接入说明", () => CopyConfig(true)));
        body.Children.Add(copy);
        await AskAsync(dialog);
        life.Cancel();
    }
}
