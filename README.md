# DogSC for Windows

在 Windows 11 上录制屏幕、剪掉多余片段、给操作步骤加字幕和动效，最后导出 MP4。

[下载安装版](https://github.com/JACKWang19559/DogSC-Windows/releases/download/v1.1.0/DogSC-v1.1.0-windows-x64-setup.exe) · [下载便携版](https://github.com/JACKWang19559/DogSC-Windows/releases/download/v1.1.0/DogSC-v1.1.0-windows-x64.zip) · [全部版本](https://github.com/JACKWang19559/DogSC-Windows/releases) · [使用说明](windows/使用说明.md)

![DogSC Windows v1.1.0 剪辑台，右上角为窗口控制按钮，下方是双语字幕预览和时间线](docs/images/editor-windows-v1.1.0.png)

## 开始录制

1. 选择适合你的版本。安装时可以直接输入完整目录，也可以点「浏览」选盘或文件夹。用便携版则完整解压后打开 `DogSC.exe`。
2. 在录制条选择屏幕、区域、窗口或摄像头。需要旁白时开启麦克风。
3. 停止录制后进入剪辑台。按空格预览，按 S 分割，选中多余片段后按 D 删除。
4. 在「字幕」里用本机语音识别生成字幕，双击字幕校对文字。按 Ctrl+S 保存工程，按 Ctrl+E 导出 MP4。

## 可以做什么

- 用鼠标点击和手动焦点控制镜头，调整光标、背景、圆角、画中画、3D 透视和隐私遮挡。
- 在一条时间线上组合多段视频，调整顺序、速度、定格和配乐。
- 在画面上编辑步骤卡片、标题和手动按键提示，导入或导出 SRT。
- 在「助手」里选择已登录的本机 AI 工具，预览剪切与字幕建议。也可通过 MCP 让其他客户端提交建议。
- 根据设备选择 30 或 60 fps 以及软件或硬件编码。本机短测推荐 1080p60 或 4K30。

![步骤卡片及动效编辑面板](docs/images/motion-windows.png)

## 本机 AI 助手

点左侧空心菱形打开助手，点输入框下方的模型名切换工具和思考强度。首次使用前，请在相应工具里完成登录。点齿轮可查看版本、检查更新和管理外部客户端。

默认先看建议。使用 Codex 或 Claude Code 时，选「＋ → 本轮直接剪辑」可在任务成功后自动应用一组剪切和字幕修改，再点「预览」或「撤销本轮」。从其他应用操作时，先在 AI 设置中连接，并在 DogSC 内确认建议。详见[两种接入方式与原版源码对照](windows/AI助手对照.md)。

![Windows 助手首页与模型选择菜单](docs/images/assistant-windows.png)

## 开发与验证

源码在 [windows](windows/) 下，使用 C#、.NET 10、WinUI 3 和 FFmpeg。详见[构建说明](windows/README.md)、[测试记录](windows/验证记录.md)和[版本说明](CHANGELOG.md)。

## 来源与许可

Windows 独立移植自神烦老狗的 [DogSC v0.4.3](https://github.com/laogou717/dogsc/tree/f57b46968b81fbf4bed287fe6e5ee68eb65639bc)，使用独立工程格式。感谢原作者提供 MIT 许可的代码、图标、设计和演示资料。[原版官网](https://laogou717.github.io/dogsc/) · [项目许可](LICENSE)

本软件使用了 [MiSans 字体](windows/DogSC/Fonts/MiSans-LICENSE.txt)和 [Inter 字体](windows/DogSC/Fonts/Inter-LICENSE.txt)。字体及第三方组件依各自许可分发。
