# 版本记录

## DogSC Windows v1.1.0

### AI 助手

- 点左侧空心菱形进入助手。首页显示当前工程时长、字幕、片段和标记。底部输入框固定不动，点模型名切换工具、模型和思考强度。
- 支持检测 Codex、Claude Code、Gemini CLI 和 Antigravity CLI。沿用本机工具的登录方式，点击发送才提交任务。Codex 可以随要求附一张截图。
- 提供智能剪辑、中英双语字幕、片头标题动画和本地配乐入口。剪切与字幕建议先预览，应用后可以一次撤销。
- 在「AI 设置」查看工具版本、检查更新，或为 Claude Code、Codex、Antigravity CLI、OpenCode 配置 DogSC MCP。其他客户端可复制配置和接入说明。共享当前工程需主动开启。

### 编辑器

- 最小化、最大化或还原、关闭移到标题栏最右侧，独立于导出与拖动区域。侧栏和时间线的助手图标统一改为原版空心菱形。
- 保留自选安装目录、跨盘升级和免安装版。

适用于 Windows 11 x64。已有版本请先退出 DogSC，直接运行安装包升级。使用本机助手会按所选工具的登录和计费配置消耗额度。模型、可用强度和功能随工具版本与账号而异。

[使用说明](https://github.com/JACKWang19559/DogSC-Windows/blob/v1.1.0/windows/使用说明.md) · [Mac 原项目](https://github.com/laogou717/dogsc)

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
