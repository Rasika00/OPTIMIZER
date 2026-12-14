# OPTIMIZER

**Windows Game Optimizer with Integrated Magpie DirectX FSR Upscaling**  
Created by **HMR Priyanath**

## Features
- **Automatic Game Boost:** Switches to High Performance power plan, raises game CPU priority, pauses non-essential background services, and applies Windows Efficiency Mode while gaming — cleanly reverting everything when the game exits.
- **Magpie FSR Upscaler Sidecar:** Pre-compiled Magpie binaries (`tools/Magpie/Magpie.exe`) auto-launch minimized in the background when a game with Magpie FSR enabled starts, and close cleanly on game exit.
- **Per-Game Controls:** Browse and add any `.exe` to **My Games**, and independently toggle **System Boost** and **Magpie FSR Upscaling** per game.
- **Modern Dark Gaming UI:** Deep charcoal dark interface with left-sidebar navigation (**Dashboard**, **My Games**, **Optimizations**, **Settings / About**) and system tray integration.

## Build
```powershell
dotnet restore OPTIMIZER.sln
dotnet build OPTIMIZER.sln
```
