# Quay — a dock for Windows

A fast, native macOS-style dock for Windows 10 (2004+) and 11, with frosted glass, live widgets and widgets that float on your desktop.

![Quay dock with desktop widgets](docs/screenshots/desktop.png)

## Download

Get **QuaySetup.exe** from the [latest release](https://github.com/siddharthakki/CustomWindows/releases/latest) and run it.

- Installs for your user only: no admin rights needed. It goes to `%LOCALAPPDATA%\Programs\Quay` and starts when you sign in.
- The installer is not code-signed yet, so Windows SmartScreen may warn you: choose **More info → Run anyway**.
- Uninstall from **Settings → Apps → Installed apps → Quay**. Your settings stay in `%LOCALAPPDATA%\Quay` until you delete that folder.
- If the Windows taskbar is ever left hidden, use the Start menu entry **Quay - Restore Windows taskbar**.

## Features

- **Dock:** pinned and running apps, magnification, glass that blurs what's behind it, an optional replacement for the Windows taskbar, auto-hide.
- **Widgets in the dock:** weather, clock and calendar, world time, 7-day strip, day and month progress, stopwatch, to-do list, CPU and memory, network and battery, input language, running and background apps, themes, recycle bin, app launcher, now playing.
- **Widgets on the desktop:** any widget can float on the desktop as a glass card. Drag it anywhere (it snaps to a grid and lines up with other cards; hold Alt to place it freely), and right-click it to pick Small, Medium or Large. Cards stay under your windows like part of the wallpaper and stay visible when you show the desktop (Win+D).
- **Made for the desktop:** analog clock (four faces), photo frame (a slideshow from any folder), sticky note, focus timer (25/5, 50/10 or 90/15 with a chime) and countdown to the days you care about. Add them from the dock's right-click menu → **Widgets on the desktop…**.

![Analog clock, photo frame, sticky note, countdown and focus timer on the desktop](docs/screenshots/desktop-widgets.png)
- **Notch:** a small bar at the top of the screen with media, clipboard and quick info.
- **Themes:** 18 glass styles in three groups (Glass, Color and Bold); Color and Bold styles bring their own accent colour. Sliders set glass opacity and gloss (matte to a deep, wet shine). Point at a style to preview it live on your dock and desktop; click to keep it.

## Themes

| Neon | Midnight | Champagne |
|---|---|---|
| ![Neon theme](docs/screenshots/theme-neon.png) | ![Midnight theme](docs/screenshots/theme-midnight.png) | ![Champagne theme](docs/screenshots/theme-champagne.png) |

<img src="docs/screenshots/themes.png" alt="Appearance panel with theme groups and gloss slider" width="480"> <img src="docs/screenshots/settings.png" alt="Dock settings menu" width="380">

Weather data comes from MET Norway and place search from OpenStreetMap. Quay sends nothing else anywhere.

## Build it yourself

```powershell
dotnet build src\Quay\Quay.csproj
src\Quay\bin\Debug\net10.0-windows10.0.19041.0\Quay.exe
```

Right-click the dock for settings and **Quit Quay**. If the Windows taskbar is ever left hidden:

```powershell
Quay.exe --restore-taskbar
```

(Restarting Explorer or signing out also restores it: Quay never writes the taskbar's registry settings.)

Tests: `dotnet test Quay.slnx`

Installer: `powershell -ExecutionPolicy Bypass -File packaging\installer\build-installer.ps1` makes `out\installer\QuaySetup.exe`
(a self-contained single-file Quay.exe wrapped with IExpress, which ships with Windows).

## How it works

| Part | File | Notes |
|---|---|---|
| Entry, single instance, crash safety | `src/Quay/Program.cs` | Every exit path restores the taskbar |
| Dock window + frame loop | `src/Quay/UI/DockWindow.cs` | Transparent layered window; renders only while something moves |
| Glass | `src/Quay/UI/PlateWindow.cs`, `Interop/Glass.cs` | Separate click-through blur window under the bar (accent blur works while inactive, unlike Mica/Acrylic backdrops) |
| Magnification maths | `src/Quay/Core/DockLayout.cs` | Raised-cosine falloff against *resting* positions: no feedback jitter |
| Pins + running apps | `src/Quay/Core/DockModel.cs` | Matches windows to pins by AppUserModelID, then exe |
| Window tracking | `src/Quay/Services/WindowTracker.cs` | WinEvent hooks + debounce, no polling |
| Taskbar replace/restore | `src/Quay/Services/TaskbarController.cs` | Journal written *before* hiding; non-persistent work-area change |
| Icons, names, .lnk data | `src/Quay/Interop/Shell.cs` | `IShellItemImageFactory` at 256 px, alpha preserved |

Settings and log: `%LOCALAPPDATA%\Quay\` (`settings.json`, `quay.log`).

## Microsoft Store

```powershell
powershell -File packaging\pack.ps1                       # dev bundle, placeholder identity
powershell -File packaging\pack.ps1 -Version 1.0.0.0 `
  -IdentityName "<from Partner Center>" -Publisher "CN=<from Partner Center>" -PublisherDisplayName "<you>"
```

Output: `out\package\Quay_<version>.msixbundle` (x64 + arm64). Upload it unsigned; the Store signs it.

Before the first submission:
1. Partner Center developer account; reserve the app name.
2. Copy the three identity values into the pack command above.
3. Restricted capabilities need a short justification in the submission:
   `runFullTrust` (desktop app) and `unvirtualizedResources` (apps launched from the dock must see the real AppData/registry).
4. Privacy policy URL (Quay sends nothing anywhere; say so).
5. Run the Windows App Certification Kit on the bundle.
6. Pricing/trial: use Store licensing (`Windows.Services.Store`) rather than your own license keys.

Logo/tile images are generated by `packaging\make-assets.ps1` (placeholder design; replace before launch).

## License

[MIT](LICENSE)
