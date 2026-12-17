# SpectraDock

The dock for gaming PCs: a frosted-glass Windows 11 dock with live CPU/GPU/RAM temperatures, context-aware app lists, a per-app sound mixer, and full SignalRGB lighting. *(Formerly Nexus Dock.)*

## Install

1. Open the latest release on this repo's **Releases** page and download `SpectraDockSetup.exe`.
2. Run it. Windows SmartScreen may warn because the app isn't code-signed yet: click **More info → Run anyway**. No admin rights are needed to install.
3. The first time it starts, approve the admin prompt once. It installs a small Windows service that reads temperatures, and you won't be asked again. If your PC needs the free PawnIO driver for CPU temperatures, SpectraDock offers to install it.

It updates itself from then on. Prefer no installer? `SpectraDock.zip` is the portable version.

Settings are saved in `%AppData%\SpectraDock\`, along with a log file to check if something misbehaves. Coming from Nexus Dock? Your settings move over automatically.

## Using it

| Action | How |
|---|---|
| Launch an app (or switch to it if it's already open) | Left-click |
| Open a new window of an app | Shift + left-click |
| App menu: add to a list, open file location, remove, uninstall | Right-click |
| Open a file in an app | Drag the file onto the app's icon |
| Pin an app | Drag an `.exe` or shortcut onto the dock |
| Recent files | Hover over an app for a moment |
| Open every app in a list | Middle-click the list's tab |
| Temperature history and the apps using the most resources | Hover over or click a gauge |
| Switch between horizontal and vertical | The rotate button on the dock |
| Show or hide the dock | Ctrl + Alt + D, or the tray icon |
| Peek at a hidden taskbar | Ctrl + Alt + T (the Windows key still opens Start) |

### Features
- **Glass look**: uses Windows 11's acrylic material (22H2 or newer); older builds get a solid tint. You can change the colors, tint and icon size, or match the colors to your wallpaper.
- **Gauges**: show CPU temp, GPU temp, RAM use and RAM temp (RAM temp only on modules with a sensor, which includes most DDR5). Each ring turns yellow near your alert limit and red at it, and you get a notification.
- **Top used list**: starts from Windows' own launch history and learns from your clicks. You can also make custom lists, each with an optional time-of-day profile.
- **Game mode**: hides the dock when a full-screen app is in front and can show a small temperature overlay. It can also switch your SignalRGB effect.
- **Taskbar**: auto-hide, and *keep hidden* stops it sliding up by accident. Your original setting is restored when you quit, and also after a crash.
- **Uninstall from the dock**: always asks to confirm first. Built-in Windows apps are never offered.
- **Media controls and audio switcher**: work with Spotify, browsers and anything else that uses Windows' media controls.
- **SignalRGB**: the dock appears as a lighting device with three zones: the edge strip, app underglow and gauge rings.
- **Backup**: export or import all of your settings from Settings → Startup and backup.

### SignalRGB setup
1. Turn on **Settings → SignalRGB → SignalRGB control**.
2. Click **Install the SpectraDock plugin**, then restart SignalRGB.
3. In SignalRGB, *SpectraDock* shows up under Devices. Place it on your layout. If you flip the dock, set the device's **Dock layout** to match.

The plugin sends colors only to `127.0.0.1` (this PC).

## Build it yourself
Install the .NET 8 SDK, then run:
```
dotnet publish src/SpectraDock/SpectraDock.csproj -c Release -o publish
```
Every push to `main` also builds the exe on GitHub Actions and attaches it to a release.

## Known limits
- Reading CPU temperatures uses LibreHardwareMonitor's kernel driver, which some antivirus tools flag. If the CPU ring shows `--`, check the log and your antivirus.
- Games running in exclusive full screen draw over the game-mode overlay. Borderless full screen works.
