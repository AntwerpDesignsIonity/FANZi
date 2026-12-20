# FANZi — Fan Telemetry & Control

<p align="center">
  <img src="src/Fanzi.FanControl/Assets/ionity-logo.png" alt="FANZi Logo" width="160"/>
</p>

<p align="center">
  <strong>Professional fan-speed telemetry, CPU/GPU temperature monitoring, and RGB lighting control</strong><br/>
  Built with .NET 10 + Avalonia UI · Developed by <a href="https://ionity.global">Ionity Global (Pty) Ltd</a>
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows-blue?logo=windows"/>
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet"/>
  <img alt="License" src="https://img.shields.io/badge/license-MIT-green"/>
  <img alt="Version" src="https://img.shields.io/badge/version-4.6.0-green"/>
</p>

<p align="center">
  <a href="https://get.microsoft.com/installer/download/9mw490nddhh6?referrer=appbadge" target="_self">
    <img src="https://get.microsoft.com/images/en-us%20dark.svg" width="200" alt="Get FANZi IO-nity from the Microsoft Store"/>
  </a>
</p>

---

## Table of Contents

- [Overview](#overview)
- [Features](#features)
- [Requirements](#requirements)
- [Quick Start](#quick-start)
- [Installation](#installation)
- [Usage](#usage)
- [RGB Lighting Effects](#rgb-lighting-effects)
- [Fan Profiles](#fan-profiles)
- [Email Notifications](#email-notifications)
- [Project Structure](#project-structure)
- [Architecture](#architecture)
- [Contributing](#contributing)
- [License](#license)

---

## Overview

**FANZi** (Fan + Zi) is a desktop application for real-time hardware telemetry and fan management. It reads CPU and GPU sensor data via [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor), lets you set individual fan channel speeds, and drives RGB lighting across all [OpenRGB](https://openrgb.org)-compatible devices with a rich built-in effects engine.

The UI is built with [Avalonia](https://avaloniaui.net/) so the rendering layer is cross-platform; however, **hardware sensor access (fan control, temperature readings) requires Windows**, where LibreHardwareMonitor has full kernel-level support.

---

## Features

| Category | Details |
|---|---|
| 🌡️ **Temperature Monitoring** | CPU package, average, and hotspot temperatures; GPU core & hotspot temps |
| ⚡ **Load & Clock Tracking** | CPU total load %, per-core readings, average clock MHz, package power (W) |
| 🎮 **GPU Telemetry** | GPU load %, core clock MHz, power draw, VRAM usage |
| 🌀 **Fan Telemetry** | Per-channel RPM display for all fans detected by LibreHardwareMonitor |
| 🎛️ **Fan Speed Control** | Set any controllable fan channel to a specific % via software PWM |
| 💾 **Fan Profiles** | Save/load named profiles with per-channel percentages and warning thresholds |
| 🌈 **RGB Lighting** | 9 built-in lighting effects, 12 preset themes, per-channel colour pickers |
| 🔔 **Email Alerts** | SMTP-based notifications when CPU temperature exceeds a configurable threshold |
| 🖥️ **Cross-Platform UI** | Avalonia renders on Windows, macOS, and Linux (hardware monitoring on Windows only) |
| 🎨 **RGB Studio (v4)** | Colourful effect / theme / swatch buttons, AI colour harmony, device cards with Identify, deep hardware scan |
| 🤖 **AEDi Lighting AI (v4)** | Describe-a-mood lighting, Smart Ambient, Thermal Guardian alert, Night dimming, AEDi suggest — all offline |
| ▣ **Overlay Studio (v4)** | Switchable rows incl. RAM and network ↓/↑, 80–160 % size, 8 accents incl. RGB Sync, snap to corners |
| ⏱ **Live heartbeat (v4)** | Dashboard, Tasks, Network, Power and the overlay update together, in place — no list flicker |
| ⌨ **Typing FX (4.3)** | Keystrokes become light: Ripple, Pulse, Line, Area, Fireworks, Typewriter, Matrix rain, Typing heat — on the keyboard where you hit the key and across RAM, GPU, strips and mouse |
| 🔥 **Thermal Bench (4.3)** | Repeatable all-core cooling benchmark with a 0–100 score, grade, fan-lag / recovery metrics, run history and CSV export |
| ▤ **RAM lighting that sticks (4.3)** | ENE DRAM mirrored on two SMBus ports is driven exactly once, SMBus writes are rate-limited, and **Re-sync RAM** recovers a stuck controller without a reboot |

### What's new in v4.6.0

**AEDi Autopilot — one switch for cooling.** A card at the top of the Dashboard with one switch and one choice
(*Quiet / Balanced / Cool*). While it is on, AEDi works out what the PC is doing — idle, everyday use, gaming, heavy work,
quiet hours (22:00 – 07:00), or a part close to its limit — picks the matching fan curve, and drives the CPU fan **and the
system fans** (which were manual-only before) from the combined CPU + GPU heat. Scenes need 20 s to change, duties are
slew-limited, and a part at 90 °C (CPU) / 88 °C (GPU) gets full airflow at once. A pump is never driven; headers the BIOS
owns are only watched, with a one-click *Let Autopilot set them*. Off hands every fan back. Off by default.

**Side bar.** The AEDi side bar (search, quick ping, Google profile) minimises into a 44 px rail with the » button in
its header; « brings it back. The choice is saved.

**RGB that looks after itself.** The RGB tab opens in a Simple view for everyone: on / off, Auto, Take over,
brightness and themes. Effects, colour sliders, RAM / SMBus options, OpenRGB port and endpoint, zones and the hardware
scan are behind the Advanced switch. **Take over** (on by default) closes other lighting-only apps — Aura, Mystic Light,
RGB Fusion, Polychrome, SignalRGB, RAM vendor tools — for the Windows session so FANZi's colours are not overwritten,
then rescans. Suites that also run fans, pumps or peripherals (iCUE, NZXT CAM, L-Connect, Armoury Crate, MSI Center,
Gigabyte Control Center, Synapse, G HUB …) are never closed automatically. One attempt a minute, three per app, then
the banner asks. New installs start with Auto on.

**Sign in with Google out of the box.** Official builds carry the FANZi Desktop OAuth client, so no `google_oauth.json`
has to be fetched by the user. To build with it, save the client JSON (Google Cloud console → Download JSON) as
`google_oauth.json` next to `FANZI.slnx` (git-ignored); CI writes it from the `GOOGLE_OAUTH_JSON` repository secret.

**Fixed**

| Fault | Cause | Fix |
|---|---|---|
| ~350 "Anomaly detected" alerts a day on a healthy PC | 2.5σ of the last minute: on a steady system (σ ≈ 0.2 °C) any 1 °C step was a "spike", every BIOS curve step an "unusual fan speed" | A spike is ≥ 12 °C above the baseline at ≥ 70 °C for 3 polls; fan-speed changes are no longer reported, only a stall or a fan slowing while hot |
| Zero-RPM curve made the fan jump to 100 % | 0 RPM at 0 % duty counted as a fan stall (critical ⇒ full speed) | A fan stopped on purpose is not a stall; a stall needs 3 polls |
| "Game Mode" permanently on | Steam, Battle.net, Epic, EA, Ubisoft, GOG and Riot launchers were listed as games | Launchers removed; editors / OBS / Java count only with GPU load |
| Game session always "0 min"; Game Mode never ended | The clock restarted on every 5 s scan; exit needed the CPU under 50 °C | The clock runs; the session ends when the game is gone and the GPU is quiet |
| E-mail alerts stopped after every restart | SMTP host / port / user / password were never saved | Saved in settings; the password through Windows DPAPI (never clear text) |
| A cleared alert address came back; mails to an empty address | Clearing the box was not saved and "configured" stayed true | Saved, and e-mail is off without an address |
| Anomaly banner stayed after switching detection off | Only cleared while detection was on | Cleared |
| A fatal crash left fans at their last duty | Only the normal exit path handed fans back | CrashGuard hands every channel back before the restart |
| AEDi search opened the wrong tab ("settings" → Alerts, "email alerts" → Bench); most quick commands matched nothing | Tab numbers predated the Bench tab; quick commands were compared with the wrong field | Correct tab numbers; commands resolve by title |
| `build.ps1` did not parse in Windows PowerShell 5.1 | UTF-8 dashes read as ANSI closing quotes | ASCII-only script |
| Unit tests wrote "test storm" errors into the user's real FANZi log | AppLog's default directory was the live %APPDATA% folder | Test host logs to a temp folder |

**Updated**: Avalonia 11.3.23 (DataGrid 11.3.13), CommunityToolkit.Mvvm 8.4.2, test SDK 18.12.0. Avalonia 12 is a breaking
major and is not part of this release.

### What's new in v4.5.1

- **Update now.** Settings → Updates: *Check now* asks GitHub for the latest release; *Update now* downloads the Windows build,
  checks it against the release's `SHA256SUMS.txt`, replaces the program file in place and restarts FANZi (settings, profiles and
  AEDi data are kept; the fans go back to automatic during the restart). A download that has no published checksum, or does not
  match it, is not installed. macOS / Linux: the button opens the download page.
- **Automatic update check can be switched off** (Settings → Updates). The title-bar badge now opens that card.
- **Proprietary license.** FANZi IO-nity is proprietary software owned by Ionity Global (Pty) Ltd (All Rights Reserved, NOT open source); see [LICENSE](LICENSE) and
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Fixed: *Open overlay settings* jumped to the Alerts tab instead of Settings.

### What's new in v4.5.0

- **AIO pumps are detected and protected.** A channel is a pump when its name says so (`Pump`, `AIO_PUMP`, `W_PUMP+`), when it is
  a USB liquid cooler, when its RPM looks like one (fast, flat, well above the fans) or when you say so in the row's **role**
  picker. A pump is read-only by default and stays on the BIOS / device curve; AI Auto-Fan, profiles and the dashboard slider never
  drive it. Earlier versions could pick the pump as "the CPU fan" (the fastest-spinning channel) and run the fan curve on it.
  Switch protection off (Fans tab → Pump protection) to set it yourself — then it is held between 60 % and your cap.
- **System fans are visible and controllable as a group.** The HUD shows system-fan speed next to the CPU fan, the dashboard
  cooling card lists every channel, and the Fans tab has a **System fans** slider with Apply, plus **Apply all** and **All to
  Auto**. A locked row says why (BIOS control / pump protection / read-only hardware) with an **Unlock** button where it applies.
- **RGB coexists with the motherboard / RAM vendor app.** RAM sticks and onboard LEDs sit on the board's SMBus, which tolerates one
  writer. When the lighting part of a vendor suite (Aura / LightingService, Mystic Light, RGB Fusion, Polychrome), iCUE,
  SignalRGB or a RAM maker's tool is running, FANZi now leaves that bus alone — OpenRGB is started with its SMBus RAM / board detectors off and nothing is written to
  those devices — and lights the rest (keyboard, mouse, GPU, hubs, monitor). FANZi never closes another app on its own. RGB tab →
  *RAM / onboard lighting owner*: Automatic, always the vendor app, or FANZi.
- **Zone segments.** Per-zone control gains an on/off switch, 1–8 segments, patterns (Solid, Gradient, Alternate, Chase, Mirror),
  reverse, a second colour, brightness and speed per zone, *Copy to all* and *Reset segments*. Saved per zone.
- **Apply / Revert, Simple view, Auto.** *Instant* shows every change at once; *Use Apply* holds changes until **Apply** (Revert
  drops them). *Simple* view keeps Auto, effects, colours and themes; *Advanced* shows everything (upgrades stay on Advanced).
  **Auto** is one switch for Smart Ambient + night dimming + the overheat alert.
- **Calmer AEDi lighting.** Scenes hold for a dwell time and release with hysteresis instead of flapping at a threshold, a short
  alt-tab does not drop the game scene, scene changes cross-fade, and night dimming fades in over 45 minutes.
- **WISP inside FANZi.** [WISP — Aura Wisp](https://ionity.digital/#wisp) is now an additional Ionity application on the Tools tab
  (**Ionity apps**): FANZi finds the installed or portable WISP, shows its version and whether it is running, and gives you one
  **Launch WISP** button (plus *Get WISP* / *Locate WISP.exe…* when it is not installed). WISP mirrors the aura onto the case through
  the very OpenRGB server FANZi runs, so the two now sit together.
- **Unseen WISP monitor.** A 10-second background check with no UI of its own notices when WISP starts, stops or crashes and logs it;
  with **Keep WISP running** on, FANZi quietly starts it again (45 s back-off, remembered in `%APPDATA%\FANZI\wisp-keep.flag`).

### What's new in v4.4.0

- **AEDi Cooling Fingerprint (new AI).** FANZi learns your cooler's thermal resistance - how many °C each extra CPU watt costs
  (K/W) - from normal use, per fan-speed band, so room temperature and the BIOS fan curve don't fool it. Dust, a clogged filter,
  drying thermal paste or a tired AIO raise that number slowly; AEDi tracks the trend and forecasts *"clean the cooling in ~N
  days"*. Fan tachometers are fingerprinted too: a fan that spins ≥ 15 % slower at the same duty is flagged for bearing wear or a
  blockage. Learned locally in `%APPDATA%\FANZI\ai`, nothing leaves the PC. Dashboard → AEDi Cooling Fingerprint.
- **AEDi Self-Doctor (auto-debugging).** Every 30 s FANZi checks itself - sensors, fans, RGB link, MAXSUN Sync service, memory,
  window responsiveness and the error log - and repairs what it safely can: reopens the sensor driver, reconnects lighting, restarts
  MaxsunSyncService, compacts memory. Error storms save a diagnostics bundle (logs, crash logs, redacted settings) to
  `Documents\FANZi\Diagnostics` automatically. Dashboard → Self-Doctor, with *Run checks now* and *Save diagnostics*.
- **RAM through MAXSUN Sync.** On boards with MAXSUN Sync, RAM (and the MAXSUN board LEDs) are driven through MaxsunSyncService and
  the ENE HAL - the same path MAXSUN's own utility uses - and OpenRGB keeps off the DRAM SMBus controllers, so sticks never see two
  bus masters. Other PCs are unchanged.
- **Use BIOS fan settings** (Fans tab, on by default): fans on motherboard headers follow your BIOS Smart Fan curve; FANZi reads
  them. GPU and fan-hub channels stay controllable.
- **Installer upgrades in place.** It finds the installed FANZi (any folder), closes it gracefully, replaces the files and keeps
  your settings, profiles and AEDi data.

### What's new in v4.3.3

- **RAM drives through SMBus port 0.** When both PIIX4 ports read the sticks correctly, FANZi now picks port 0 - the port a clean
  OpenRGB detection registers the DIMM controllers on (AMD FCH 1022:790B). 4.3.2 picked port 1, whose copies don't reach the sticks
  on boards like the MAXSUN MS-iCraft X870M (Patriot DDR5 RGB in A2 / B2, ENE 0x71 / 0x73). Slots are never assumed: FANZi uses the
  addresses OpenRGB detects and the slot names Windows reports.
- **Sticks still frozen?** ENE controllers locked up by an older version (two ports writing at once) ignore every colour until they
  lose power: shut down, switch the PSU off for 30 s, then start again. A Windows restart is not enough.

### What's new in v4.3.2

- **RAM lighting fixed.** On AMD boards OpenRGB lists every ENE DRAM stick twice — once per SMBus host port (PIIX4 0 and 1) at the
  same address. 4.2 and earlier streamed colours through both entries; two host ports writing into one ENE controller corrupt its
  register pointer and the stick ignores every colour until a power-cycle (and reads back 0 / 249 / 257 LEDs). 4.3 drives one entry
  per stick through one host port per adapter (`SmbusMirrorResolver`), rate-limits SMBus devices to 5 fps, skips unchanged frames and adds **Re-sync RAM** plus a
  **Try SMBus port N** override in the RGB tab.
- **Typing FX.** Eight keystroke-reactive styles rendered per LED at 30 fps. The keyboard uses true key positions (OpenRGB LED names
  / matrix map, with an ANSI layout fallback); with *All devices* on, RAM, GPU, strips, mouse and monitor receive the same animation
  mapped onto their own LEDs. Only key *codes* are polled (GetAsyncKeyState); nothing is logged or sent.
- **Bench tab.** Baseline → all-core load → cooldown, sampled from FANZi's own monitor, scored 0–100 with a plain-language verdict,
  before/after comparison, session history and CSV export. Stops itself at 95 °C.

### What's new in v4.0.0

- **RGB Studio** — the RGB tab is rebuilt: a rotating rainbow orb, outlined cards and buttons painted in their own colours.
- **AEDi Lighting AI** — type a mood ("calm ocean", "fast cyberpunk party", "south africa"), or let Smart Ambient follow
  idle / work / gaming / heat. Thermal Guardian (on by default) flashes every device red when the CPU reaches 92 °C or the GPU 86 °C.
- **Deep scan** — explains exactly which RGB hardware FANZi can and cannot reach and why (RAM sticks vs ENE controllers,
  fan headers vs ARGB controllers, motherboard support, PawnIO, unclaimed USB RGB devices).
- **Overlay Studio** — Settings → Overlay Studio, or right-click the overlay. Title-bar **▣ Overlay** button, Ctrl+O, tray menu.
- **Outlined tabs** and **one synced update cycle** for every live panel.

---

## Requirements

### Runtime
| Requirement | Minimum |
|---|---|
| Operating System | Windows 10 / 11 (64-bit) for full hardware control |
| .NET Runtime | [.NET 10](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) |
| OpenRGB *(optional)* | [OpenRGB](https://openrgb.org) with SDK Server enabled (port 6742) |

### Build
| Tool | Version |
|---|---|
| .NET SDK | 10.0 or later |
| IDE | Visual Studio 2022+, JetBrains Rider, or VS Code with C# extension |

> **Admin rights:** LibreHardwareMonitor requires elevated privileges to read hardware sensors on Windows. Run FANZi as Administrator for full fan-control capability.

---

## Quick Start

```bash
# Clone the repository
git clone https://github.com/AntwerpDesignsIonity/FANZi.git
cd FANZi

# Run directly (Release mode)
dotnet run --project src/Fanzi.FanControl/Fanzi.FanControl.csproj --configuration Release
```

Or use the pre-made launchers in the `launchers/` directory:

| OS | Launcher |
|---|---|
| Windows | `launchers\FANZI-Windows.bat` |
| macOS | `launchers/FANZI-Mac.command` |
| Linux | `launchers/FANZI-Linux.sh` |

---

## Installation

### Option 1 — Run from Source

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
2. Clone this repository.
3. Open a terminal in the repository root and run:
   ```bash
   dotnet run --project src/Fanzi.FanControl/Fanzi.FanControl.csproj --configuration Release
   ```

### Option 2 — Build a Self-Contained Executable (Windows)

```bash
dotnet publish src/Fanzi.FanControl/Fanzi.FanControl.csproj \
  -c Release \
  -r win-x64 \
  --self-contained true \
  -o ./publish
```

The output in `./publish/` contains a single folder you can copy anywhere and run.

### Option 3 — Open in Visual Studio / Rider

1. Open `FANZI.slnx` in Visual Studio 2022+ or JetBrains Rider.
2. Set `Fanzi.FanControl` as the startup project.
3. Press **Run** / **F5**.

---

## Usage

### Main Dashboard

On launch, FANZi polls all available hardware and displays:

- **CPU card** — package temp, average temp, hotspot, load %, clock MHz, package power, core voltage
- **GPU card** — core temp, hotspot temp, load %, clock MHz, power, VRAM used/total
- **Fan Channels panel** — one row per detected fan with current RPM and a % slider
- **Profiles panel** — tabbed list of saved profiles

### Controlling Fan Speed

1. Locate the fan channel you want to adjust in the **Fan Channels** panel.
2. Drag the slider or type a percentage into the numeric field.
3. Click **Apply** to commit the change to the hardware.
4. Click **Auto** to return the channel to motherboard-managed (automatic) control.

### Fan Profiles

1. Click **+ Add Profile** to create a new named profile.
2. Fill in:
   - **Name** — human-readable label
   - **CPU Fan %** — desired speed for the CPU fan
   - **Warning threshold °C** — temperature at which an email alert fires
   - **Email** — destination address for thermal alerts
   - **Per-channel %** — individual overrides for each detected fan channel
3. Click the profile tab to make it active; the percentages are applied automatically on startup.
4. Settings persist to `%APPDATA%\FANZI\settings.json`.

---

## RGB Lighting Effects

FANZi's built-in effects engine runs at 30 fps and drives all OpenRGB-connected devices.

### Effect Types

| Effect | Description |
|---|---|
| **Static** | Solid colour, no animation |
| **Pulse** | Brightness fades in and out (breathing) |
| **Rainbow** | Full HSV hue rotation across all LEDs |
| **ColorWave** | Colour sweeps across devices left-to-right |
| **TemperatureReactive** | Cool blue at idle → red at thermal limit |
| **CpuLoadReactive** | Speed and brightness follow CPU load % |
| **Performance** | Combines load (speed) with temperature (colour) |
| **Strobe** | Rapid flash |
| **DualColorFlash** | Alternates between two user-chosen colours |

### Built-in Theme Presets

| Preset | Effect | Description |
|---|---|---|
| 🌊 Ocean | Pulse | Deep blue breathing |
| 🔥 Inferno | ColorWave | Scorching rainbow wave |
| ❄ Glacier | Static | Ice-cold static glow |
| ⚡ Neon | DualColorFlash | Cyan/magenta dual flash |
| 🌿 Nature | Pulse | Calm green breathe |
| 🌅 Sunset | ColorWave | Orange to purple palette |
| 🌈 Spectrum | Rainbow | Full HSV rainbow cycle |
| 🩸 Blood Moon | Pulse | Deep crimson pulse |
| 🐧 Arctic | Static | Pure static ice white |
| 🌡 Temp Reactive | TemperatureReactive | Colour follows CPU/GPU temperature |
| 🚀 Performance | Performance | Speed + colour follow real load & temps |
| 💡 Strobe | Strobe | Rapid strobe flash |

### Connecting OpenRGB

FANZi targets **OpenRGB 1.0** (SDK server on port **6742**).

1. **Automatic:** open the RGB tab. If OpenRGB is not found, FANZi resolves the current Windows portable zip from [openrgb.org/releases.html](https://openrgb.org/releases.html) (with verified pinned fallbacks, HTTPS only), validates it and installs it to `%LOCALAPPDATA%\FANZI\OpenRGB`, then starts the SDK server. The FANZi installer does the same into `<install dir>\OpenRGB`.
2. **Existing install:** FANZi detects OpenRGB via common paths and the Windows Uninstall / App Paths registry keys. If it still can't find it, use **Locate OpenRGB.exe…** in the RGB tab; the path is saved in settings.
3. **Manual:** download OpenRGB yourself, enable **Settings → SDK Server → Start Server**, then click **Retry** in FANZi.

If installation or connection fails, the RGB tab keeps a banner with the exact error plus **Retry**, **Locate OpenRGB.exe…**, **Open download page** and **PawnIO** buttons. Automatic re-download is attempted at most once every 10 minutes.

**PawnIO:** since 1.0rc2, OpenRGB needs the [PawnIO](https://pawnio.eu) driver and Administrator rights to control RAM and motherboard RGB. FANZi runs as Administrator; when PawnIO is missing the RGB tab shows an **Install PawnIO** button that downloads the signed installer from `github.com/namazso/PawnIO.Setup` (Authenticode-verified, signer `namazso.eu`), runs it silently and restarts OpenRGB so the new devices appear. GPUs on NVIDIA NvAPI I2C work without PawnIO.

### How FANZi drives each device (v3.0)

Each device row in the RGB tab shows how it is controlled:

| Control | Devices | How colours are sent |
|---|---|---|
| **Per-LED** (Direct / Custom) | Motherboards, RAM, LED strips, monitors such as the ViewSonic XG270QG | Switched to the per-LED mode, then every frame goes out with `UpdateLeds`. |
| **Single colour** (Static) | GPUs with no per-LED mode, for example the ZOTAC RTX 30-series | The frame's average colour is written into the Static mode, at most every 120 ms and only when it changes. |
| **Effects only** | Devices that expose no colour mode | Listed, not coloured. |
| **Mirror** (4.3) | The same SMBus controller seen through a second host port | Listed, never written — see *RAM lighting* below. |

**RAM lighting (4.3):** the RGB tab shows a *RAM LIGHTING* line — which SMBus port drives the sticks and how many mirror entries were
skipped. **Re-sync RAM** re-applies Direct mode and re-sends the colour (the fix for "RAM stopped changing colour"); **Try SMBus port N**
flips the automatic port choice if colours still don't land; **Auto** returns to it. SMBus-attached devices receive at most one frame per
200 ms and never an unchanged frame.

Two OpenRGB 1.0 compatibility fixes make this work:

- **Mode packets:** OpenRGB.NET 3.1.1 sends direction `0xFFFFFFFF` for modes without a direction, and OpenRGB 1.0 rejects those packets silently. FANZi sends mode changes itself (`OpenRgbModeWriter`, SDK protocol 4) with direction `0`, and verifies every switch by reading the device back.
- **Server settings:** FANZi starts OpenRGB with a private config (`%LOCALAPPDATA%\FANZI\OpenRGB\config`) that enables `Server → legacy_workaround`. It also turns that flag on in `%APPDATA%\OpenRGB\OpenRGB.json`, keeping a `.fanzi-backup` copy. If a running server still refuses mode changes, FANZi restarts it once with these settings.

**Other RGB software:** SignalRGB, iCUE, Armoury Crate / Aura, MSI Center, RGB Fusion, Razer Synapse, NZXT CAM, G HUB, L-Connect, ZOTAC FireStorm / Spectra and ASRock Polychrome compete for the same hardware. When one is running, the RGB tab names it and offers **Close them**. That button closes those apps and rescans.

**Hardware check:** `$env:FANZI_HARDWARE_TESTS=1; dotnet test tests\Fanzi.FanControl.Tests --filter Category=Hardware` starts OpenRGB and sets every device to red, green and blue. An independent SDK client then confirms what OpenRGB applied, and the results are written to `%TEMP%\fanzi-rgb-live-report.txt`.

**Logs:** FANZi writes a daily log to `%APPDATA%\FANZI\logs\fanzi-yyyyMMdd.log` (kept 7 days), including every OpenRGB download, install and connection attempt. Crash logs are in `%APPDATA%\FANZI\crash-logs`.

---

## Email Notifications

FANZi can send a thermal-alert email when the CPU temperature exceeds the profile's warning threshold.

Configure SMTP settings in the **Profile** panel:
- SMTP Host (e.g. `smtp.gmail.com`)
- SMTP Port (e.g. `587`)
- SMTP Username / Password
- Recipient email address

Click **Send Test Email** to verify your settings before relying on them.

---

## Project Structure

```
FANZi/
├── FANZI.slnx                        # Solution file
├── FANZI.code-workspace               # VS Code workspace
├── README.md                          # This file
├── CONTRIBUTING.md                    # Contribution guide
├── launchers/
│   ├── FANZI-Windows.bat             # Windows launch script
│   ├── FANZI-Mac.command             # macOS launch script
│   └── FANZI-Linux.sh               # Linux launch script
└── src/
    └── Fanzi.FanControl/
        ├── Fanzi.FanControl.csproj   # Project file & NuGet dependencies
        ├── Program.cs                # Entry point
        ├── App.axaml / App.axaml.cs # Avalonia application root
        ├── Assets/                   # Icons and images
        ├── Models/                   # Plain data / record types
        ├── Services/                 # Business logic & hardware access
        ├── ViewModels/               # MVVM ViewModels (CommunityToolkit)
        └── Views/                    # Avalonia XAML views
```

See **[docs/FILE-STRUCTURE.md](docs/FILE-STRUCTURE.md)** for a detailed description of every file.

---

## Architecture

FANZi follows the **MVVM** (Model-View-ViewModel) pattern:

```
Views (AXAML)
   └── bind to ──► ViewModels (CommunityToolkit.Mvvm)
                       └── call ──► Services (interfaces)
                                       ├── HardwareMonitorService  (LibreHardwareMonitor)
                                       ├── OpenRgbService          (OpenRGB.NET)
                                       ├── SettingsService         (JSON persistence)
                                       └── EmailNotificationService (SMTP)
```

See **[docs/WIKI.md](docs/WIKI.md)** for a deeper architectural walkthrough.

---

## Contributing

Contributions are welcome! Please read **[CONTRIBUTING.md](CONTRIBUTING.md)** before submitting a pull request.

---

## License

FANZi IO-nity is proprietary, closed-source software (**NOT OPEN SOURCE**) under the **[Proprietary License](LICENSE)**. Copyright © 2018-2026 Antwerp Designs | **Ionity Global (Pty) Ltd**. All Rights Reserved.

Third-party components and their licences: **[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)**. The FANZi, IO-nity, Ionity and
AEDi names and logos are marks of Ionity Global (Pty) Ltd; the MIT licence does not grant trademark rights.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org)
(applied for - releases are unsigned until the project is approved).

- Committers, reviewers and approvers: [Johan Wilhelm van Antwerp](https://github.com/AntwerpDesignsIonity)
- Signed binaries are built only by GitHub Actions from this repository; every signing request is approved by hand.
- Privacy: this program will not transfer any information to other networked systems unless specifically requested by the user
  or the person installing or operating it. Details: **[https://ionity.co.za/fanzi-privacy/#privacy-policy](https://ionity.co.za/fanzi-privacy/#privacy-policy)** and **[docs/CODE_SIGNING_POLICY.md](docs/CODE_SIGNING_POLICY.md)**.

---

*Built with ❤️ by Johan Wilhelm van Antwerp — Ionity Global*
