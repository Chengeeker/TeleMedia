# TeleMedia

Windows x64 Telegram media helper: bulk upload captions, local-client automation, video compression and lossless splitting.

## Quick start
- Build once with .NET 8 SDK: powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish.ps1
- Double-click **TeleMedia.exe** in the project root. The publish/ folder contains the actual app and dependencies; keep them together.
- FFmpeg and FFprobe must be on PATH for video processing. NVIDIA GPU encoding requires compatible drivers and hardware.
- Local client mode uses the already logged-in AyuGram / Telegram Desktop window. No API credentials are required in this mode.
- Codex: open the repository root as a local project. AGENTS.md documents the build workflow.
- User videos, processed output, local records, credentials and generated executables are excluded from Git.

# 视频处理模块 · v0.3.0 Preview

- 上传队列自动识别超过 2,000,000,000 字节的文件，暂不发送；点击“处理超限视频”进入处理页面。
- 默认目标 1.9 GB（十进制），可调整 0.01—1.99 GB。输出默认 D:\App\TeleMedia\Processed，每次任务独立文件夹。
- H.265 / H.264 CPU 双遍、H.265 / H.264 / AV1 NVIDIA NVENC、按关键帧无损分割；处理过程不联网。
- 压缩保持原分辨率、帧率（容差验证）、位深，原音轨及字幕使用流复制。文件体积按目标控制，超限自动降低码率，最多三次；无法达到目标则失败，不将超限文件加入上传队列。
- HDR、特殊附加流、多视频流等不兼容的输入会拒绝不安全的压缩，建议无损分割或专业工具。部分特殊容器/字幕格式也可能处理失败。
- 分割不重新编码，按关键帧尝试分段，检查各段大小、编码、像素格式和总时长；局部码率过高或关键帧间隔过长可能无法按目标分割。
- 完成后可加入上传队列，默认只替换原来的上传任务，保留所有源文件。结果可以直接播放对比；不提供客观质量评分或无损保证（重编码为有损）。
- 支持进度、速度、当前阶段、估计剩余时间和取消；取消时仅清理本次尚未完成的处理目录。
- 实测：RTX 5070 上全部五种编码器及分割通过合成 12 秒视频验证；分割后的音视频包哈希与原始包完全一致。未实际处理用户的 2.5 GB 文件或发送 Telegram 消息。

# TeleMedia · 本地模式更新 v0.2.0-preview
默认使用已登录的 AyuGram / Telegram Desktop 窗口，无需 API 凭据或重新登录；旧 TDLib 模式保留。
1. 在客户端进入目标聊天，确保没有草稿或发送预览。
2. 在 TeleMedia 的批量上传页填写固定的目标聊天标记（仅用于本地去重），导入视频。
3. 默认按原始文件发送以避免压缩；取消该选项可尝试客户端的视频消息模式。
4. 点击开始上传并确认，运行中不要切换聊天、窗口或操作鼠标键盘。
5. 实际上传结束后选中相应任务，点击确认选中项已上传。仅记录成功；本地模式不会自动删除文件。
本地模式不读取任何 Telegram 会话密钥，不会将文件交给外部服务。窗口前台及控件检查不代表服务器确认。当前只在 AyuGram 上以临时视频测试了导入、中文说明、原始文件选项和取消预览，未发送消息。精确进度、历史批量编辑及可靠自动删除仍需要独立 API 模式。
以下为此前 API 模式说明：
# TeleMedia · Telegram 媒体助手

Windows x64 / .NET 8 WPF / TDLib / SQLite / FFprobe，开发预览版 v0.1.0。

## 运行
- 从 publish 目录打开 TeleMedia.exe；或 dotnet run。
- 账号设置：在 https://my.telegram.org/apps 创建自己的 API ID 与 API Hash，填入后点击连接，再点二维码登录。手机 Telegram → 设置 → 设备 → 连接桌面设备。
- 登录后本应用使用独立 TDLib 会话。不会读取、复制或修改 Telegram Desktop 的 tdata。凭据、数据库加密密钥使用 Windows DPAPI，本地数据在 %LOCALAPPDATA%\TeleMedia。
- FFprobe 需位于 PATH；无 FFprobe 时可使用文件方式发送，但无法读取元数据。本机已经安装。

## 功能
- 拖拽视频和文件夹，递归扫描，默认文件名去扩展名，可选内嵌标题。
- 每条视频独立发送；兼容 H.264 MP4 使用视频消息，其他以文档发送。没有转码或压缩步骤。
- 上传队列持久化；每个目标聊天内按 SHA-256 去重。历史未知状态不盲目重发。
- TDLib 发送进度、速度；明确失败且允许重试时调用 resendMessages，遵守 retry_after。
- 历史消息扫描、选中后批量补空说明，支持撤销本次修改。
- 自动清理默认关闭。启用后需明确确认，只有远端发送确认、消息大小和标题核验、本地哈希不变才移入回收站；不永久删除。

## 尚待验证/改进
- 需要使用用户本人账号及专门测试频道验证完整上传、下载哈希一致性、限流、历史编辑和会话恢复。当前未做实际发送/删除测试。
- 当前只列主聊天列表前 100 项，未实现话题和归档聊天选择、代理 UI、上传中取消或字节级断点续传。
- 重启后未知状态保守阻止重复发送，需要人工核查；未实现自动远端对账。
- 删除前未下载远端文件做完整 SHA-256 校验；不要将 Telegram 当作重要文件的唯一备份。
- 历史修改记录仅在本次进程有效。
