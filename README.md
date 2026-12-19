# BLACKBOX

A Windows game hub: library across launchers, controller customization, playtime and performance tracking.

## Build

Needs the .NET 8 SDK or newer, on Windows.

```powershell
dotnet run --project Blackbox.Tests
```

```powershell
dotnet publish Blackbox.App -c Release -r win-x64 --self-contained true -o dist
```

To build the installer, zip the contents of `dist` to `Blackbox.Setup/payload.zip`, then:

```powershell
dotnet publish Blackbox.Setup -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o installer
```

## Controller features

Changing what games receive needs two drivers, installed from Controller Studio → Settings:
[ViGEmBus](https://github.com/nefarius/ViGEmBus) and [HidHide](https://github.com/nefarius/HidHide).

## Recording

Clips use [FFmpeg](https://ffmpeg.org) (LGPL build from [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds)), downloaded only when you set up recording.
