# Microsoft Store Submission Kit — FANZi IO-nity (Version 1.0.0)

Everything needed to publish **FANZi IO-nity** to **Microsoft Partner Center** (`https://partner.microsoft.com/dashboard`).

---

## 1. Choose Your Partner Center Submission Path

Microsoft Store accepts **two** desktop submission formats — pick whichever fits your Partner Center product best:

### Option A: MSIX Package (Recommended — Free Microsoft Store Code Signing!)
Microsoft Store signs uploaded `.msix` packages automatically with Microsoft's trusted Store certificate (no paid EV certificate needed) and handles seamless installs/updates.

1. In **Partner Center** → **Apps and games** → **New product** → reserve the app name **`FANZi IO-nity`**.
2. Open **Product management → Product Identity** and copy:
   - **Package/Identity/Name** (e.g., `IonityGlobalPtyLtd.FANZiIO-nity`)
   - **Package/Identity/Publisher** (e.g., `CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX`)
   - **Package/Properties/PublisherDisplayName** (e.g., `Ionity Global (Pty) Ltd`)
3. Run the packaging script with your real Partner Center identity values:
   ```powershell
   .\packaging\msstore\package-msix.ps1 `
       -PackageName "<YOUR_PACKAGE_IDENTITY_NAME>" `
       -Publisher "<YOUR_PUBLISHER_CN>" `
       -PublisherDisplayName "Ionity Global (Pty) Ltd" `
       -StoreVersion "1.0.0.0"
   ```
4. Upload `dist\msstore\FANZi-IO-nity-v1.0.0.0-win-x64.msix` under **Submission → Packages** in Partner Center. *(Do NOT pass `-TestSign` for Store upload — Partner Center signs it automatically.)*

### Option B: Classic Win32 EXE / Installer Link (Zero MSIX Elevation Friction)
Because FANZi reads hardware thermal sensors & fan controllers via LibreHardwareMonitor / PawnIO kernel drivers (`requireAdministrator`), if Partner Center flags the MSIX `allowElevation` restricted capability, you can submit FANZi as a **Win32 (EXE/MSI) Store app** in Partner Center by pointing directly to your GitHub Release installer URL (`FANZi-IO-nity-v...-Installer-win-x64.exe`).

---

## 2. Store Listing Copy (Ready to Paste)

- **App Name**: `FANZi IO-nity`
- **Category**: `Utilities & tools` → `System utilities`
- **Pricing**: `Free` for 1 month, then scheduled price change (`01/20/2027`) to **`2.99 USD`** (South Africa override: **`39.00 ZAR`**) — No ads · Proprietary Software — All Rights Reserved © Ionity Global (Pty) Ltd
- **Short Description**:
  > AI thermal intelligence, smart fan curves, liquid cooling pump guard, RGB lighting studio, and real-time hardware monitoring for Windows.
- **Full Description**:
  > FANZi IO-nity by Ionity Global (Pty) Ltd is a free, ad-free, low-overhead thermal intelligence and hardware command center for Windows.
  >
  > **Key Features**
  > - **AEDi Autopilot & AI Thermal Coach**: Learns your PC's thermal behavior, forecasts temperatures 30 seconds ahead, and automatically balances acoustic quietness with cooling performance.
  > - **Interactive Fan Curve Studio**: Drag-and-drop CPU/system fan curves with presets (Silent, Balanced, Performance, Full) and live thermal tracking.
  > - **Liquid Cooling Pump Guard**: Protects AIO and custom-loop pumps automatically—never throttles protected pump headers and alerts immediately on coolant spikes or pump stalls.
  > - **Live Thermal Heatmap & Sensors**: Per-core CPU temperatures, GPU core/hotspot/VRAM, clocks, voltages, and power telemetry in real time.
  > - **RGB Studio & App Coexistence**: Unified OpenRGB lighting control with Smart Ambient scenes, Typing FX, and peaceful per-device sharing with vendor apps and Windows Dynamic Lighting.
  > - **Thermal Bench & System Tools**: Repeatable all-core cooling benchmark with grading, plus disk optimiser, drive health, task/network/power monitors, and a customizable floating Mini Overlay.
  > - **Privacy-First**: Zero ads, zero tracking, zero mandatory accounts. All sensor history and settings stay locally on your PC.
- **What's New in Version 9.0.0**:
  > Flagship v9.0.0 release of FANZi by Ionity: Signature Light Blue & Custom RGB running perimeter tracer, top-right Quick Settings & About Gear, Floating Ball Form overlay (1-click expand, minimize button & inline settings), 100% automated zero-lock Native Clipboard with smart Markdown/CSV transforms & Privacy Guard, Dual-Sensor CPU+VRM cooling safety guard, Universal Any-Board RGB sync, and 1-click automation dropdowns + carousels across all 12 tabs.
- **Search Terms (7 max)**:
  `fan control`, `hardware monitor`, `cpu temperature`, `rgb control`, `gpu temp`, `cooling benchmark`, `pc telemetry`
- **Privacy Policy URL**:
  `https://ionity.co.za/fanzi-privacy/#privacy-policy`
- **Support / Website URL**:
  `https://ionity.co.za/software/#fanzi`

---

## 3. Notes for Certification (Paste into Partner Center — `allowElevation` Removed!)

> FANZi by Ionity v9.0 is a desktop hardware monitoring, thermal telemetry, fan curve, and RGB lighting utility for Windows 10/11.
>
> **Resolution of 10.6.3 Capabilities (`allowElevation` removed)**:
> Per certification feedback, the restricted `allowElevation` capability has been completely removed from `AppxManifest.xml` (only standard Desktop Bridge `runFullTrust` is declared), and the application manifest now runs cleanly at standard user level (`asInvoker`) with zero UAC elevation required to launch or use the app.
>
> **Testing instructions**:
> 1. Launch FANZi by Ionity directly from the Start Menu (launches immediately as standard user — no login and no UAC prompt).
> 2. Inspect Dashboard (live CPU/GPU/RAM/Health gauges, AEDi Autopilot & Quick-Start Carousel), Fans, Sensors, RGB Studio, Network, Power, Cleaner, Tools (automated Live Clipboard, TreeSize, 7-Zip), Thermal Bench, and Settings.
> 3. Click `Gear ▾` → `▣ Overlay` or `● Ball` to test the floating desktop telemetry card and 1-click expandable Ball Form.

---

## 4. Automated CLI Publishing (Optional)

Once your Partner Center app is created and you have Partner Center API credentials (Tenant ID, Client ID, Seller ID), you can publish updates directly from the command line with Microsoft's official Store CLI:

```powershell
winget install Microsoft.StoreDeveloperCLI
msstore reconfigure
msstore init
msstore publish dist\msstore\FANZi-IO-nity-v1.0.0.0-win-x64.msix
```
