<div align="center">
  <img src="assets/logo.png" alt="Aura Island Logo" width="128" height="128" />
  <h1>Aura Island</h1>
  <p><strong>Native 120fps Liquid Glass Dynamic Island for Windows 10 &amp; 11</strong></p>
  <p>
    Built from the ground up in C# (.NET 8), WPF, SkiaSharp, and Win32/WinRT APIs —<br />
    zero Electron, zero WebView2 bloat, zero focus stealing, and 100% local-first privacy.
  </p>

  <p>
    <a href="https://github.com/iampattanayak/AuraIsland/releases/latest"><img src="https://img.shields.io/github/v/release/iampattanayak/AuraIsland?style=flat-square&color=0A84FF&label=Release" alt="Latest Release" /></a>
    <a href="https://github.com/iampattanayak/AuraIsland/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/iampattanayak/AuraIsland/ci.yml?style=flat-square&label=CI" alt="CI Status" /></a>
    <img src="https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=dotnet" alt=".NET 8.0" />
    <img src="https://img.shields.io/badge/Renderer-SkiaSharp%20120fps-38BDF8?style=flat-square" alt="SkiaSharp 120fps" />
    <img src="https://img.shields.io/badge/OS-Windows%2010%20%2F%2011%20x64-0078D6?style=flat-square&logo=windows" alt="Windows 10/11" />
  </p>

  <p>
    <a href="#feature-highlights">Features</a> •
    <a href="#why-aura-island-comparison">Comparison</a> •
    <a href="#architecture--runtime-workflow">Architecture &amp; Workflow</a> •
    <a href="#keyboard-shortcuts--cli">Shortcuts</a> •
    <a href="#coding-agent-telemetry-12700147890">Agent Hub</a> •
    <a href="#building--releasing-from-source">Build</a>
  </p>
</div>

---

## Why Aura Island?

Most desktop notch utilities either run a heavy Chromium/Electron shell (`150–300 MB` RAM) or accidentally steal focus when interacting with widgets above maximized browsers and games.

**Aura Island** is engineered as a **native Windows systems overlay**:
- **Zero-Focus Overlay Window:** Strictly enforces `WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` with dynamic `WS_EX_TRANSPARENT` click-through outside the pill silhouette so browser tabs, toolbars, and games underneath never miss a click or lose keyboard focus.
- **0fps-to-120fps Adaptive Engine:** Sleeps when idle/silent and wakes dynamically up to `120Hz` only during spring transitions, cursor proximity (`<= 60px`), or live WASAPI audio spectra.
- **Offline-First & Private by Design:** Zero analytics or cloud telemetry. Settings, clipboard history, and Windows DPAPI-encrypted API keys stay strictly inside `%APPDATA%\AuraIsland`.
- **Single Portable `.exe`:** Self-contained `win-x64` release binary with built-in `--demo` 15-second tour mode and automated GitHub Releases update checking.

---

## Why Aura Island: Comparison

Compared against existing Windows Dynamic Island alternatives (**Atoll**, **PILLAR**, **Islet**, **Island**, and **DynamicWin**):

| Capability | Aura Island | Atoll | PILLAR | Islet | Island / DynamicWin |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Native Stack** | **.NET 8 + WPF + SkiaSharp (SkSL)** | Windows Native | Tauri (React + Rust) | Electron | .NET + WPF + SkiaSharp |
| **Zero-Focus `WS_EX_NOACTIVATE` + Click-Through** | **Yes** | Yes | Yes | Partial | Partial / Varies |
| **0–120fps Spring Physics & Bezier Cursor Pull** | **Yes (`<= 60px`, max `4px`)** | Yes | Animated | CSS/JS Spring | Spring / Skia |
| **SMTC Media + Album Accent Glow + LRCLIB Lyrics** | **Yes (`400ms` lerp + disk cache)** | Yes | Media + Tint (No LRCLIB) | Media | Media |
| **24-Band WASAPI Loopback Edge Visualizer** | **Yes (Auto-pauses in fullscreen)** | Yes | Basic | Basic | Varies |
| **CoreAudio Per-App Mixer + Hardware OSD** | **Yes (WMI + DDC/CI + Mic Mute)** | Yes | Volume Mixer | Volume / Brightness | Basic / None |
| **Privacy Dots (`CapabilityAccessManager`)** | **Yes (Mic / Cam + 1-Click Mute)** | Yes | No | No | No |
| **Clipboard History + Zero-Focus `SendInput` Paste** | **Yes (30 items + Password Guard)** | Yes | No | Clipboard | Tray / Basic |
| **File Shelf + Local Wi-Fi QR Phone Drop** | **Yes (Ephem. HTTP + 16B Token)** | File Shelf | No | No | File Tray |
| **Offline Windows OCR + Snip + Color Picker** | **Yes (Native `Windows.Media.Ocr`)** | Yes | No | No | No |
| **Local Ollama + DPAPI BYOK AI (`Drop-to-Ask`)** | **Yes (6 Providers + DPAPI)** | Cloud Chat | Context AI (Prism) | No | Plugin / No |
| **Coding Agent Live Hub (`Claude Code` / `Codex`)** | **Yes (`127.0.0.1:47890` + `X-Aura-Token`)** | Claude Code | No | Agent Status | No |
| **Theme Studio + Shareable `aura-theme:` Codes** | **Yes (5 Presets + Import/Export)** | Presets | Presets | Seasonal Themes | Themes |
| **Single-File Portable `.exe` + CI/Release Auto-Tag** | **Yes** | Installer / Zip | Installer | Installer | Installer / Zip |

---

## Feature Highlights

### 1. Liquid Glass, Ferrofluid Motion & Fullscreen Guard
- Critically damped `SpringPhysicsEngine` driving `Width`, `Height`, `CornerRadius`, `Opacity`, and ferrofluid `Offset`/`Stretch` (`4px` max Bezier warp within `60px`).
- `FullscreenDetector` combines `SHQueryUserNotificationState` and target monitor rect inspection to automatically collapse or switch into a translucent FPS/CPU/GPU/RAM telemetry strip over fullscreen games and videos.
- Instant dismiss via top-right `×` collapse control, clicking anywhere outside the pill, switching foreground windows (`Alt+Tab`), right-click, or `Esc`.

### 2. Media, Lyrics & Sound Control
- **SMTC Watcher:** Captures artwork (resized cleanly to `128×128`), title, artist, album, and scrubbing across Spotify, Chrome, Edge, Apple Music, and VLC, tinting the pill glow over a `400ms` cubic ease.
- **Per-App Volume Mixer:** Enumerates active WASAPI audio sessions (`IAudioSessionManager2`) with draggable sliders, vector speaker mute icons, and scroll-over-pill master volume control.
- **Hardware & Power OSD:** Live status cards for volume, laptop WMI / external DDC/CI monitor brightness, mic mute, AC charging, and low battery alerts (`20%`, `10%`, `5%`).

### 3. Privacy, Zero-Focus Clipboard & LAN QR File Shelf
- **Mic & Camera Privacy Dots:** Watches `CapabilityAccessManager\ConsentStore` keys (`LastUsedTimeStop == 0`), lighting orange/green indicators in the collapsed pill with a 1-click Global Mic Mute control.
- **SQLite Clipboard Vault:** Stores the last 30 unpinned text/image entries plus pinned items in `clipboard.db`, skips protected password-manager entries (`ExcludeClipboardContentFromMonitorProcessing` / `CanIncludeInClipboardHistory == 0`), and pastes directly back into the previous foreground caret via `SendInput`.
- **Wi-Fi QR Phone Drop:** Click **Send to Phone** in **Shelf** to launch a temporary local LAN server (`HttpListener` with `TcpListener` fallback), authenticated with a 16-byte cryptographic session token, strict path-traversal rejection, configurable upload caps, and automatic 10-minute inactivity shutdown.

### 4. Spotlight, Universal AI & Screen Utilities
- **Spotlight (`Ctrl+Alt+Space`):** Launches Start Menu & built-in apps, evaluates math (`25 * 48 + sqrt(16)`), converts units/currencies (`100 c to f`), runs natural-language timers (`timer 25m focus`, `pomodoro`), triggers system actions (`mute`, `dark mode`, `lock`, `sleep`), or queries AI via `?`.
- **Drop-to-Ask AI:** Supports local Ollama (`http://localhost:11434`, auto-detects installed models) plus DPAPI-encrypted BYOK providers (Gemini, OpenAI, Claude, Groq, OpenRouter). Drop an image, PDF, or code/text file (`<= 15 MB` media / `32 KB` bounded text sample) to summarize, explain, or translate.
- **Zero-Lag Screen Tools:** Direct `LockBits` BGRA pixel capture (zero PNG roundtrip lag) powering Region Screenshot (`Ctrl+Alt+S`), offline `Windows.Media.Ocr` (`Ctrl+Alt+O`), and Magnified Loupe Eyedropper (`Ctrl+Alt+C`).

---

## Architecture & Runtime Workflow

### Modular Solution Structure

```text
AuraIsland/
├── .github/workflows/
│   ├── ci.yml                       # Build, test, and artifact verification on push/PR
│   └── release.yml                  # Tag-triggered v* release builder (AuraIsland.exe + SHA256SUMS.txt)
├── assets/
│   └── logo.png                     # Brand emblem (512x512)
├── scripts/
│   └── Sign-Release.ps1             # Authenticode signtool helper for Smart App Control
├── src/
│   ├── AuraIsland.Core/             # IIslandModule contract, EventBus, SpringPhysicsEngine, IslandStateMachine, ThemeModels
│   ├── AuraIsland.Native/           # Win32/WinRT P/Invoke (WS_EX_NOACTIVATE, Fullscreen, CoreAudio, Brightness, Privacy, Hotkeys, Tray)
│   ├── AuraIsland.Services/         # SMTC, LRCLIB, WASAPI FFT, SQLite stores, LAN QR Server, DPAPI Vault, AI Client, Agent Hub
│   ├── AuraIsland.Rendering/        # 0–120fps IslandSkiaCanvas, LiquidGlassRenderer (SkSL), ThemePalette, SkiaTextHelper, SkiaIconHelper
│   ├── AuraIsland.Modules/          # Pluggable IIslandModule widgets + ModuleRegistry
│   └── AuraIsland.App/              # DI host, IslandCoordinator, WPF Shell, Preferences/Onboarding, Single-file Packaging
├── tests/
│   └── AuraIsland.Tests/            # 31 xUnit tests covering physics, state machine, LRC, SQLite, LAN drop, DPAPI, Agent Hub, DI
├── .gitattributes
├── .gitignore
└── AuraIsland.sln
```

### Component Architecture

```mermaid
flowchart LR
    subgraph OS["Windows 10 / 11 OS Layer"]
        Win32["Win32 Windowing & Hotkeys\n(WS_EX_NOACTIVATE, WS_EX_TRANSPARENT)"]
        Audio["CoreAudio & WASAPI Loopback"]
        WinRT["WinRT SMTC Media & OCR"]
        Reg["Registry Privacy ConsentStore\n& Clipboard Listener"]
    end

    subgraph Core["Core & Services"]
        Coord["IslandCoordinator"]
        SM["IslandStateMachine\n(Hidden | Idle | HoverPeek | Expanded | LiveActivity)"]
        Phys["SpringPhysicsEngine\n(Critically Damped Solver)"]
        Bus["EventBus + Local SQLite\n(AppDatabase, ClipboardRepository, DpapiSecretStore)"]
        Net["Local Loopback & LAN Servers\n(AgentHub 127.0.0.1:47890 + QR Drop)"]
    end

    subgraph UI["Rendering & Pluggable Modules"]
        RegMod["ModuleRegistry\n(11 IIslandModule Plugins)"]
        Canvas["IslandSkiaCanvas\n(0–120fps Adaptive Loop + SkSL Glass)"]
        WPF["WPF Shell, Preferences & Onboarding\n(FluentControls.xaml + Dark TitleBar)"]
    end

    Win32 --> Coord
    Audio --> Coord
    WinRT --> Coord
    Reg --> Coord
    Net --> Bus
    Coord <--> SM
    Coord <--> Phys
    Coord <--> Bus
    SM --> RegMod
    Phys --> Canvas
    RegMod --> Canvas
    Coord --> WPF
```

### Runtime Lifecycle Workflow

```mermaid
flowchart TD
    Tick["OnSensorTick (35ms)"] --> Hidden{"Manually Hidden?"}
    Hidden -- "Yes" --> Sleep["Skip sensors & pause audio"]
    Hidden -- "No" --> Dismiss{"Expanded & (Outside Click / Alt+Tab / Esc)?"}
    Dismiss -- "Yes" --> Collapse["Collapse(forceIdle: true) -> Idle + Restore Click-Through"]
    Dismiss -- "No" --> Fullscreen["FullscreenDetector (D3D / Presentation / Monitor Rect)"]
    Fullscreen --> Prox["Cursor Proximity & Hit-Test"]
    Prox --> Pass{"Inside Pill Bounds?"}
    Pass -- "No" --> ClickThrough["WS_EX_TRANSPARENT = true (Browser Tabs Untouched)\nCheck <= 60px Ferrofluid Pull"]
    Pass -- "Yes" --> Interactive["WS_EX_TRANSPARENT = false -> HoverPeek / Tab Dispatch"]
    ClickThrough --> Anim{"Physics Settled & Silent?"}
    Interactive --> Anim
    Anim -- "Yes" --> ZeroFps["0fps Event-Driven Sleep (< 0.5% CPU)"]
    Anim -- "No" --> HighFps["Ramp up to 120fps SkiaSharp Frame Render"]
```

---

## Keyboard Shortcuts & CLI

All hotkeys can be customized under **Preferences → Behavior & Shortcuts**.

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + Alt + Space` | Open **Spotlight Command Bar** (`apps`, `math`, `units`, `timer`, `? AI`) |
| `Ctrl + Alt + S` | **Region Screenshot** (copies & saves to Clipboard History) |
| `Ctrl + Alt + O` | **Region Offline OCR** (`Windows.Media.Ocr`) |
| `Ctrl + Alt + C` | **Eyedropper Color Picker** (`#RRGGBB` + color swatch card) |
| `Esc` / Outside Click / `×` | Collapse expanded panel to compact pill |

Run the built-in 15-second showcase tour (ideal for screen recording & previews):
```powershell
.\AuraIsland.exe --demo
```

---

## Coding Agent Telemetry (`127.0.0.1:47890`)

Enable **Preferences → AI & Agents → Connect Claude Code** to safely back up `~/.claude/settings.json` (`settings.json.auraisland-backup`) and register local HTTP hooks, or send events directly from custom scripts/CI runners using your DPAPI-generated `X-Aura-Token`:

```powershell
curl -X POST http://127.0.0.1:47890/event `
  -H "Content-Type: application/json" `
  -H "X-Aura-Token: <YOUR_TOKEN_FROM_PREFERENCES>" `
  -d '{"agent":"Codex","status":"permission_required","tool":"Bash","message":"Run dotnet publish","request_id":"req-1"}'
```

Supported statuses: `working` (green), `permission_required` (amber with inline **Allow / Deny** buttons blocking until your decision), `done` (emerald checkmark), `error` (red), and `idle`.

---

## Building & Releasing from Source

### Prerequisites
- Windows 10 (19041+) or Windows 11 (`x64`)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Local Build, Test & Portable Publish
```powershell
dotnet restore AuraIsland.sln
dotnet build AuraIsland.sln --configuration Release --no-restore
dotnet test tests/AuraIsland.Tests/AuraIsland.Tests.csproj --configuration Release --no-build
dotnet publish src/AuraIsland.App/AuraIsland.App.csproj -c Release -r win-x64 --self-contained true -o dist
```

### Automated GitHub Release Pipeline
Pushing any `v*` tag triggers [`.github/workflows/release.yml`](.github/workflows/release.yml), which builds `Release`, runs all unit tests, publishes a self-contained `AuraIsland.exe`, computes `SHA256SUMS.txt`, and creates a GitHub Release automatically:

```powershell
git tag v1.0.0
git push origin v1.0.0
```

> **Windows 11 Smart App Control Note:** Unsigned local executables are blocked when Smart App Control is set to Enforced mode. To sign releases with a Trusted Root code-signing certificate, either run `.\scripts\Sign-Release.ps1 -Thumbprint "<CERT_SHA1>"` locally or add `WINDOWS_CERT_PFX_BASE64` and `WINDOWS_CERT_PASSWORD` secrets in GitHub Actions so `release.yml` signs `AuraIsland.exe` automatically.

---

<div align="center">
  Developed by <strong>AKASH PATTANAYAK</strong>
</div>
