# OPTIMIZER v2.0

**Automated, Hardware-Aware `.NET 8` Windows Game Optimizer**  
Created by **HMR Priyanath**

## Core Architecture
- **`HardwareProfiler`**: Queries real GPU model & 64-bit dedicated VRAM via DXGI, CPU cores/clock, available RAM, Game Mode, and HAGS status; classifies hardware into `IntegratedLowEnd`, `LowEnd`, `MidRange`, or `HighEnd`.
- **`GameConfigManager` & `UnrealIniTuner`**: Auto-detects Steam, Epic, and Xbox games (or any `.exe`), identifies Unreal Engine 4/5 (`GameUserSettings.ini`, `Engine.ini`, `Scalability.ini`), creates original + timestamped backups, and applies progressive tuning (**Balanced → Low → Ultra-Low → Potato**).
- **`IniDocument`**: Lossless INI parser/writer preserving comments, blank lines, Unreal `+`/`-` array keys, and atomic file replacement (UTF-8 without BOM).
- **`SystemOptimizer`**: Switches Windows Power Plan (Ultimate → High Performance → Modern Standby Best Performance), enables Windows Game Mode, raises launched game priority to `High` (never `Realtime`) + `HighQoS`, manages optional bundled Magpie FSR sidecar (`tools/Magpie/`), and keeps OPTIMIZER under 50 MB RAM with zero background polling during gameplay.
- **`TelemetryMonitor`**: Captures real Average FPS & 1% Low FPS via kernel **ETW DXGI** Present events (same telemetry source as PresentMon) and drives the automatic step-down feedback loop (**Still Lagging? Optimize Deeper**).
- **One-Click Restore & `changes.log`**: Restores exact original backed-up config files & Windows Power Plan, with every change logged to `%AppData%\OPTIMIZER\changes.log`.

## Build & Test
```powershell
dotnet restore OPTIMIZER.sln
dotnet build OPTIMIZER.sln
dotnet test src\OPTIMIZER.Tests\OPTIMIZER.Tests.csproj
```
