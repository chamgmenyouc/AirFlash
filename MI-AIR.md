# AirFlash Windows 10 应用分流

基于 AirFlash v0.7.1。此版本使用独立的 `AirFlash-MiAir` 配置目录，第一次使用时需要重新选择接收器。应用分流适用于 Windows 10 21H2 及更新版本。授权和构建方式沿用 [AirFlash](README.md)。

**2026-12-01 修改。** 增加按应用切换音频输出和停止投放后恢复输出的功能。本修改版按 [GNU GPL v3 或任何后续版本](LICENSE-GPLv3) 提供。

**2026-12-01 音量修复（`v0.7.1-miair.5`）。** 当 AirPlay 接收器没有在设备信息中返回音量时，改用会话音量查询。小米 Sound Pro（L17A）实测可调节设备音量，AirFlash 与手机显示的音量相差约 1 个百分点。其他接收器的音量控制取决于设备及其固件支持的 AirPlay 音量接口。

1. 先停止原版 AirFlash 的投放，打开 QQ 音乐并播放一首歌。
2. 在适配版的「设置 → 音频采集」选「仅投放一个应用」。选择 `QQMusic.exe`，再选择一个空闲的播放设备。这台电脑可以先试 `Realtek Digital Output`，也可以选已经安装的 `CABLE Input`。
3. 应用设置，回到主窗口选小米 Sound Pro 并开始投放。QQ 音乐会临时使用专用的播放设备。Windows 的默认设备继续播放游戏和通知声。
4. 停止投放会恢复应用先前的输出。若投放期间退出了 QQ 音乐，重新打开并播放后，可在「音频采集」里点击「恢复应用之前的输出」。

专用设备需要空闲，并且不能是 Windows 的默认播放或默认通信设备。如果已经给 QQ 音乐设置了独占、ASIO 或固定的设备，先在 QQ 音乐内改成跟随系统的共享输出。

此功能使用 Windows 按应用的播放设备设置。接口标识与布局参考 [EarTrumpet](https://github.com/File-New-Project/EarTrumpet/tree/master/EarTrumpet/Interop/MMDeviceAPI)，音频仍由 AirFlash 的原生引擎从专用播放设备采集并通过 AirPlay 发送。

## 构建便携版

从与下载版本相同的 `v0.7.1-miair.5` 标签获取源码。在 Windows x64 上准备 PowerShell 7、.NET 10 SDK、Rust MSVC 工具链、Visual Studio C++ 生成工具与 Windows SDK，以及 Python 和 uv。然后在仓库根目录运行以下命令。

```powershell
uv sync --locked
pwsh scripts/build-native.ps1
pwsh scripts/dotnet.ps1 restore AirFlash.sln --locked-mode
pwsh scripts/dotnet.ps1 publish AirFlash.App/AirFlash.App.csproj --no-restore -c Release -r win-x64 --self-contained true -o ../dist/miair -p:Version=0.7.1 -p:InformationalVersion=0.7.1-miair.5 -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false
```

生成的 `dist/miair/AirFlash.exe` 可改名为 `AirFlash-MiAir.exe`。包含音量修复的推流引擎源码及依赖锁文件位于本标签的 `native/airflash-engine`。分发时随包提供 `LICENSE`、`LICENSE-GPLv3` 和第三方声明。
