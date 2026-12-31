# DogSC for Windows 1.1.0

Windows 版支持录屏与摄像头、多素材剪辑、背景、光标、隐私遮挡、画中画、3D 运镜和 MP4 导出。1.0 提供浅色与深色剪辑台、标题和步骤卡片、双语字幕、动效、背景音乐、按键提示、30/60 fps 输出和按当前用户安装。[查看使用说明](使用说明.md)或[验证记录](验证记录.md)。

本目录基于 [DogSC v0.4.3](https://github.com/laogou717/dogsc/tree/f57b46968b81fbf4bed287fe6e5ee68eb65639bc) 的交互和剪辑规则独立实现。macOS 源码和发布记录请参阅上游仓库。请保留原项目的 [MIT 许可](../LICENSE)和作者署名。

## 构建便携包

准备 Windows 11 x64、PowerShell 7.2 或更新版本、.NET 10 SDK，以及带 libx264、AAC、perspective 的 Windows x64 FFmpeg 7+。首轮验证使用 SDK 10.0.405、Windows App SDK 1.8 与 Gyan FFmpeg 9.0.2。首次构建需要访问 NuGet。

在仓库根目录运行以下命令。脚本优先使用 `.tools\dotnet\dotnet.exe`，也能使用 PATH 中的 dotnet。

```powershell
pwsh -File .\windows\publish.ps1
pwsh -File .\windows\build-installer.ps1
```

脚本从 PATH 寻找 ffmpeg.exe。也可以用 `-FFmpegPath` 指定二进制，搭配 `-FFmpegLicense` 指定其发行版附带的许可证。使用 `-NoZip` 可以只生成可执行目录。

- 主程序位于 `dist\DogSC\DogSC.exe`。
- 便携包位于 `dist\DogSC-v1.1.0-windows-x64.zip`，同目录含 SHA-256 校验文件。
- 发布脚本调用 `windows/setup-speech.ps1` 下载并校验固定版本的 whisper.cpp CPU 程序、Whisper Base 多语模型和许可。复用 `.tools/speech04`，开发机也可单独运行该脚本并用 `-CopyTo` 指定目标 speech 目录。便携版解压后无需联网下载模型。
- Windows App SDK 的原生文件、XAML 资源和 FFmpeg 必须与主程序一起分发。构建时会检查关键依赖。为便于回滚，重复打包会把旧的程序目录放在 `.tools\previous-build-*`。工程另存于用户指定的目录。
- 若机器缺少 VC++ 运行库，请参阅[使用说明](使用说明.md)。本地发布脚本不配置代码签名，也不会上传文件。

安装程序为 `dist\DogSC-v1.1.0-windows-x64-setup.exe`。在 dist 中放入 v1.0.1 安装程序及其 .sha256 校验文件，并生成 v1.1.0 便携包。用 `pwsh -File .\windows\build-installer.ps1 -Test -PreviousVersion 1.0.1` 在隔离目录检查自选路径、保留安装位置、更换目录、回滚与卸载。构建器通过 .NET SDK 的 Roslyn 编译本机 .NET Framework 4.x 引导程序。

### 本机助手与外部客户端

`AssistantCli` 在打开助手时检测本机工具，预览模式通过标准输入传递指令及时间线。直接剪辑时，Codex 和 Claude Code 通过独立的临时 MCP 会话读取当前时间线、提交本轮修改。Codex 截图会去除文件名并重新编码，临时工作目录在请求结束时清理。提供商保管自己的登录状态。

`AssistantConnections` 管理用户级注册和配套技能。明确开启共享后，`DogSC.Mcp.exe --active` 通过当前用户的内存映射定位会话。连接配置不保存会话码。一次性会话配置仍可使用。参见[Mac 原版与 Windows 的两种接入方式](AI助手对照.md)。

运行 `dotnet run --project windows/CoreTests -c Release -- --assistant` 可单独测试助手。设环境变量 `DOGSC_TEST_MCP` 为本机 DogSC.Mcp.exe 的完整路径可测试两种 MCP 连接及撤销访问。使用 `--detect-assistants` 可检查安装和登录。另有 `--live-codex-once` 会发送一次含虚构字幕的真实请求并消耗账号额度，常规测试不会运行它。

## 代码结构

| 目录 | 责任 |
| --- | --- |
| DogSC | C# 与 WinUI 3 的录制窗口、悬浮条、选区、工程目录和剪辑台。系统 MediaPlayerElement 预览原片，按统一的取景参数变换画面。 |
| Capture | ScreenRecorderLib 的 Windows Graphics Capture 接口与 Media Foundation 录制。系统声和麦克风可独立开关，双源时另存可用的独立音轨。 |
| Core | 保存和校验工程，换算原片和成片时间，生成镜头，剪辑、撤销、重做和 FFmpeg 导出。 |
| Mcp | 独立的 stdio MCP 程序。通过本机命名管道向当前明确开启 MCP 的工程读取时间线或提交待确认修改。 |
| Tests、Capture/SmokeTest、CoreTests | 自有窗口实录、音频分轨、封装、工程与逐帧回归测试。 |

**录制稳定性。** 采集使用 Windows 图形接口。默认软件 H.264 编码，目标 30 fps。录制时写分片 MP4，正常停止后用 FFmpeg 无损整理容器。这样做是为了解决验证机上硬件编码器在长录中途报错的问题。

**时间线。** 每个片段以原片秒数标记起点和终点，保留左端、排除右端。鼠标点和手动焦点也以原片时间保存，坐标相对于捕获区域。删段或变速后重新换算时间，预览和导出共用取景计算。默认镜头倍率 1.6，过渡 0.7 秒。点击录制控制条和录制窗口外的其他窗口不会生成镜头。

**本地工程。** 版本 5 的 `Sources` 按同目录文件名索引原片。剪辑、点击、手动焦点通过 `SourceIndex` 区分来源。定格用 `FreezeDuration` 和 `FrozenView` 保存时长与取景。每个素材的 `Visuals` 保存外观与遮挡，`Overlay` 记录独立视频和起点偏移。导入工程时复制原片与画中画，再一次性追加编辑记录。动效与按键提示存于 `Edit.Titles`，音量、片头偏移与淡入淡出存于 `Edit.Mix`。保存时先写临时文件再替换。导出成功后才替换目标，检测所有原片、画中画及撤销和重做历史中的文件别名。Windows 工程独立于 Mac 工程。

**字幕。** `Edit.Captions` 保存剪辑后时间线上的半开区间、原文和译文，`Edit.CaptionStyle` 保存全片样式。识别时按原速提取保留区间的 16 kHz 单声道音频，跳过定格与静音片段。单次最长 15 分钟，再将时间映射到剪辑结果。双语模式第二遍生成英文，按时间重叠匹配原文。`CaptionPainter` 在画中画后绘制字幕，预览与导出共用。没有可见字幕和画面效果的片段沿用纯 FFmpeg 路径。

**智能剪辑。** `AssistantSnapshot` 仅提供时间线、字幕和剪辑参数。可选模型使用非流式 Chat Completions 接口，密钥保留在编辑器内存中。MCP 客户端通过 `DOGSC_MCP_SESSION` 选择工程，先调用 `dogsc_timeline`，再携带最新的 `revision` 调用 `dogsc_propose_edit`。两者只生成建议。应用前校验当前编辑版本、剪切范围和字幕，整批修改只产生一条撤销记录。

**摄像头与合成。** 摄像头采用 Windows MediaCapture，以选中的设备 ID 初始化。双录时摄像头无声，主片承载音频。打开画面效果后，预览和导出共用 `FrameCompositor` 与 SkiaSharp。先在原片时钟和坐标中遮挡、画指针，再按镜头缩放、透视投影，最后叠加画中画。预览由原生播放器提供时钟与声音，通过 FFmpeg 解码缩小的画面，编辑时最多保留一项待处理预览。导出按需解码原片和画中画，经 BGRA 管道传给编码器。没有画面效果的片段走原有 FFmpeg 滤镜路径。

**预览和导出。** 原生播放器预先打开下一份素材。定格和 2 倍以上的预览由单调时钟驱动。导出按成片顺序逐段编码，累积时间取整到 30 fps，再无损拼接视频，最后将 PCM 转成 AAC。变速音频逐级使用至多 2 倍的 atempo。镜头只作用在原片内部，最后按项目画幅等比例缩放并填黑。

## 复测

在仓库根目录运行。若使用项目内的 SDK，先执行 `$env:PATH = (Resolve-Path .\.tools\dotnet).Path + ';' + $env:PATH`。

```powershell
$ff = (Resolve-Path .\dist\DogSC\ffmpeg.exe).Path
$env:DOGSC_FFMPEG = $ff
dotnet run --project windows/CoreTests -c Release -- $ff
# 可选集成验证依赖已发布程序、Windows SAPI 的 Huihui 和 Zira 声音
$env:DOGSC_TEST_MCP = (Resolve-Path .\dist\DogSC\mcp\DogSC.Mcp.exe).Path
dotnet run --project windows/CoreTests -c Release -- $ff --speech (Resolve-Path .\dist\DogSC\speech).Path
dotnet run --project windows/CoreTests -c Release -- $ff --sync
dotnet run --project windows/Capture/SmokeTest -c Release -- --audio $ff
dotnet run --project windows/Capture/SmokeTest -c Release -- --crop $ff
dotnet run --project windows/Tests -c Release -- 20 --pause
dotnet run --project windows/Tests -c Release -- 20 --pause --visuals
dotnet run --project windows/Tests -c Release -- 1800
```

核心测试使用程序生成的画面、提示音和本机模拟的模型服务。可选语音测试将合成语音直接写入 WAV，走真实本机识别流程。`--crop` 在录制开始前把显示源替换为双色测试窗口，检查裁剪后的像素位置。最后三条只录制测试程序自己的 1920 × 1080 窗口，不开启系统声和麦克风，结果写入 `windows\test-output`。实录期间需要活动的 Windows 桌面，请勿锁屏或休眠。20 秒测试用固定的 A、B、C 点击时刻验证删段，长测记录时钟和内存。

**检查视频里的时钟。** 长测画面下方的 24 个黑白格记录每帧显示的毫秒数。以下命令会完整解码并对比画面时钟与播放时间。压力测试每 90 次采集故意停顿 200 毫秒，静止测试则让窗口中途静止 200 秒。

```powershell
$take = Get-ChildItem .\windows\test-output -Directory -Filter 'capture-1800-*' |
    Sort-Object Name -Descending | Select-Object -First 1
dotnet run --project windows/Tests -c Release -- --check-clock "$($take.FullName)\video.mp4" 1800
dotnet run --project windows/Capture/SmokeTest -c Release -- --clock windows/test-output/pressure 180 200
dotnet run --project windows/Tests -c Release -- --check-stress windows/test-output/pressure/video.mp4 180
dotnet run --project windows/Capture/SmokeTest -c Release -- --clock windows/test-output/idle 225 0 --idle
```

## 界面验证

- `node windows/Tools/CompareFrames.cjs <参考素材目录> <报告目录>` 完整解码五段官网视频，输入目录包含 `dogsc-tour.mp4`、`tour-web.mp4`、`ai-inspection.mp4`、`raw.mp4`、`dogsc.mp4`。可选放入两张原图 editor.png 和 motion.png。
- `node windows/Tools/CompareEditor.cjs <字幕窗口截图> <动效窗口截图> 9,0,9,9` 比对当前仓库 `docs/images` 下的 Mac 原图，最后四个数是本次实测 Windows 左、上、右、下非客户区像素。更换设备时按实际窗口边缘设置。工具需要 Node、ffprobe 和 ffmpeg。

## 第三方组件

本软件使用了 [MiSans 字体](https://hyperos.mi.com/font/zh/download/)。中文采用未改动的 Regular 和 Semibold，英文和数字优先 [Inter 4.1](https://github.com/rsms/inter/releases/tag/v4.1)。两份许可随软件保存在 `Fonts`。请保留字库原文件与声明，MiSans 不单独分发。图标沿用 Windows 图标字体。

离线语音使用 [whisper.cpp b5907](https://github.com/ggml-org/whisper.cpp/releases/tag/b5907) 和 [OpenAI Whisper](https://github.com/openai/whisper) 多语 Base 模型。便携版的 `speech` 目录中包含对应许可与来源记录。

[ScreenRecorderLib](https://github.com/sskodje/ScreenRecorderLib) 提供录制接口。[Windows App SDK](https://github.com/microsoft/WindowsAppSDK) 与 [.NET](https://github.com/dotnet/runtime) 提供桌面和运行环境。FFmpeg 作为独立进程运行。本机便携包采用 [Gyan 构建](https://www.gyan.dev/ffmpeg/builds/)的 GPL v3 版本，构建参数、源代码链接和第三方许可随包放在 `licenses`。
