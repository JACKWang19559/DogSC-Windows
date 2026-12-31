# 版本记录

## DogSC Windows v1.1.0

### 剪辑台

- 最小化、最大化或还原、关闭移到右上角，采用 Windows 风格的常显图标。每个按钮占 54 × 48 个布局单位，整块可点。
- 左侧和时间线上的助手图标改为空心四角菱形。支持自选安装目录和跨盘升级。

### 在 DogSC 里使用助手

- 选择本机的 Codex、Claude Code、Antigravity CLI 或 Gemini CLI。底部可选模型和思考强度。沿用工具自己的登录和计费方式，发送请求后可能消耗额度。
- 默认先看剪切、字幕建议。使用 Codex 或 Claude Code 时，点「＋ → 本轮直接剪辑」，再发送。任务成功后一次应用，可预览或撤销本轮。
- 助手首页提供智能剪辑、双语字幕、片头标题动画和本地配乐。Codex 可以附一张截图。

### 从其他应用编辑 DogSC

- 进入「助手 → … → AI 助手设置」，确认后可为 Claude Code、Codex、Antigravity CLI 或 OpenCode 配置 MCP。前三款同时安装 Windows 专用的 dogsc-editor 技能，支持补装及移除。
- 共享当前工程后，外部应用可以读取时间线与字幕，提交的建议由你在 DogSC 中确认。其他客户端可复制 MCP 配置和接入说明。

适用于 Windows 11 x64。升级前请退出旧版本。真实账号测试使用一次 Codex 预览请求。直接剪辑使用模拟客户端与实际 MCP 程序验证。可用模型、思考强度和功能随工具和账号而异。

## DogSC Windows v1.0.1

安装时可以选择目录，已装好 v1.0.0 的用户也可以直接升级并换盘。

- 点「浏览」选择 `D:\应用`，安装器会填写 `D:\应用\DogSC`。选中的文件夹已叫 DogSC 时会直接使用。
- 也可以在「安装位置」输入完整路径，手动输入时不会再追加文件夹名。
- 升级时默认沿用原目录。更改后，开始菜单、桌面快捷方式和卸载入口会指向新位置。个人文件和录屏保留在原处。

适用于 Windows 11 x64。普通安装请下载 `DogSC-v1.0.1-windows-x64-setup.exe`，免安装使用请下载 `DogSC-v1.0.1-windows-x64.zip` 并完整解压。两个文件的校验值见 `SHA256SUMS.txt`。

[使用说明](https://github.com/JACKWang19559/DogSC-Windows/blob/v1.0.1/windows/使用说明.md) · [Mac 原项目](https://github.com/laogou717/dogsc)

安装程序未签名。升级前请先退出 DogSC。新目录需有写入权限，且不能包含其他文件。

## DogSC Windows v1.0.0

适用于 Windows 11 x64。安装版和便携版任选一个。

| 文件 | 用法 |
| --- | --- |
| `DogSC-v1.0.0-windows-x64-setup.exe` | 安装到当前用户，支持开始菜单、升级和卸载 |
| `DogSC-v1.0.0-windows-x64.zip` | 完整解压后打开 DogSC.exe，保留旁边的字体、语音模型和 FFmpeg |
| `SHA256SUMS.txt` | 校验上面两个下载文件 |

### 主要功能

- 录制屏幕、窗口、选区或摄像头，支持系统声、麦克风和录制标记。
- 使用时间线分割、重排、变速、定格，编辑运镜、光标、背景、画中画与隐私遮挡。
- 用本机语音识别生成字幕，校对双语字幕，编辑步骤卡片、手动按键提示和配乐。
- 支持 MP4 导出、软件编码和可用的硬件编码。界面内置 MiSans 和 Inter，常用文字已调大。

[使用说明](https://github.com/JACKWang19559/DogSC-Windows/blob/v1.0.0/windows/使用说明.md) · [验证记录](https://github.com/JACKWang19559/DogSC-Windows/blob/v1.0.0/windows/验证记录.md) · [Mac 原项目](https://github.com/laogou717/dogsc)

本版为独立 Windows 移植，工程与 Mac 版分开保存。安装程序未签名。4K60 导出已用短片验证，实机 4K60 录制未达目标帧率，建议优先选 1080p60 或 4K30。
