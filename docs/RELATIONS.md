# FANZi by Ionity — Relations Map

Every cross-tab, cross-studio and feature-to-service relation in the app, in one place.
© Ionity Global (Pty) Ltd — proprietary, not open source. Source of truth:
`src/Fanzi.FanControl/ViewModels/V9FlagshipEnhancements.cs` (router) and
`src/Fanzi.FanControl/ViewModels/OmniSuiteViewModel.cs` (studio breadcrumbs).

## 1. Tab index map (`SelectedTabIndex`)

| # | Tab | Localized key | Backdrop |
|---|-----|---------------|----------|
| 0 | Dashboard | `TabDashboard` | `backdrop-dashboard.png` |
| 1 | Fans | `TabFans` | `backdrop-fans.png` |
| 2 | Sensors | `TabSensors` | `backdrop-sensors.png` |
| 3 | RGB | `TabRgb` | `backdrop-rgb.png` |
| 4 | Tasks | `TabTasks` | `backdrop-tasks.png` |
| 5 | Network | `TabNetwork` | `backdrop-network.png` |
| 6 | Power | `TabPower` | `backdrop-power.png` |
| 7 | Cleaner | `TabCleaner` | `backdrop-cleaner.png` |
| 8 | Tools | `TabTools` | `backdrop-tools.png` |
| 9 | Bench | `TabBench` | `backdrop-bench.png` |
| 10 | Alerts | `TabAlerts` | `backdrop-alerts.png` |
| 11 | Settings | `TabSettings` | `backdrop-settings.png` |

## 2. Relation router — `JumpRelation(target)`

All seven tab view-models (`RgbControl`, `TaskManagerVm`, `NetworkManagerVm`, `PowerMonitorVm`,
`SystemCleanerVm`, `ToolsVm`, `BenchVm`) share one `RelationJumpCallback`, wired in
`WireV9CrossTabRelationsAndMarioAudio()`. Every jump plays the Mario `pipe` sound.

| Target format | Effect |
|---------------|--------|
| `tab:<0-11>` | Switch to that tab |
| `net:app:<exe>` | Open Network → Traffic & NetLimiter, pre-fill the app to cap, refresh the running-app dropdown |
| `net:sec:<n>` | Open Network and select sub-section `n` (0 Traffic & NetLimiter, 1 Network Advisor, 2 Wi-Fi/BT/All Connections) |
| `tools:sec:<id>` | Open Tools and select studio section `id` |
| `studio:<key>` | Open an Omni studio (right-hand pullout) |

## 3. Tab ↔ tab relations

| From | Relation chips shown |
|------|----------------------|
| Network | Tasks & Processes · Power & Stay-Awake · Flush DNS (Cleaner) · OS Network Repair (Tools) |
| Cleaner | Folder-Tree (Large Files) · RAM Hogs (Tasks) · Compact Hiberfil (Power) · Disk S.M.A.R.T. & Repair |
| Tasks | Cap Selected in NetLimiter (Network) |
| Tools (Storage) | System Cleaner · Network & NetLimiter · Power & Sleep · Tasks & RAM |
| Power | Stay-Awake detector → Tasks / Network |
| RGB, Bench | Cross-jump callbacks via the same router |
| AEDi co-pilot sidebar | Direct jump chips to all 12 tabs |

## 4. Omni studio breadcrumbs (`ActiveRelationBreadcrumb`)

| Studio key | Relation |
|------------|----------|
| `net-pcap` | Network & NetLimiter ↔ RF Signal ↔ Firewall / Proxy |
| `phone-lab` | Power & Sensors ↔ Zero-Root ADB ↔ Shizuku Bridge |
| `phone-terminal` | Tasks & Tools ↔ ADB Shell ↔ Workspace Folders |
| `vault-files` | Cleaner & Tools ↔ AES-256 Vault ↔ LAN Quick Share |
| `ble-gatt` | Sensors & USB Debug ↔ BLE 5.x GATT ↔ IoT Hardware |
| `focus-lockout` | Alerts & Settings ↔ Process Enforcement ↔ Schedule |
| `antivirus-proxy` | Alerts & Network ↔ Threat Repo ↔ Proxy / Hosts Guard |
| `sleep-clipboard` | Power & Tasks ↔ Stay-Awake Detector ↔ Native Clipboard |
| `radios-display` | Network & Settings ↔ Wi-Fi/BT Radios ↔ Resolution & Scale |
| *(default)* | Unified Core Workspace ↔ Automated Studio Engine |

## 5. Feature ↔ setting ↔ service relations

| Feature | Setting (`AppSettings`) | Service / control |
|---------|-------------------------|-------------------|
| Universal language | `LanguagePreference` (`auto` or ISO code) | `LocalizationService` → every `Loc.*` binding |
| Mario sound FX | `MarioSoundEnabled`, `MarioHoverCoinEnabled`, `MarioSoundPack`, `MarioSoundVolume` | `MarioSoundService` (`Assets/Sfx/smb_*.wav`) |
| Mouse aura | `MouseFollowAuraEnabled` | `MouseSensingAuraControl` |
| Border line | `NeonFrameStyle`, `BorderCustomColorHex`, `NeonFrameGlowIntensity` | `NeonRgbEdgeFrame` |
| Thermal frame | `ThermalFrameEnabled` | `ThermalFrame` |
| Safety guard | `SafetyGuardEnabled`, `MinFanFloorPercent`, `BoardSafetyCeilingC` | hardware monitor + fan curve engine |
| Auto-profiles | `AutoProfilesEnabled` | game/process detector → fan + RGB + power + NetLimiter |
| Global board RGB | `GlobalAnyBoardSyncEnabled` | OpenRGB / MAXSUN / Dynamic Lighting |
| Floating ball / overlay | `OverlayBallMode`, `OverlayCompact` | `MiniOverlayWindow` |
| Clipboard | history in `%APPDATA%\FANZI\clipboard_history.json` | `SystemControlHubService` |
| Telemetry (opt-in) | `LocalTelemetryLogsEnabled`, `ShareTelemetryWithFirebase` | `TelemetryLogService` |

## 6. Localization relations

`LocalizationService.Instance` is exposed as `MainWindowViewModel.Loc`. Raising `PropertyChanged("")` on a
language switch refreshes every bound label at once — titlebar badge, Gear dropdown, Settings card, HUD tiles,
12 tab headers, AEDi chips and child-studio titles. Windows culture → supported code mapping lives in
`ResolveCultureToSupportedCode`.

## 7. Distribution relations

| Channel | File | Signed by |
|---------|------|-----------|
| Microsoft Store | `dist/msstore/FANZi-by-Ionity-v9.0.3.0-win-x64.msix` (19 resource languages, `asInvoker`, no `allowElevation`) | Microsoft Store certificate |
| Direct download | `dist/FANZi-by-Ionity-Setup-v9.0.0-win-x64.exe` | Ionity Global code-signing certificate |
| Privacy policy | https://ionity.co.za/fanzi-privacy/#privacy-policy | — |
