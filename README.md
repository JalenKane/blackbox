# BLACKBOX

A Windows game hub: library across launchers, controller customization, playtime and performance tracking.

## Build

Needs the .NET 8 SDK or newer, on Windows.

```powershell
dotnet run --project Blackbox.Tests
```

```powershell
dotnet publish Blackbox.App -c Release -o dist
```

To build the installer, zip the contents of `dist` to `Blackbox.Setup/payload.zip`, then:

```powershell
dotnet publish Blackbox.Setup -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o installer
```

## Photo credits

Input overlay photos from Wikimedia Commons, backgrounds removed or cropped:

- DualShock 4, Xbox One and Xbox 360 controllers: Evan-Amos, public domain.
- Cherry keyboard: 32bitmaschine, public domain.
- DualSense: Alex Cochrane, "Playstation DualSense Controller", [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/). The edited image is under the same licence.

## Controller features

Changing what games receive needs two drivers, installed from Controller Studio → Settings:
[ViGEmBus](https://github.com/nefarius/ViGEmBus) and [HidHide](https://github.com/nefarius/HidHide).
