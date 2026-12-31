# DogSC 的两种 AI 接入方式

以作者的[介绍视频](https://www.youtube.com/watch?v=_uCR5NpOhwQ)和 [Mac v0.4.3 源码](https://github.com/laogou717/dogsc/tree/f57b46968b81fbf4bed287fe6e5ee68eb65639bc)为参照。Windows 对照版本为 v1.1.0。

| 在哪里输入要求 | 先做什么 | 如何修改工程 |
| --- | --- | --- |
| [03:44 在 DogSC 里](https://www.youtube.com/watch?v=_uCR5NpOhwQ&t=224s) | 在电脑上登录相应工具，在助手底部选择工具和模型 | 默认先预览。Codex、Claude Code 可通过「＋ → 本轮直接剪辑」授权一次自动应用 |
| [04:03 在其他应用里](https://www.youtube.com/watch?v=_uCR5NpOhwQ&t=243s) | 从「助手 → … → AI 助手设置」连接客户端，允许共享当前工程 | 外部应用读取时间线、提交建议，用户回到 DogSC 确认 |

**已登录**表示本机助手有可用的登录状态。**已连接**表示外部应用已登记 DogSC 的工具。**允许访问当前工程**决定外部应用现在能否读取这个工程。只在 DogSC 内使用助手时，不用打开外部连接。

## 03:44　DogSC 调用本机助手

1. [Mac 的模型选择器](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCApp/Agent/EditorAIInspector.swift#L1581-L1661)显示工具、模型、思考强度和登录状态。选择会影响本轮命令所带的模型及推理参数。
2. [工具与账号探测](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCApp/Agent/AgentChat.swift#L530-L630)通过本机命令完成。Codex 用 `login status` 和 `debug models`，Claude Code 用 `auth status`。原版第三个选项的[内部标识](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCApp/Agent/AgentChat.swift#L16-L38)是 `gemini`，实际运行 `agy`，即 Antigravity CLI。Windows 将独立的 Gemini CLI 也列为可选工具。「已登录」不表示剩余额度，计费取决于实际工具和账号。
3. [开始一轮对话](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCApp/Agent/AgentChat.swift#L1052-L1116)时，Mac 取当前工程会话、对话历史和剪辑说明，开启一次撤销批次，再分发到 [Codex](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCApp/Agent/AgentChat.swift#L1499-L1528)、[Claude](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCApp/Agent/AgentChat.swift#L1638-L1665) 或 [Antigravity](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCApp/Agent/AgentChat.swift#L1775-L1819)。每个工具有自己的参数和会话管理。
4. [工程服务](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCApp/Agent/AgentBridgeServer.swift#L608-L628)校验会话。[撤销批次](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCApp/Agent/AgentBridgeServer.swift#L194-L243)保留修改前后的状态。这样可在 [08:52](https://www.youtube.com/watch?v=_uCR5NpOhwQ&t=532s) 显示「本轮修改已应用」和「撤销本轮」，并保护用户之后手动做的修改。

Windows 的[工具检测](Core/AssistantCliDiscovery.cs)与[模型选择](DogSC/EditorAssistantPicker.cs)复用本机安装和登录。默认预览模式通过[命令行适配](Core/AssistantCli.cs)提交要求、字幕、片段和标记时间点。直接剪辑模式则由[本轮工具](Core/AssistantEditTurn.cs)建立独立的当前用户命名管道，CLI 只得到用来读时间线和提交本轮修改的两个 MCP 工具。MCP 是让应用向助手提供工具的一种协议。

本轮最多接收一组剪切和字幕修改。助手正常完成后，[编辑器](DogSC/EditorAssistant.cs)检查工程是否仍与发送时一致，再把这组修改作为一个操作应用。取消、失败或版本不符会放弃本轮修改。预览从第一处修改前约一秒开始，整轮撤销要求当前工程仍与本轮完成时一致。下一轮默认恢复预览确认。

## 04:03　其他应用连接 DogSC

Mac 的[外部连接页面](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCApp/Agent/AppSettingsAIPage.swift#L282-L307)和模型选择器独立。[连接管理](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCApp/Agent/AgentIntegrations.swift#L220-L302)把 MCP 程序登记到指定工具，并在支持的客户端安装 `dogsc-editor` 技能。技能告诉外部助手该如何使用 DogSC 的工具。

| 外部客户端 | 注册位置或命令 | Windows 配套说明 |
| --- | --- | --- |
| Claude Code | `claude mcp add --scope user` | `~/.claude/skills/dogsc-editor/SKILL.md` |
| Codex | `codex mcp add` | 默认 `~/.codex/skills/dogsc-editor/SKILL.md`，尊重 `CODEX_HOME` |
| Antigravity CLI | `~/.gemini/config/mcp_config.json` | `~/.gemini/antigravity-cli/skills/dogsc-editor/SKILL.md` |
| OpenCode | `~/.config/opencode/opencode.json` 或已有的 JSONC 配置 | 通过 MCP 初始化提供操作说明 |

Windows 通过[连接管理](Core/AssistantConnections.cs)注册一个稳定的本机启动程序，工程临时会话不写进长期配置。用户确认连接才会修改客户端配置。缺少[配套技能](Core/AssistantClientSkill.cs)时可以补装，移除时会保留用户修改过的技能文件。用户移除任一连接时，本次工程共享一起停止。

Windows 的[工具服务](Mcp/Program.cs)支持 `dogsc_timeline` 和 `dogsc_propose_edit`。后者带上上次读取的版本号，交由[编辑器连接](Core/AssistantBridge.cs)检查。外部客户端提交的建议始终要在 DogSC 里确认。Antigravity CLI 有全局 MCP、钩子或插件时，不作为内置助手使用。移除连接后，空的服务列表不再阻止内置助手。

## 仍需对齐的原版操作

- [03:16](https://www.youtube.com/watch?v=_uCR5NpOhwQ&t=196s) 按范围做标记、填写备注，并交给助手生成包装。Windows 当前传递标记时间点。
- [08:35](https://www.youtube.com/watch?v=_uCR5NpOhwQ&t=515s) 处理口播音频并分步显示工具执行记录。Windows 当前主要基于字幕和时间线做剪辑。
- [08:46](https://www.youtube.com/watch?v=_uCR5NpOhwQ&t=526s) 追加要求、排队发送或打断后接续。Windows 可取消正在运行的请求。
- [原版工具目录](https://github.com/laogou717/dogsc/blob/f57b46968b81fbf4bed287fe6e5ee68eb65639bc/Sources/DogSCAgentProtocol/AgentToolCatalog.swift)还覆盖运镜、画面样式和更多素材操作。Windows 直接剪辑目前覆盖剪切与字幕。标题使用编辑器模板，配乐从本机选择音频。

## 如何验证

见[验证记录](验证记录.md)。实际调用过一次 Codex，使用两句虚构字幕验证预览、应用和撤销。直接剪辑用模拟 CLI 驱动实际 Windows MCP 程序，外部配置和技能在隔离目录中测试。未在真实客户端里自动注册或升级。
