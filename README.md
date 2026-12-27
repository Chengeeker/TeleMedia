<div align="center">

# TeleMedia

**面向 Telegram 的 Windows 批量视频上传与媒体处理工具**

自动生成视频标题 · 批量发送 · 智能压缩 · 无损分割

[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D4?logo=windows)](https://github.com/Chengeeker/TeleMedia)
[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/github/license/Chengeeker/TeleMedia)](LICENSE)
[![Status](https://img.shields.io/badge/Status-Preview-orange)](https://github.com/Chengeeker/TeleMedia)

[功能特性](#功能特性) · [快速开始](#快速开始) · [视频处理](#视频处理) · [从源码构建](#从源码构建)

</div>

---

## 项目简介

TeleMedia 是一款面向 Telegram 视频收藏和批量归档场景的桌面工具。

当大量视频上传到 Telegram 时，逐个填写标题、处理超出文件大小限制的视频以及管理上传任务，往往需要重复进行许多操作。TeleMedia 将这些步骤整合到一个 Windows 客户端中，让视频整理、体积优化与发送形成连续的工作流。

默认通过已经登录的 Telegram Desktop 或 AyuGram 客户端发送文件，无需额外申请 Telegram API 凭据。视频压缩与分割均在本地完成，不依赖云端转码服务。

## 功能特性

### 批量上传

- 拖拽导入多个视频或文件夹，支持递归扫描。
- 自动以文件名生成视频标题，去除扩展名，可优先使用视频内嵌标题。
- 支持手动编辑标题，每个视频独立发送。
- 支持原始文件发送方式，避免客户端主动压缩。
- 支持任务队列持久化、暂停后续发送、批量移除与清空。
- 基于 SHA-256 和目标聊天标记维护本地发送记录，降低重复上传风险。
- 自动识别超过普通账号上传限制的视频，并引导至视频处理页面。

### 视频处理

- 自定义目标文件体积，默认 **1.9 GB**。
- H.264、H.265 和 AV1 编码，支持 NVIDIA NVENC 硬件加速。
- CPU 双遍编码，兼顾画质与目标体积控制。
- 保持原始分辨率与帧率，优先复制原始音轨。
- 按关键帧无损分割，不重新编码音视频。
- 显示处理进度、编码速度与预计剩余时间，支持取消。
- 自动校验输出大小，压缩超限时降低码率重试。
- 处理结果可直接加入上传队列，默认保留原始文件。

### 独立 API 模式

除了默认的本地客户端模式，TeleMedia 还保留基于 TDLib 的独立账号模式，用于更深入的 Telegram 集成，包括历史视频标题整理、服务器发送状态与上传进度获取。

该模式目前处于开发预览阶段，需要自行申请 API ID 与 API Hash。部分功能尚未完成真实账号联调。

## 快速开始

### 系统要求

| 项目 | 要求 |
| --- | --- |
| 操作系统 | Windows 10 / 11 x64 |
| Telegram 客户端 | 已登录的 AyuGram 或 Telegram Desktop（本地模式） |
| 视频处理 | FFmpeg、FFprobe，需加入 PATH |
| 硬件加速 | 支持相应 NVENC 编码格式的 NVIDIA 显卡及驱动（可选） |
| 开发环境 | .NET 8 SDK，仅从源码构建时需要 |

当前项目处于预览阶段，尚未发布独立安装包。可以按照下方构建说明生成可运行程序。

### 批量发送视频

1. 打开 Telegram 客户端，进入准备发送视频的目标聊天。
2. 启动 TeleMedia，保持默认的「本地客户端模式」。
3. 填写固定的目标聊天标记，用于区分本地去重记录。
4. 拖入视频文件或文件夹，检查自动生成的标题。
5. 选择发送方式，点击「开始上传」。
6. 发送后在 Telegram 客户端确认实际上传结果，并在 TeleMedia 中确认相应任务。

> [!IMPORTANT]
> 本地模式使用 Windows 界面自动化，需要 Telegram 客户端处于前台。发送过程中请勿切换聊天、操作鼠标键盘或使用剪贴板。任务标记不是 Telegram 聊天 ID，请始终为同一个目标使用相同标记。

## 视频处理

在「视频压缩 / 无损分割」页面，可以独立处理视频，也可以从上传队列直接导入超限文件。

| 处理方式 | 编码器 | 特点 |
| --- | --- | --- |
| H.265 · CPU 双遍 | libx265 | 画质优先，适合重要视频 |
| H.265 · NVIDIA GPU | HEVC NVENC | 兼顾速度与画质 |
| AV1 · NVIDIA GPU | AV1 NVENC | 高压缩效率，需考虑播放兼容性 |
| H.264 · CPU 双遍 | libx264 | 优先考虑播放兼容性 |
| H.264 · NVIDIA GPU | H.264 NVENC | 快速编码，兼容性较好 |
| 无损分割 | FFmpeg Stream Copy | 不重新编码，保留原始音视频流 |

### 如何选择

假设一个 2.5 GB 的视频需要通过普通 Telegram 账号上传：

- 希望保留为一个视频：选择 H.265 压缩，目标设置为 1.9 GB。
- 对画质有更高要求：选择 CPU 双遍编码。
- 不接受重新编码造成的画质损失：选择无损分割。

压缩模式按目标大小计算视频码率，并检查实际输出体积；超过目标时会自动调整码率重新尝试。目标大小是上限，而非保证精确达到的文件大小。

> [!NOTE]
> 重新编码属于有损压缩，不保证与原视频画质完全一致。无损分割不会重新编码，但受关键帧分布影响，分段长度和大小可能不均匀。部分 HDR、特殊色度格式、多视频流及附加流会受到保护性限制，以避免静默丢失媒体信息。

## 两种上传模式

| 功能 | 本地客户端模式 | TDLib API 模式（预览） |
| --- | --- | --- |
| 使用现有客户端登录状态 | 支持 | 独立会话 |
| 需要 API 凭据 | 否 | 是 |
| 批量发送与标题生成 | 支持 | 已实现，待联调 |
| 独立后台发送 | 不支持 | 设计支持 |
| 服务器级上传状态 | 需手动确认 | 已实现，待联调 |
| 历史视频标题整理 | 暂不支持 | 已实现，待联调 |
| 上传成功后自动清理 | 暂不支持 | 实验性功能，默认关闭 |

## 从源码构建

### 1. 获取源码

```powershell
git clone https://github.com/Chengeeker/TeleMedia.git
cd TeleMedia
```

### 2. 构建与发布

安装 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)，然后运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish.ps1
```

脚本会生成 Windows x64 自包含应用及根目录启动器。构建完成后，双击根目录的 `TeleMedia.exe` 即可启动。

请保留 `publish/` 目录，它包含应用本体和运行依赖。视频处理需要另外安装 [FFmpeg](https://ffmpeg.org/download.html)，并确保在终端能够运行 `ffmpeg` 和 `ffprobe`。

### 3. 开发调试

```powershell
dotnet build TeleMedia.csproj -c Release
dotnet run --project TeleMedia.csproj
```

## 项目结构

```text
TeleMedia/
├── App.xaml.cs           # 应用启动及测试入口
├── MainWindow.xaml       # WPF 界面
├── MainWindow.xaml.cs    # 上传队列、账号及历史消息
├── MainWindow.Local.cs   # 本地客户端上传流程
├── MainWindow.Media.cs   # 视频处理任务管理
├── LocalClient.cs        # Windows 界面自动化
├── TdClient.cs           # TDLib 接口封装
├── VideoProcessor.cs     # FFmpeg 编码、分割及校验
├── scripts/              # 发布脚本与根目录启动器
├── AGENTS.md             # 项目开发约定
├── TeleMedia.csproj
└── LICENSE
```

## 数据与隐私

- 视频处理全部在本机执行，不向第三方转码服务上传文件。
- 本地模式不提取或复制 Telegram 客户端的授权密钥。
- 独立 API 模式的凭据与会话数据库加密密钥使用 Windows DPAPI 保护。
- 任务数据库和本地账号数据存放在 `%LOCALAPPDATA%/TeleMedia`。
- 正常发布模式下，视频处理结果默认输出至项目目录的 `Processed/`。
- 移除队列任务不会删除源文件或撤回已发送消息。
- 用户媒体、凭据、数据库及构建产物均不纳入 Git 版本管理。

## 已知限制

- 本地模式目前主要针对 AyuGram 进行实测，其他 Telegram Desktop 版本的界面自动化兼容性可能存在差异。
- 已提交给客户端的上传任务，需在客户端确认完成或取消；TeleMedia 无法保证服务器端状态。
- 本地去重仅覆盖本工具维护的发送记录，不能自动识别聊天中的全部历史文件。
- 尚未实现字节级断点续传、完整远端文件哈希校验或自动画质评分。
- 独立 API 模式的真实账号登录、上传、历史编辑及自动清理仍需完整联调。

## 参与开发

欢迎通过 [Issues](https://github.com/Chengeeker/TeleMedia/issues) 提交问题反馈与功能建议，也欢迎提交 Pull Request。

反馈视频处理问题时，建议附上编码格式、分辨率、帧率、文件大小与错误日志，无需上传私人视频或账号凭据。

## 技术栈

[C# / .NET 8](https://dotnet.microsoft.com/) · [WPF](https://github.com/dotnet/wpf) · [TDLib](https://github.com/tdlib/td) · [FFmpeg](https://ffmpeg.org/) · [SQLite](https://sqlite.org/)

## 开源协议

TeleMedia 基于 [MITNC-1.0 License](LICENSE) 开源。

本项目为独立的第三方工具，与 Telegram 官方无隶属关系。第三方依赖遵循各自的许可证。
