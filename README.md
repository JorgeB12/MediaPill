# <img src="Assets/MediaPill.svg" width="36" height="36" align="center" alt=""> MediaPill

A minimalist, native **Windows 11 Fluent** media widget embedded directly on the left side of the taskbar. Built with **C# / WPF (.NET 8)** and Windows Global System Media Transport Controls (`Windows.Media.Control`), tailored for **Apple Music** and any GSMTC-compatible app (Spotify, Chrome, Edge, VLC, and more). Event-driven, with no periodic media polling in the background.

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

### Visual Touches
* **Artwork-Tinted Accent:** The flyout's progress bar and active toggles take the dominant color of the album art (adjusted for light/dark theme), falling back to the Windows accent color.
* **Track transitions:** Short artwork crossfade, title slide and accent change. Long titles scroll once per hover. Animations respect Windows motion preferences.
* **Artwork gradient:** Optional acrylic tint from the cover palette with separate light and dark limits. Falls back to the system tint when artwork is missing or high contrast is enabled.
* **Player icon:** A cached source icon on the artwork, with an initial if Windows has no icon available.
* **Optional Progress Line:** A thin line along the bottom of the pill in the accent color (off by default). Ticks once a second only while playing and visible; in ultra low power it updates on media events and hover instead.

### Audio output
* **Output picker:** Click the speaker in the flyout to choose the Windows default console and multimedia output, leaving the communications role alone. The desktop policy interface is undocumented; use the Sound settings link if Windows refuses the change. Apps with their own output routing can ignore the default.
* **Headphone disconnect:** Opt in from the tray to pause the selected playing session when Windows reports removal of the default headphones. This depends on the driver exposing a separate endpoint; a shared analog jack may not generate an event. Changing outputs without disconnecting does not pause.
* **Resume on reconnect:** Separately opt in to resume only a session paused by MediaPill, on the same track and same default headphones, within five minutes.

### Rock-Solid Taskbar Integration
* **Atomic Z-Order on `Shell_TrayWnd`:** Attached as an owned window of the taskbar (`GWLP_HWNDPARENT`) paired with an `EVENT_SYSTEM_FOREGROUND` hook to stay reliably above the taskbar without flickering.
* **Explorer Restart Recovery:** Listens for `RegisterWindowMessage("TaskbarCreated")` to automatically re-attach and reposition if `explorer.exe` restarts.
* **Fullscreen Auto-Hide:** Registers as an appbar (without reserving space) to get `ABN_FULLSCREENAPP`, so it also hides when an app goes full screen in place (Chrome F11, fullscreen video), plus `SHQueryUserNotificationState` and monitor bounds for games and presentations.
* **Auto-Hidden Taskbar:** When "Automatically hide the taskbar" is on, the pill slides away and back with the taskbar.
* **Never Covers Your Icons:** Measures the taskbar buttons through UI Automation when windows open or close, and shortens the pill (down to artwork + play) when icons need the room.
* **Sleep, Lock & Remote Desktop Recovery:** Reconnects to media sessions and re-reads the taskbar after resume, unlock or an RDP switch.
* **Alignment & DPI Awareness:** Respects centered vs. left-aligned taskbars, the Widgets button, display changes, and dynamic DPI scaling (`OnDpiChanged`).

### Multi-Session GSMTC & Playback
* **Apple Music Priority:** Uses `GetSessions()` and `SessionsChanged` so browser tabs don't hijack the widget while Apple Music is playing, with a discreet `< 1/2 >` session switcher inside the flyout when multiple sessions are active.
* **Fluid Progress & Conditional Seeking:** 100 ms interpolation with `LastUpdatedTime` compensation; read-only for Apple Music and interactive click/drag scrubbing for apps that support `IsPlaybackPositionEnabled` (Spotify, browsers).
* **Shuffle & Repeat:** Shuffle and repeat (off → all → one) buttons appear in the flyout for apps that expose them through GSMTC (e.g. Spotify), highlighted with the accent color when active.
* **Media sources:** From the tray, ignore individual applications, return to automatic selection after pinning, or limit selection to recognized Apple Music, Spotify, TIDAL and YouTube Music app IDs. Browser tabs that only identify as the browser cannot be classified by site.
* **Previous Track:** Falls back to `VK_MEDIA_PREV_TRACK` when supported commands fail. With filters enabled the global fallback requires the target to be Windows' current allowed app.

### Settings
* **Tray panel:** Right-click the tray icon for the current track, play/pause, pill visibility and ultra low power. Change multiple options without closing the panel. **Appearance** groups artwork and motion, **Taskbar** controls placement and progress, **Playback** groups headphones and media sources, and **General** contains startup, updates and language. Use Backspace or ← to go back, Esc or click outside to dismiss. The panel has no progress timer and exists only while open.
* **Multi-Monitor:** Optionally adds a pill to every secondary taskbar (`Shell_SecondaryTrayWnd`), kept in sync on display changes and Explorer restarts.
* **One-Click Updates:** Checks GitHub Releases at most once a day. Clicking the notification (or **Install MediaPill x.y.z** in the tray menu) downloads the matching build, verifies it against the release's `SHA256SUMS.txt`, swaps the executable and restarts. If the folder isn't writable, the download page opens instead.

### Efficiency & System Tray
* **Idle CPU:** No periodic GSMTC polling. The optional pill progress line ticks once a second only while playing and visible. The flyout interpolates only while the player is visible, playing and has time remaining. Shell events, media notifications and bounded retries can still wake the process.
* **Ultra low power:** Optional tray switch disables interpolation, motion and automatic startup update checks. Progress is computed on demand and on media events. Other preferences are preserved.
* **Single-Instance Guard:** Uses a per-session `Mutex` (`Local\MediaPill_SingleInstance_Mutex`) to prevent duplicate windows or tray icons, while still allowing each signed-in Windows user (Fast User Switching) to run their own copy.
* **Start with Windows:** Built-in toggle in the System Tray menu (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).
* **Diagnostics Log:** Errors are written to `%LocalAppData%\MediaPill\log.txt` (auto-rotated at 512 KB). Unhandled exceptions are logged instead of silently closing the widget.
* **English & Spanish UI:** Automatically matches your Windows display language on first launch, with instant live switching via **System Tray → General → Language** (`English` / `Español`).

---

## Controls & Shortcuts

| Action | Behavior |
| --- | --- |
| **Left click** on taskbar widget | Toggle the Fluent flyout card |
| **Middle click (wheel)** on taskbar widget | Quick **Play / Pause** without opening the flyout |
| **Scroll wheel** over taskbar widget | Change the **volume of the playing app** (per-app, like the Volume Mixer; shows `Volume NN%` briefly). Falls back to system volume if the app has no audio session |
| **Right click** on taskbar widget | Skip to **Next track** (briefly flashes `>|`) |
| **Click artwork or title** inside the flyout | Bring the source media application to the foreground |
| **Keyboard** in the flyout | **Tab** between buttons, **Space** play / pause, **← / →** seek 5 s, **Ctrl + ← / →** previous / next track, **Enter** switch to the app, **Esc** close |
| **Win + Alt + M** (or **Win + Alt + P** / **Ctrl + Shift + Alt + M** if taken) | Open / close the flyout from anywhere; the active shortcut is written to the log |
| **Left click** on System Tray icon | Show / Hide the taskbar widget |
| **Right click** on System Tray icon | Open the tray panel with playback, quick toggles, settings and **Quit MediaPill** |

---

## Installation & Usage

Download the latest release from **[GitHub Releases](https://github.com/JorgeB12/MediaPill/releases)**:

* **`MediaPill-win-x64-standalone.zip` (Recommended — no .NET required):** Bundles the .NET 8 runtime inside a single `MediaPill.exe`; extract and run immediately on any Windows 11 PC with no extra installs.
* **`MediaPill-win-x64-portable.zip` (Lightweight):** Smaller single-file executable for PCs that already have the [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) installed.

1. Extract the `.zip` anywhere you like and run `MediaPill.exe`.
2. *(Optional)* Right-click the **MediaPill** icon in the System Tray and enable **General → Start with Windows**.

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

# Windows-only WPF tests (off-screen windows, read-only output enumeration)
dotnet test tests/MediaPill.WindowsTests/MediaPill.WindowsTests.csproj -c Release --logger "console;verbosity=detailed"

# 4. Publish single-file executable (portable, requires .NET 8 Runtime)
dotnet publish MediaPill.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish

# 5. Publish single-file executable (standalone, no dependencies)
dotnet publish MediaPill.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish-standalone
```
