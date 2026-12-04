# MediaPill

A minimalist, native **Windows 11 Fluent** media widget embedded directly on the left side of the taskbar. Built with **C# / WPF (.NET 8)** and Windows Global System Media Transport Controls (`Windows.Media.Control`), tailored for **Apple Music** and any GSMTC-compatible app (Spotify, Chrome, Edge, VLC, and more) with **~23 MB RAM** and **0% idle CPU usage**.

[![Release](https://img.shields.io/github/v/release/JorgeB12/MediaPill?label=version&color=60CDFF)](https://github.com/JorgeB12/MediaPill/releases)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![Windows 11](https://img.shields.io/badge/Windows-11-0078D4?logo=windows11&logoColor=white)](https://www.microsoft.com/windows/windows-11)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](https://opensource.org/licenses/MIT)

## Preview

| Taskbar Widget (Compact) | Fluent Acrylic Flyout (Click to Open) |
| :---: | :---: |
| ![MediaPill Taskbar Widget](Assets/demo-taskbar.png) | ![MediaPill Acrylic Flyout](Assets/demo-flyout.png) |

---

## Key Features

### Native Windows 11 Fluent Design
* **Real DWM Acrylic & Rounded Corners:** The flyout card uses a dedicated window with `DWMWA_SYSTEMBACKDROP_TYPE` (`DWMSBT_TRANSIENTWINDOW`) and `DWMWA_WINDOW_CORNER_PREFERENCE` (`DWMWCP_ROUND`), matching Windows 11 Quick Settings.
* **Live Light / Dark Theme & Accent Color:** Reads `SystemUsesLightTheme` and `DWM\AccentColor` from the Windows Registry and updates automatically via `SystemEvents.UserPreferenceChanged`.
* **Polished Animations & Typography:** Smooth `slide-up` + `fade-in` transition (`CubicEase`), cleanly rounded album artwork (`ImageBrush`), and a soft right-edge `OpacityMask` gradient fade for long track titles.

### Dynamic Island Moments
* **Track-Change Island:** When the song changes, a black capsule grows out of the pill with large artwork, title and artist, then shrinks back after ~2.5 s. It is click-through, never steals focus, and stays quiet while the flyout is open or a fullscreen app is active.
* **Artwork-Tinted Accent:** The flyout's progress bar and active toggles take the dominant color of the album art (adjusted for light/dark theme), falling back to the Windows accent color.
* **Scrolling Titles:** Long titles glide across the pill while you hover it.

### Rock-Solid Taskbar Integration
* **Atomic Z-Order on `Shell_TrayWnd`:** Attached as an owned window of the taskbar (`GWLP_HWNDPARENT`) paired with an `EVENT_SYSTEM_FOREGROUND` hook to stay reliably above the taskbar without flickering.
* **Explorer Restart Recovery:** Listens for `RegisterWindowMessage("TaskbarCreated")` to automatically re-attach and reposition if `explorer.exe` restarts.
* **Fullscreen Auto-Hide:** Detects fullscreen games, videos, and presentations using `SHQueryUserNotificationState` and active monitor bounds.
* **Alignment, Collision & DPI Awareness:** Respects `TaskbarAl` (centered vs. left-aligned taskbar), `TaskbarDa` (Widgets button), display changes, and dynamic DPI scaling (`OnDpiChanged`).

### Multi-Session GSMTC & Playback
* **Apple Music Priority:** Uses `GetSessions()` and `SessionsChanged` so browser tabs don't hijack the widget while Apple Music is playing, with a discreet `< 1/2 >` session switcher inside the flyout when multiple sessions are active.
* **Fluid Progress & Conditional Seeking:** 100 ms interpolation with `LastUpdatedTime` compensation; read-only for Apple Music and interactive click/drag scrubbing for apps that support `IsPlaybackPositionEnabled` (Spotify, browsers).
* **Shuffle & Repeat:** Shuffle and repeat (off → all → one) buttons appear in the flyout for apps that expose them through GSMTC (e.g. Spotify), highlighted with the accent color when active.
* **Reliable Previous Track:** Automatically falls back to `VK_MEDIA_PREV_TRACK` when Apple Music reports `IsPreviousEnabled = False`.

### Settings
* **Fluent Settings Window** (System Tray → **Settings…**, double-click the tray icon, or run `MediaPill.exe --settings`) with Mica backdrop: start with Windows, language, keyboard shortcut, pill width, hide when idle, show on all taskbars, middle/right-click actions, island, artwork accent, scrolling titles, preferred app (None / Apple Music / Spotify) and update checks. Stored in `%LocalAppData%\MediaPill\settings.json`.
* **Multi-Monitor:** Optionally adds a pill to every secondary taskbar (`Shell_SecondaryTrayWnd`), kept in sync on display changes and Explorer restarts.
* **Update Notifications:** Checks GitHub Releases at most once a day and shows a tray notification when a newer version is available.

### Efficiency & System Tray
* **0% Idle CPU:** All timers stop completely while the flyout is closed or playback is paused; opening the flyout computes the exact position instantaneously via `RawPositionMs + (UtcNow - TimelineLastUpdated)`.
* **Single-Instance Guard:** Uses a per-session `Mutex` (`Local\MediaPill_SingleInstance_Mutex`) to prevent duplicate windows or tray icons, while still allowing each signed-in Windows user (Fast User Switching) to run their own copy.
* **Start with Windows:** Built-in toggle in the System Tray menu (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).
* **Diagnostics Log:** Errors are written to `%LocalAppData%\MediaPill\log.txt` (auto-rotated at 512 KB); open it from **System Tray → Open logs**. Unhandled exceptions are logged instead of silently closing the widget.
* **English & Spanish UI:** Automatically matches your Windows display language on first launch, with instant live switching via **System Tray → Language** (`English` / `Español`).

---

## Controls & Shortcuts

| Action | Behavior |
| --- | --- |
| **Left click** on taskbar widget | Toggle the Fluent flyout card |
| **Middle click (wheel)** on taskbar widget | Quick **Play / Pause** without opening the flyout (configurable) |
| **Scroll wheel** over taskbar widget | Change the **volume of the playing app** (per-app, like the Volume Mixer; shows `Volume NN%` briefly). Falls back to system volume if the app has no audio session |
| **Right click** on taskbar widget | Skip to **Next track** (briefly flashes `>|`; configurable) |
| **Click artwork or title** inside the flyout | Bring the source media application to the foreground |
| **Win + Alt + M** (or **Win + Alt + P** / **Ctrl + Shift + Alt + M** if taken) | Open / close the flyout from anywhere; the active shortcut is shown in Settings |
| **Double-click** on System Tray icon | Open **Settings** |
| **Left click** on System Tray icon | Show / Hide the taskbar widget |
| **Right click** on System Tray icon | Menu with **Show / Hide**, **Start with Windows**, **Language** (`English` / `Español`), **Open logs**, and **Exit** |

---

## Installation & Usage

Download the latest release from **[GitHub Releases](https://github.com/JorgeB12/MediaPill/releases)**:

* **`MediaPill-win-x64-standalone.zip` (Recommended — no .NET required):** Bundles the .NET 8 runtime inside a single `MediaPill.exe`; extract and run immediately on any Windows 11 PC with no extra installs.
* **`MediaPill-win-x64-portable.zip` (Lightweight):** Smaller single-file executable for PCs that already have the [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) installed.

**Or with Scoop:**

```powershell
scoop install https://raw.githubusercontent.com/JorgeB12/MediaPill/main/packaging/scoop/mediapill.json
```

(A winget manifest is ready in [`packaging/`](packaging/README.md) and pending submission to `winget-pkgs`.)

1. Extract the `.zip` anywhere you like and run `MediaPill.exe`.
2. *(Optional)* Right-click the **MediaPill** icon in the System Tray and enable **Start with Windows**.

> **Note about Windows SmartScreen:** Because MediaPill is an open-source project without a commercial code-signing certificate, Windows Defender SmartScreen may display *"Windows protected your PC"* on first launch. If you trust the release (or prefer building from source below), click **More info** → **Run anyway**.

---

## Building from Source

### Requirements
* Windows 11 (or Windows 10 2004+)
* [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Commands

```powershell
# 1. Clone the repository
git clone https://github.com/JorgeB12/MediaPill.git
cd MediaPill

# 2. Run in development mode
dotnet run --project MediaPill.csproj

# 3. Run unit tests
dotnet test tests/MediaPill.Tests/MediaPill.Tests.csproj

# 4. Publish single-file executable (portable, requires .NET 8 Runtime)
dotnet publish MediaPill.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish

# 5. Publish single-file executable (standalone, no dependencies)
dotnet publish MediaPill.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish-standalone
```
