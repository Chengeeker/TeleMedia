# TeleMedia project guide

- Windows desktop application: C# / .NET 8 / WPF, TDLib, SQLite and FFmpeg/FFprobe.
- Build: `dotnet build TeleMedia.csproj -c Release`. Publish and refresh the root launcher: `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish.ps1`.
- User-facing entry point is root `TeleMedia.exe`; its executable dependencies stay in `publish/`. Rebuild the launcher and application together. Never commit generated binaries.
- Local client mode is the default. The current Windows UI automation integrates AyuGram / Telegram Desktop; do not copy existing session credentials or authentication keys. Never send real messages as a test without user authorization.
- Preserve queue persistence and local deduplication. Unknown send state must not trigger blind resends. Removing queue entries must not delete local files.
- Video processing uses FFmpeg and FFprobe from PATH; all processing stays local. Do not overwrite source media. Default target is 1.9 decimal GB; verify result size and retain source. Compression is lossy; split mode uses stream copy.
- Never commit user media, Processed/, local databases, session files, API credentials or build output. Application data is under %LOCALAPPDATA%/TeleMedia.
- Test with synthetic short video clips; do not use private videos or upload them. Keep README limitations accurate.
- Repository: https://github.com/Chengeeker/TeleMedia (main). Preserve existing history and avoid force pushes.
