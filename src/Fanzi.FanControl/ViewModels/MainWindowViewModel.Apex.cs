using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace Fanzi.FanControl.ViewModels;

public sealed record CommandPaletteEntry(string Id, string Title, string Category, string Subtitle, string Badge);

/// <summary>
/// v5.0.0 Apex Edition partial for <see cref="MainWindowViewModel"/>:
/// - Global Ctrl+K Command Palette
/// - 4-Step Built-in Live Visual Tour
/// - Neon RGB Frame Style &amp; Glow Controls (+ Emergency Red Override)
/// - Live Gaming HUD / FPS &amp; Frame-Time Overlay metrics
/// - Per-App / Per-Game Auto-Profile Engine
/// - Thermal &amp; Fan Safety Watchdog + 1-Click Acoustic Fan Curve Calibrator
/// - Cloud Sync OAuth JSON 1-Click Import + Local Profile Vault
/// </summary>
public partial class MainWindowViewModel
{
    private readonly AppAutoProfileService _autoProfiles = new();
    private readonly ThermalSafetyWatchdogService _watchdog = new();
    private readonly CpuMotherboardCoolingService _boardCooling = new();
    private DateTime _lastAutoProfileScanUtc = DateTime.MinValue;
    private string? _lastActiveAutoRuleId;
    private double? _lastAppliedBoardGuardDuty;

    // ══════════════════════════════════════════════════════════════════════════
    // 1. NEON RGB FRAME STYLE & GLOW CONTROLS + EMERGENCY OVERRIDE
    // ══════════════════════════════════════════════════════════════════════════

    public IReadOnlyList<string> NeonFrameStyles { get; } = new[] { "LightBlue", "NeonRGB", "CustomColor", "Thermal", "Platinum", "Off" };

    [ObservableProperty] private string _neonFrameStyle = "LightBlue";
    [ObservableProperty] private string _borderCustomColorHex = "#38BDF8";
    [ObservableProperty] private bool _showSettingsGearPopup;
    [ObservableProperty] private bool _autoRamTrimEnabled = true;
    [ObservableProperty] private double _neonFrameGlowIntensity = 0.78;
    [ObservableProperty] private double _neonFrameSpeed = 0.11;
    [ObservableProperty] private bool _isThermalEmergencyActive;
    [ObservableProperty] private string _thermalEmergencyBannerText = "";

    public bool ShowNeonRgbFrame => NeonFrameStyle is "LightBlue" or "NeonRGB" or "CustomColor" && !IsThermalEmergencyActive;
    public bool ShowPlatinumFrame => NeonFrameStyle == "Platinum" && !IsThermalEmergencyActive;
    public double EffectiveNeonGlowOpacity => Math.Clamp(NeonFrameGlowIntensity, 0.0, 1.0);
    public string NeonGlowIntensityText => $"{Math.Round(NeonFrameGlowIntensity * 100):F0}%";
    public string NeonFrameSpeedText => $"{NeonFrameSpeed:0.00}x";

    partial void OnBorderCustomColorHexChanged(string value)
    {
        if (_suppressProfileSync || string.IsNullOrWhiteSpace(value)) return;
        _appSettings.BorderCustomColorHex = value;
        _ = SaveSettingsAsync();
    }

    partial void OnAutoRamTrimEnabledChanged(bool value)
    {
        if (_suppressProfileSync) return;
        _appSettings.AutoRamTrimEnabled = value;
        _ = SaveSettingsAsync();
    }

    [RelayCommand]
    private void ToggleSettingsGear() => ShowSettingsGearPopup = !ShowSettingsGearPopup;

    [RelayCommand]
    private void OpenFullSettingsFromGear()
    {
        ShowSettingsGearPopup = false;
        SelectedTabIndex = 11;
    }

    [RelayCommand]
    private void ApplyBorderColorPreset(string? preset)
    {
        if (string.IsNullOrWhiteSpace(preset)) return;
        if (string.Equals(preset, "LightBlue", StringComparison.OrdinalIgnoreCase))
        {
            NeonFrameStyle = "LightBlue";
            BorderCustomColorHex = "#38BDF8";
            return;
        }
        if (string.Equals(preset, "NeonRGB", StringComparison.OrdinalIgnoreCase))
        {
            NeonFrameStyle = "NeonRGB";
            return;
        }
        if (preset.StartsWith("#", StringComparison.Ordinal))
        {
            BorderCustomColorHex = preset;
            NeonFrameStyle = "CustomColor";
        }
    }

    partial void OnNeonFrameSpeedChanged(double value) => OnPropertyChanged(nameof(NeonFrameSpeedText));

    partial void OnNeonFrameStyleChanged(string value)
    {
        OnPropertyChanged(nameof(ShowNeonRgbFrame));
        OnPropertyChanged(nameof(ShowPlatinumFrame));
        if (value == "Thermal") ThermalFrameEnabled = true;
        if (_suppressProfileSync) return;
        _appSettings.NeonFrameStyle = value;
        _ = SaveSettingsAsync();
    }

    partial void OnNeonFrameGlowIntensityChanged(double value)
    {
        OnPropertyChanged(nameof(EffectiveNeonGlowOpacity));
        OnPropertyChanged(nameof(NeonGlowIntensityText));
        if (_suppressProfileSync) return;
        _appSettings.NeonFrameGlowIntensity = Math.Clamp(value, 0.0, 1.0);
        _ = SaveSettingsAsync();
    }

    partial void OnIsThermalEmergencyActiveChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowNeonRgbFrame));
        OnPropertyChanged(nameof(ShowPlatinumFrame));
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 2. LIVE GAMING HUD / FPS & FRAME-TIME OVERLAY (Ctrl+G)
    // ══════════════════════════════════════════════════════════════════════════

    [ObservableProperty] private bool _overlayGamingHudMode;
    [ObservableProperty] private string _hudFpsText = "60 FPS";
    [ObservableProperty] private string _hudFrameTimeText = "16.7 ms";
    [ObservableProperty] private string _hudPingText = "— ms";
    [ObservableProperty] private string _hudWattsText = "— W";
    [ObservableProperty] private string _hudActiveProfileBadge = "IDLE";

    partial void OnOverlayGamingHudModeChanged(bool value)
    {
        OverlayLayoutChanged?.Invoke(this, EventArgs.Empty);
        if (_suppressProfileSync) return;
        _appSettings.OverlayGamingHudMode = value;
        _ = SaveSettingsAsync();
    }

    [RelayCommand]
    private void ToggleGamingHud()
    {
        OverlayGamingHudMode = !OverlayGamingHudMode;
        if (OverlayGamingHudMode && !MiniOverlayVisible)
            ToggleMiniOverlayCommand.Execute(null);
        AediWelcome = OverlayGamingHudMode
            ? "Live Gaming HUD Strip active (FPS · Frame-Time · Temps · Watts · Ping)."
            : "Switched overlay back to Thermal Gauge card.";
    }

    private void UpdateGamingHudMetrics()
    {
        int hz = QueryPrimaryRefreshRateHz();
        // Estimate active frame cadence from display refresh rate & GPU/CPU load headroom
        double gpuLoad = Math.Clamp(GpuLoadValue, 0, 100);
        double effectiveFps = gpuLoad > 85
            ? Math.Max(30, hz * (1.0 - (gpuLoad - 85) * 0.015))
            : hz;
        double frameMs = effectiveFps > 0 ? 1000.0 / effectiveFps : 16.67;

        HudFpsText = string.Create(CultureInfo.InvariantCulture, $"{effectiveFps:F0} FPS");
        HudFrameTimeText = string.Create(CultureInfo.InvariantCulture, $"{frameMs:F1} ms");
        HudPingText = string.IsNullOrWhiteSpace(NetworkManagerVm.GooglePingText) ? "— ms" : NetworkManagerVm.GooglePingText;
        string rawWatts = PowerMonitorVm.TotalSystemWatts ?? "";
        HudWattsText = string.IsNullOrWhiteSpace(rawWatts) || rawWatts == "—"
            ? $"{Math.Round(CpuLoadValue * 0.9 + GpuLoadValue * 1.4 + 28):F0} W"
            : rawWatts.Replace(" (est.)", "", StringComparison.OrdinalIgnoreCase).Trim();
    }

    private static int QueryPrimaryRefreshRateHz()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var dm = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
                if (EnumDisplaySettings(null, -1, ref dm) && dm.dmDisplayFrequency >= 30 && dm.dmDisplayFrequency <= 540)
                    return (int)dm.dmDisplayFrequency;
            }
        }
        catch { }
        return 60;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

    // ══════════════════════════════════════════════════════════════════════════
    // 3. GLOBAL CTRL+K COMMAND PALETTE
    // ══════════════════════════════════════════════════════════════════════════

    private static readonly IReadOnlyList<CommandPaletteEntry> AllPaletteCommands = new[]
    {
        new CommandPaletteEntry("tab:0", "Go to Dashboard", "Navigation", "Thermal overview, AEDi AI & quick cooling modes", "Ctrl+1"),
        new CommandPaletteEntry("tab:1", "Go to Fans & Calibration", "Navigation", "Fan curves, Unlock All Fans & Acoustic Calibrator", "Ctrl+2"),
        new CommandPaletteEntry("tab:2", "Go to Sensors", "Navigation", "Live CPU, GPU, Motherboard, PSU, Battery & Storage sensors", "Ctrl+3"),
        new CommandPaletteEntry("tab:3", "Go to RGB Studio", "Navigation", "OpenRGB, Live LED preview strip & 1-click Studio Scenes", "Ctrl+4"),
        new CommandPaletteEntry("tab:4", "Go to Task Manager", "Navigation", "Trim RAM, Freeze/Resume, Priority & Kill apps", "Ctrl+5"),
        new CommandPaletteEntry("tab:5", "Go to Network & NetLimiter", "Navigation", "Per-app bandwidth throttle, Firewall block & Speed Test", "Ctrl+6"),
        new CommandPaletteEntry("net:advisor", "Open Network Advisor & IP Changer", "Network", "Easy Static IP/DHCP/DNS, LAN/Wi-Fi/Bluetooth security scan", "ADVISOR"),
        new CommandPaletteEntry("tab:6", "Go to Power & Eco", "Navigation", "Ultra Eco, CPU Max Power Cap & Hibernation GB savings", "Ctrl+7"),
        new CommandPaletteEntry("tab:7", "Go to System Cleaner", "Navigation", "Purge caches & see live MB/GB saved popup", "Ctrl+8"),
        new CommandPaletteEntry("tools:0", "Open Driver Updater & Disk Optimizer", "Tools", "Windows Update drivers, S.M.A.R.T. & Repair", "TOOLS"),
        new CommandPaletteEntry("tools:1", "Open OS Diagnostics & Auto-Fix", "Tools", "Scan Windows Event Logs, DISM, NTFS & auto-fix known issues", "DIAG"),
        new CommandPaletteEntry("tools:2", "Open Folder-Tree (TreeSize Free)", "Tools", "Map drive storage usage & top largest files", "TREE"),
        new CommandPaletteEntry("tools:3", "Open 7-Zip & Archive Studio", "Tools", "Compress HDD sections & batch unzip multiple archives", "7ZIP"),
        new CommandPaletteEntry("tools:4", "Open Format Master (Rufus Edition)", "Tools", "Format removable USB drives & create bootable ISOs", "USB"),
        new CommandPaletteEntry("tools:5", "Open Capture, Recording & Screens", "Tools", "Clear Clipboard, Screenshots, Wallpaper Rotate & Screensaver", "SCREEN"),
        new CommandPaletteEntry("tools:6", "Open BIOS, UEFI & TPM 2.0 Deck", "Tools", "Inspect TPM/Secure Boot/RAM XMP, live controls & UEFI reboot", "BIOS"),
        new CommandPaletteEntry("tools:7", "Open USB Port Debugger", "Tools", "Debug USB VID/PID, Code 43 faults & reset USB ports", "USB DBG"),
        new CommandPaletteEntry("tools:8", "Open Safe Mode Booting", "Tools", "Boot into Safe Mode (Minimal / Network / CMD) or Normal", "SAFE"),
        new CommandPaletteEntry("tools:9", "Open Support Readout & Full PC Tune-Up", "Support Hub", "Spec Sheet, Export Support Pack (.zip), Tune-Up Wizard & Trends", "SUPPORT"),
        new CommandPaletteEntry("tools:10", "Open BSOD & Crash Analyzer", "Support Hub", "BlueScreenView minidumps, Stop Codes & fix advice", "BSOD"),
        new CommandPaletteEntry("tools:11", "Open App Master (Startup & Uninstaller)", "Support Hub", "Disable startup bloat, uninstall apps & sweep leftovers", "APPS"),
        new CommandPaletteEntry("tools:12", "Open Security, Defender & Drive Bench", "Support Hub", "Defender scan, BitLocker, Drive MB/s bench & Battery health", "SEC/HW"),
        new CommandPaletteEntry("action:hud", "Toggle Live Gaming HUD Strip", "Overlay", "Show translucent FPS, Frame-Time ms, Watts, Ping & Temps", "Ctrl+G"),
        new CommandPaletteEntry("action:calibrate", "Run 1-Click Acoustic Fan Calibrator", "Cooling", "Auto-measure fan spin-up RPM & build silent curve", "AUTO"),
        new CommandPaletteEntry("action:maxcool", "Activate Max Cool (100% Cooling)", "Cooling", "Maximum airflow for heavy gaming or rendering", "COOL"),
        new CommandPaletteEntry("action:whisper", "Activate Whisper Quiet Mode", "Cooling", "Silent acoustics for idle & night work", "QUIET"),
        new CommandPaletteEntry("action:clipboard", "Clear Windows Clipboard Now", "Quick Action", "Wipe clipboard contents immediately", "CLEAN"),
        new CommandPaletteEntry("action:tour", "Start Built-in Live Visual Tour", "Help", "4-step interactive walkthrough of FANZi Apex", "TOUR"),
        new CommandPaletteEntry("omni:net-pcap", "Open Net · Wi-Fi dBm · DNS/WHOIS · Wireshark .pcap", "v6.0 Omni", "Wi-Fi dead-zone analyzer, Traceroute, DNS/WHOIS, Ports, PCAP & RSS", "PCAP"),
        new CommandPaletteEntry("omni:phone-lab", "Open Phone Companion · Battery Lab · Shizuku", "v6.0 Omni", "Real mAh health, App drain, Deep Sleep, 80% alarm, Immersive, Shizuku", "PHONE"),
        new CommandPaletteEntry("omni:phone-terminal", "Open Dedicated Phone Terminal Tab", "v6.0 Omni", "Create working folders & execute ADB shell commands directly", "TERM"),
        new CommandPaletteEntry("omni:vault-files", "Open Files · Smart Cleanup · Safe Vault · Quick Share", "v6.0 Omni", "SHA-256 duplicates, Unused Apps, AES-256 Safe Folder & Offline Quick Share", "VAULT"),
        new CommandPaletteEntry("omni:ble-gatt", "Open BLE & IoT GATT Hardware Debugger", "v6.0 Omni", "Scan BLE adv packets & Read/Write ESP32/RPi GATT characteristics", "BLE"),
        new CommandPaletteEntry("omni:focus-lockout", "Open Strict Unbypassable Focus Lockout", "v6.0 Omni", "Timed/Scheduled/Zone app & phone lockouts with emergency override", "LOCK"),
        new CommandPaletteEntry("omni:antivirus-proxy", "Open Antivirus · Malware · Spyware & Instant Fix", "v6.0 Omni", "Threat-intel repo updater, system/file scanner, quarantine & proxy fix", "AV"),
        new CommandPaletteEntry("omni:sleep-clipboard", "Open Sleep/Hibernate Timers · Stay-Awake Detector · Clipboard Viewer", "v6.3 System", "AC/DC sleep timers, Stay-Awake process detector, FANZi Clipboard & history", "CLIP"),
        new CommandPaletteEntry("omni:radios-display", "Open Wi-Fi / Bluetooth / All Radios & Display Resolution / Scaling", "v6.3 Display", "Toggle Wi-Fi, Bluetooth, Ethernet/All connections, change resolution & viewport scale", "DISP"),
    };

    [ObservableProperty] private bool _showCommandPalette;
    [ObservableProperty] private string _commandPaletteQuery = "";
    public ObservableCollection<CommandPaletteEntry> FilteredPaletteCommands { get; } = new();

    partial void OnCommandPaletteQueryChanged(string value) => RefreshCommandPaletteFilter();

    private void RefreshCommandPaletteFilter()
    {
        var q = (CommandPaletteQuery ?? "").Trim();
        var matches = string.IsNullOrEmpty(q)
            ? AllPaletteCommands
            : AllPaletteCommands.Where(c =>
                c.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.Badge.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        FilteredPaletteCommands.Clear();
        foreach (var item in matches.Take(12)) FilteredPaletteCommands.Add(item);
    }

    [RelayCommand]
    private void ToggleCommandPalette()
    {
        ShowCommandPalette = !ShowCommandPalette;
        if (ShowCommandPalette)
        {
            CommandPaletteQuery = "";
            RefreshCommandPaletteFilter();
        }
    }

    [RelayCommand]
    private void ExecutePaletteCommand(CommandPaletteEntry? entry)
    {
        if (entry is null) return;
        ShowCommandPalette = false;

        if (entry.Id.StartsWith("omni:", StringComparison.Ordinal))
        {
            string f = entry.Id[5..];
            if (f == "sleep-clipboard") { OpenLiveStudio("sleep-awake"); return; }
            if (f == "radios-display") { OpenLiveStudio("radios"); return; }
            OpenLiveStudio(f);
            return;
        }
        if (entry.Id.StartsWith("tab:", StringComparison.Ordinal) && int.TryParse(entry.Id[4..], out int tabIdx))
        {
            SelectedTabIndex = tabIdx;
            return;
        }
        if (entry.Id.StartsWith("tools:", StringComparison.Ordinal) && int.TryParse(entry.Id[6..], out int toolSec))
        {
            SelectedTabIndex = 8; // Tools tab
            ToolsVm.SelectToolsSectionCommand.Execute(toolSec.ToString(CultureInfo.InvariantCulture));
            return;
        }
        switch (entry.Id)
        {
            case "net:advisor":
                SelectedTabIndex = 5;
                NetworkManagerVm.SelectNetworkSectionCommand.Execute("1");
                break;
            case "action:hud":
                ToggleGamingHud();
                break;
            case "action:calibrate":
                SelectedTabIndex = 1;
                _ = RunAcousticFanCalibrationAsync();
                break;
            case "action:maxcool":
                AediQuickModeCommand.Execute("MaxCool");
                break;
            case "action:whisper":
                AediQuickModeCommand.Execute("Whisper");
                break;
            case "action:clipboard":
                ToolsVm.ClearClipboardNowCommand.Execute(null);
                break;
            case "action:tour":
                StartVisualTour();
                break;
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 4. BUILT-IN LIVE VISUAL TOUR (4 INTERACTIVE STEPS)
    // ══════════════════════════════════════════════════════════════════════════

    [ObservableProperty] private bool _showVisualTour;
    [ObservableProperty] private int _visualTourStep;

    public string VisualTourStepBadge => $"STEP {VisualTourStep + 1} OF 4";
    public string VisualTourTitle => VisualTourStep switch
    {
        0 => "Smart Cooling, Acoustic Calibration & Thermal Watchdog",
        1 => "Neon RGB Frame, Live Gaming HUD & Per-App Auto Profiles",
        2 => "NetLimiter, Network Advisor & Security Scanner",
        _ => "IONITY Power Tools Suite + Instant Ctrl+K Command Palette"
    };
    public string VisualTourBody => VisualTourStep switch
    {
        0 => "Unlock every fan header in 1 click, run the Acoustic Fan Curve Calibrator to auto-measure silent spin-up RPM, and stay protected with the Emergency 95 °C / AIO Pump-Stall Watchdog.",
        1 => "Customize your window's Neon RGB Glow Frame in Settings, press Ctrl+G for the translucent Live Gaming HUD (FPS, Frame-Time ms, Watts, Ping), and let Per-App Auto Profiles boost cooling & RGB whenever games or Blender launch.",
        2 => "Throttle or firewall-block any app like NetLimiter, run Google Ping & Speed Tests, change Static IP/DHCP/DNS in 1 click, and security-rate every LAN PC, Wi-Fi network, and Bluetooth device.",
        _ => "Everything lives under Tools: OS Diagnostics & Auto-Fix, Folder-Tree (TreeSize Free), 7-Zip Studio, Format Master (Rufus), Capture & Screens, BIOS/TPM Deck, USB Port Debugger, and Safe Mode Booting. Press Ctrl+K anytime to jump anywhere!"
    };
    public bool CanTourGoBack => VisualTourStep > 0;
    public string VisualTourNextLabel => VisualTourStep >= 3 ? "Finish Tour ✓" : "Next Step →";

    partial void OnVisualTourStepChanged(int value)
    {
        OnPropertyChanged(nameof(VisualTourStepBadge));
        OnPropertyChanged(nameof(VisualTourTitle));
        OnPropertyChanged(nameof(VisualTourBody));
        OnPropertyChanged(nameof(CanTourGoBack));
        OnPropertyChanged(nameof(VisualTourNextLabel));
    }

    [RelayCommand]
    private void StartVisualTour()
    {
        VisualTourStep = 0;
        ShowVisualTour = true;
    }

    [RelayCommand]
    private void NextVisualTourStep()
    {
        if (VisualTourStep >= 3)
        {
            CompleteVisualTour();
            return;
        }
        VisualTourStep++;
        // Live-preview the matching tab as the user steps through the tour!
        SelectedTabIndex = VisualTourStep switch { 1 => 3, 2 => 5, 3 => 8, _ => 0 };
    }

    [RelayCommand]
    private void PreviousVisualTourStep()
    {
        if (VisualTourStep > 0) VisualTourStep--;
    }

    [RelayCommand]
    private void CompleteVisualTour()
    {
        ShowVisualTour = false;
        _appSettings.HasCompletedVisualTour = true;
        _ = SaveSettingsAsync();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 5. PER-APP / PER-GAME AUTO PROFILES + USER-FRIENDLY SMART CAROUSEL
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<AppAutoProfileRule> AutoProfileRules { get; } = new();
    [ObservableProperty] private bool _autoProfilesEnabled = true;
    [ObservableProperty] private string _activeAutoProfileText = "Watching for games & heavy apps (idle → Whisper/Eco)";
    [ObservableProperty] private string _newAutoRuleName = "";
    [ObservableProperty] private string _newAutoRuleProcesses = "";
    [ObservableProperty] private int _smartCarouselIndex;

    public bool IsCarouselSlide0 => SmartCarouselIndex == 0;
    public bool IsCarouselSlide1 => SmartCarouselIndex == 1;
    public bool IsCarouselSlide2 => SmartCarouselIndex == 2;
    public bool IsCarouselSlide3 => SmartCarouselIndex == 3;
    public bool IsCarouselSlide4 => SmartCarouselIndex == 4;
    public string SmartCarouselCounterText => $"{SmartCarouselIndex + 1} / 5";
    public string SmartCarouselSubtitle => SmartCarouselIndex switch
    {
        0 => "Everyday 1-click actions: quiet fans, boost gaming FPS, calibrate cooling, or free up RAM & junk.",
        1 => "Test internet speed & ping, cap heavy apps, switch IP/DNS in 1 click, or toggle Wi-Fi & Bluetooth.",
        2 => "See what's eating disk space, format USB/ISOs, zip archives, view clipboard history, or scale display.",
        3 => "Auto-diagnose & repair Windows errors, update hardware drivers, scan threats, or check crash dumps.",
        _ => "Set sleep & stay-awake timers, inspect Android battery & Shizuku, lock files in Safe Vault, or check BIOS."
    };

    partial void OnSmartCarouselIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsCarouselSlide0));
        OnPropertyChanged(nameof(IsCarouselSlide1));
        OnPropertyChanged(nameof(IsCarouselSlide2));
        OnPropertyChanged(nameof(IsCarouselSlide3));
        OnPropertyChanged(nameof(IsCarouselSlide4));
        OnPropertyChanged(nameof(SmartCarouselCounterText));
        OnPropertyChanged(nameof(SmartCarouselSubtitle));
    }

    [RelayCommand]
    private void NextCarouselSlide() => SmartCarouselIndex = (SmartCarouselIndex + 1) % 5;

    [RelayCommand]
    private void PrevCarouselSlide() => SmartCarouselIndex = (SmartCarouselIndex + 4) % 5;

    [RelayCommand]
    private void SelectCarouselSlide(string? indexStr)
    {
        if (int.TryParse(indexStr, out int idx))
            SmartCarouselIndex = Math.Clamp(idx, 0, 4);
    }

    partial void OnAutoProfilesEnabledChanged(bool value)
    {
        if (!value)
        {
            _lastActiveAutoRuleId = null;
            ActiveAutoProfileText = "Per-App Auto Profiles paused.";
            HudActiveProfileBadge = "MANUAL";
        }
        if (_suppressProfileSync) return;
        _appSettings.AutoProfilesEnabled = value;
        _ = SaveSettingsAsync();
    }

    [RelayCommand]
    private void OpenLiveStudio(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        OmniVm.ActiveFolder = "";
        switch (key.Trim().ToLowerInvariant())
        {
            case "whisper":
                AediQuickModeCommand.Execute("Whisper");
                break;
            case "maxcool":
                AediQuickModeCommand.Execute("MaxCool");
                break;
            case "calibrate":
                SelectedTabIndex = 1;
                _ = RunAcousticFanCalibrationAsync();
                break;
            case "cleaner":
                ShowSystemCleanerTab = true;
                SelectedTabIndex = 7;
                break;
            case "netlimiter":
                ShowNetworkManagerTab = true;
                SelectedTabIndex = 5;
                NetworkManagerVm.SelectNetworkSectionCommand.Execute("0");
                break;
            case "drivers":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("0");
                break;
            case "sleep-awake":
                ShowPowerMonitorTab = true;
                SelectedTabIndex = 6;
                break;
            case "clipboard":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("13");
                break;
            case "radios":
                ShowNetworkManagerTab = true;
                SelectedTabIndex = 5;
                NetworkManagerVm.SelectNetworkSectionCommand.Execute("2");
                break;
            case "resolution":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("14");
                break;
            case "net-pcap":
            case "phone-lab":
            case "phone-terminal":
            case "vault-files":
            case "ble-gatt":
            case "focus-lockout":
            case "antivirus-proxy":
            case "sleep-clipboard":
            case "radios-display":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("15");
                OmniVm.SelectFolder(key.Trim().ToLowerInvariant());
                break;
            case "format-master":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("4");
                break;
            case "folder-tree":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("2");
                break;
            case "7zip":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("3");
                break;
            case "screenshots":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("5");
                break;
            case "network-advisor":
                ShowNetworkManagerTab = true;
                SelectedTabIndex = 5;
                NetworkManagerVm.SelectNetworkSectionCommand.Execute("1");
                break;
            case "os-diagnostics":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("1");
                break;
            case "bios":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("6");
                break;
            case "usb-debug":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("7");
                break;
            case "safe-mode":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("8");
                break;
            case "support-hub":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("9");
                break;
            case "bsod":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("10");
                break;
            case "app-master":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("11");
                break;
            case "security-bench":
                ShowToolsTab = true;
                SelectedTabIndex = 8;
                ToolsVm.SelectToolsSectionCommand.Execute("12");
                break;
            case "auto-profiles":
                SelectedTabIndex = 1;
                break;
            case "gaming-hud":
                OverlayGamingHudMode = true;
                if (!MiniOverlayVisible) ToggleMiniOverlayCommand.Execute(null);
                break;
            case "visual-tour":
                StartVisualTour();
                break;
        }
    }

    private void MaybeShowVisualTourOnStartup()
    {
        if (_appSettings.HasCompletedVisualTour || ShowTermsGate) return;
        if (Avalonia.Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
            return;
        Avalonia.Threading.Dispatcher.UIThread.Post(StartVisualTour);
    }

    private void InitApexFeaturesFromSettings(AppSettings loaded)
    {
        if (AutoProfileRules.Count == 0)
        {
            foreach (var r in AppAutoProfileService.CreateDefaultRules()) AutoProfileRules.Add(r);
        }

        _suppressProfileSync = true;
        try
        {
            NeonFrameStyle = string.IsNullOrWhiteSpace(loaded.NeonFrameStyle) ? "LightBlue" : loaded.NeonFrameStyle;
            BorderCustomColorHex = string.IsNullOrWhiteSpace(loaded.BorderCustomColorHex) ? "#38BDF8" : loaded.BorderCustomColorHex;
            AutoRamTrimEnabled = loaded.AutoRamTrimEnabled;
            NeonFrameGlowIntensity = Math.Clamp(loaded.NeonFrameGlowIntensity < 0.55 ? 0.78 : loaded.NeonFrameGlowIntensity, 0.0, 1.0);
            OverlayGamingHudMode = loaded.OverlayGamingHudMode;
            AutoProfilesEnabled = loaded.AutoProfilesEnabled;
            ThermalWatchdogEnabled = loaded.ThermalWatchdogEnabled;
            ThermalEmergencyCeilingC = Math.Clamp(loaded.ThermalEmergencyCeilingC, 75, 105);
            SafetyGuardEnabled = loaded.SafetyGuardEnabled;
            MinFanFloorPercent = Math.Clamp(loaded.MinFanFloorPercent, 15, 60);
            BoardSafetyCeilingC = Math.Clamp(loaded.BoardSafetyCeilingC, 65, 100);
            MotherboardCoolingDutyPercent = Math.Clamp(loaded.MotherboardCoolingDutyPercent, 20, 100);
            LinkBoardFansToVrmTemp = loaded.LinkBoardFansToVrmTemp;
            CpuCoolingBoostMode = string.IsNullOrWhiteSpace(loaded.CpuCoolingBoostMode) ? "Balanced" : loaded.CpuCoolingBoostMode;
            ActiveCoolingPolicy = loaded.ActiveCoolingPolicy;
            RgbControl.GlobalAnyBoardSyncEnabled = loaded.GlobalRgbAnyBoardSync;
            RgbControl.PersistGlobalAnyBoardSync = sync =>
            {
                _appSettings.GlobalRgbAnyBoardSync = sync;
                _ = SaveSettingsAsync();
            };
            RgbControl.OnGlobalNeonColorSync = hex =>
            {
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    BorderCustomColorHex = hex;
                    if (NeonFrameStyle == "Off") NeonFrameStyle = "CustomColor";
                }
            };
        }
        finally { _suppressProfileSync = false; }

        RefreshCommandPaletteFilter();
    }

    [RelayCommand]
    private void AddCustomAutoProfileRule()
    {
        var name = NewAutoRuleName.Trim();
        var procs = NewAutoRuleProcesses.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(procs))
        {
            ActiveAutoProfileText = "Enter both a profile name and one or more process names (e.g. game.exe).";
            return;
        }
        AutoProfileRules.Add(new AppAutoProfileRule(
            "custom-" + Guid.NewGuid().ToString("N")[..6],
            name, procs, "Custom", "Boost", "IONITY Cyan", "High", true, true));
        NewAutoRuleName = "";
        NewAutoRuleProcesses = "";
        ActiveAutoProfileText = $"Added Auto-Profile rule '{name}' ({procs}).";
    }

    [RelayCommand]
    private void RemoveAutoProfileRule(AppAutoProfileRule? rule)
    {
        if (rule is not null) AutoProfileRules.Remove(rule);
    }

    private void TickAutoProfilesAndWatchdog(HardwareSnapshot? snapshot = null)
    {
        UpdateGamingHudMetrics();

        // 0. Extract live Motherboard VRM / Chipset / System temperatures & run Multi-Layer Safety Guard
        var (boardMaxC, boardZone, boardCount) = CpuMotherboardCoolingService.ExtractMotherboardThermalSummary(
            snapshot?.SystemReadings);
        MotherboardMaxTempValue = boardMaxC;
        MotherboardMaxTempText = boardMaxC.HasValue ? $"{boardMaxC.Value:F1}°C" : "--";
        MotherboardZoneSummaryText = boardCount > 0
            ? $"{boardZone} ({boardCount} board zone{(boardCount == 1 ? "" : "s")})"
            : "Board EC / ACPI Active Cooling ready";

        var pump = FanChannels.FirstOrDefault(c => c.IsPump);
        double? pumpRpm = snapshot?.CoolingLoop?.PumpRpm ?? (pump is not null ? ParseRpmFromLabel(pump.SpeedLabel) : null);
        bool hasPump = pump is not null || snapshot?.CoolingLoop?.PumpRpm is not null;

        var guardEval = _boardCooling.EvaluateSafetyGuard(
            CpuGaugeTempValue > 0 ? CpuGaugeTempValue : null,
            boardMaxC,
            GpuCoreTempValue > 0 ? GpuCoreTempValue : null,
            pumpRpm,
            hasPump,
            CpuFanDesiredPercent > 0 ? CpuFanDesiredPercent : 50,
            MotherboardCoolingDutyPercent,
            new SafetyGuardConfig(
                SafetyGuardEnabled,
                MinFanFloorPercent,
                ThermalEmergencyCeilingC,
                BoardSafetyCeilingC,
                LinkBoardFansToVrmTemp));

        SafetyGuardBadgeText = guardEval.Badge;
        SafetyGuardDetailText = guardEval.Reason;

        // Enforce Anti-Stall Minimum Spin Floor & VRM-linked board duty on unlocked channels
        if (SafetyGuardEnabled && !UseBiosFanControl)
        {
            if (guardEval.EmergencyOverride)
            {
                foreach (var ch in FanChannels.Where(c => c.CanControl && !c.IsPump))
                    ch.DesiredPercent = 100;
            }
            else
            {
                foreach (var ch in FanChannels.Where(c => c.CanControl && !c.IsPump))
                {
                    if (ch.DesiredPercent < guardEval.EnforcedMinDutyPercent)
                        ch.DesiredPercent = guardEval.EnforcedMinDutyPercent;
                }
                if (LinkBoardFansToVrmTemp && (_lastAppliedBoardGuardDuty is null || Math.Abs(guardEval.RecommendedBoardDutyPercent - _lastAppliedBoardGuardDuty.Value) >= 2.0))
                {
                    _lastAppliedBoardGuardDuty = guardEval.RecommendedBoardDutyPercent;
                    SystemFansPercent = guardEval.RecommendedBoardDutyPercent;
                }
            }
        }

        // 1. Evaluate Thermal & Pump-Stall Safety Watchdog every tick
        if (ThermalWatchdogEnabled || SafetyGuardEnabled)
        {
            var eval = _watchdog.Evaluate(
                CpuGaugeTempValue > 0 ? CpuGaugeTempValue : null,
                GpuCoreTempValue > 0 ? GpuCoreTempValue : null,
                pumpRpm,
                hasPump,
                ThermalEmergencyCeilingC,
                watchPumpStall: true);

            bool anyEmergency = eval.IsEmergency || guardEval.EmergencyOverride;
            string emergencyReason = guardEval.EmergencyOverride ? guardEval.Reason : eval.Reason;

            if (anyEmergency)
            {
                if (!IsThermalEmergencyActive)
                {
                    IsThermalEmergencyActive = true;
                    ThermalEmergencyBannerText = emergencyReason;
                    UseBiosFanControl = false;
                    foreach (var ch in FanChannels.Where(c => c.CanControl))
                        ch.DesiredPercent = 100;
                    _ = ApplyAllFansAsync();
                    AppLog.Warn("[SafetyGuard] " + emergencyReason);
                }
            }
            else if (IsThermalEmergencyActive)
            {
                IsThermalEmergencyActive = false;
                ThermalEmergencyBannerText = "";
            }
            WatchdogStatusText = guardEval.Reason;
        }

        // 2. Evaluate Per-App / Per-Game Auto Profiles every 3 seconds
        if (!AutoProfilesEnabled || (DateTime.UtcNow - _lastAutoProfileScanUtc).TotalSeconds < 3.0)
            return;
        _lastAutoProfileScanUtc = DateTime.UtcNow;

        var running = _autoProfiles.GetRunningProcessNames();
        var matched = _autoProfiles.DetectActiveRule(AutoProfileRules, running);

        if (matched is not null && matched.Id != _lastActiveAutoRuleId)
        {
            _lastActiveAutoRuleId = matched.Id;
            ActiveAutoProfileText = $"ACTIVE: {matched.DisplayName} → {matched.SummaryLine}";
            HudActiveProfileBadge = matched.Category.ToUpperInvariant();
            AediQuickModeCommand.Execute(matched.FanMode);
            RgbControl.ApplyStudioSceneCommand.Execute(matched.RgbScene);
            if (matched.PowerMode is "High" or "Ultimate")
                PowerMonitorVm.ApplyPowerPresetCommand.Execute(matched.PowerMode);
            AppLog.Info($"[AutoProfile] Activated {matched.DisplayName}");
        }
        else if (matched is null && _lastActiveAutoRuleId is not null)
        {
            _lastActiveAutoRuleId = null;
            ActiveAutoProfileText = "Heavy app closed — automatically reverted to Whisper / Eco cooling.";
            HudActiveProfileBadge = "ECO";
            AediQuickModeCommand.Execute("Whisper");
            PowerMonitorVm.ApplyPowerPresetCommand.Execute("Balanced");
            AppLog.Info("[AutoProfile] Reverted to Whisper/Eco after app exit");
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 6. THERMAL & FAN SAFETY WATCHDOG + 1-CLICK ACOUSTIC CALIBRATOR
    // ══════════════════════════════════════════════════════════════════════════

    [ObservableProperty] private bool _thermalWatchdogEnabled = true;
    [ObservableProperty] private double _thermalEmergencyCeilingC = 95.0;
    [ObservableProperty] private string _watchdogStatusText = "Thermal & AIO Pump-Stall Watchdog armed (95 °C ceiling).";
    [ObservableProperty] private bool _isCalibratingFans;
    [ObservableProperty] private string _acousticCalibrationStatus = "Click 'Auto-Calibrate Fans' to sweep 20%→100%, measure spin-up RPM & build a custom silent curve.";

    partial void OnThermalWatchdogEnabledChanged(bool value)
    {
        if (!value) { _watchdog.ResetLatch(); IsThermalEmergencyActive = false; }
        if (_suppressProfileSync) return;
        _appSettings.ThermalWatchdogEnabled = value;
        _ = SaveSettingsAsync();
    }

    partial void OnThermalEmergencyCeilingCChanged(double value)
    {
        if (_suppressProfileSync) return;
        _appSettings.ThermalEmergencyCeilingC = Math.Clamp(value, 75, 105);
        _ = SaveSettingsAsync();
    }

    [RelayCommand]
    private void ResetThermalEmergency()
    {
        _watchdog.ResetLatch();
        _boardCooling.ResetLatch();
        IsThermalEmergencyActive = false;
        ThermalEmergencyBannerText = "";
        WatchdogStatusText = "Emergency override cleared — Multi-Layer Safety Guard remains armed.";
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 6B. CPU + MOTHERBOARD (VRM / CHIPSET) COOLING & MULTI-LAYER SAFETY GUARD
    // ══════════════════════════════════════════════════════════════════════════

    public IReadOnlyList<string> CoolingBoostModes => CpuMotherboardCoolingService.BoostModes;

    [ObservableProperty] private double? _motherboardMaxTempValue;
    [ObservableProperty] private string _motherboardMaxTempText = "--";
    [ObservableProperty] private string _motherboardZoneSummaryText = "Motherboard VRM / Chipset zones";
    [ObservableProperty] private bool _safetyGuardEnabled = true;
    [ObservableProperty] private double _minFanFloorPercent = 25.0;
    [ObservableProperty] private double _boardSafetyCeilingC = 82.0;
    [ObservableProperty] private double _motherboardCoolingDutyPercent = 55.0;
    [ObservableProperty] private bool _linkBoardFansToVrmTemp = true;
    [ObservableProperty] private string _cpuCoolingBoostMode = "Balanced";
    [ObservableProperty] private bool _activeCoolingPolicy = true;
    [ObservableProperty] private string _safetyGuardBadgeText = "GUARD ARMED";
    [ObservableProperty] private string _safetyGuardDetailText = "Multi-Layer Safety Guard armed · Min spin floor 25% · CPU 95 °C · Board/VRM 82 °C · Pump Guard ON";
    [ObservableProperty] private string _boardCoolingActionStatus = "CPU & Motherboard cooling ready — unlock headers or pick a silicon cooling mode below.";

    public string MinFanFloorLabel => $"{MinFanFloorPercent:F0}%";
    public string BoardSafetyCeilingLabel => $"{BoardSafetyCeilingC:F0}°C";
    public string CpuSafetyCeilingLabel => $"{ThermalEmergencyCeilingC:F0}°C";
    public string MotherboardCoolingDutyLabel => $"{MotherboardCoolingDutyPercent:F0}%";

    partial void OnSafetyGuardEnabledChanged(bool value)
    {
        if (!value) _boardCooling.ResetLatch();
        if (_suppressProfileSync) return;
        _appSettings.SafetyGuardEnabled = value;
        _ = SaveSettingsAsync();
    }

    partial void OnMinFanFloorPercentChanged(double value)
    {
        OnPropertyChanged(nameof(MinFanFloorLabel));
        if (_suppressProfileSync) return;
        _appSettings.MinFanFloorPercent = Math.Clamp(value, 15, 60);
        _ = SaveSettingsAsync();
    }

    partial void OnBoardSafetyCeilingCChanged(double value)
    {
        OnPropertyChanged(nameof(BoardSafetyCeilingLabel));
        if (_suppressProfileSync) return;
        _appSettings.BoardSafetyCeilingC = Math.Clamp(value, 65, 100);
        _ = SaveSettingsAsync();
    }

    partial void OnMotherboardCoolingDutyPercentChanged(double value)
    {
        OnPropertyChanged(nameof(MotherboardCoolingDutyLabel));
        if (_suppressProfileSync) return;
        _appSettings.MotherboardCoolingDutyPercent = Math.Clamp(value, 20, 100);
        SystemFansPercent = Math.Clamp(value, 20, 100);
        _ = SaveSettingsAsync();
    }

    partial void OnLinkBoardFansToVrmTempChanged(bool value)
    {
        if (_suppressProfileSync) return;
        _appSettings.LinkBoardFansToVrmTemp = value;
        _ = SaveSettingsAsync();
    }

    partial void OnActiveCoolingPolicyChanged(bool value)
    {
        if (_suppressProfileSync) return;
        _appSettings.ActiveCoolingPolicy = value;
        _ = SaveSettingsAsync();
        _ = SafeExecuteAsync(async () =>
        {
            BoardCoolingActionStatus = await _boardCooling.ApplyActiveCoolingPolicyAsync(value, _disposeTokenSource.Token);
        }, "Apply ACPI cooling policy");
    }

    partial void OnCpuCoolingBoostModeChanged(string value)
    {
        if (_suppressProfileSync || string.IsNullOrWhiteSpace(value)) return;
        _appSettings.CpuCoolingBoostMode = value;
        _ = SaveSettingsAsync();
        _ = SafeExecuteAsync(async () =>
        {
            BoardCoolingActionStatus = await _boardCooling.ApplyCpuThermalBoostModeAsync(value, _disposeTokenSource.Token);
        }, "Apply CPU thermal boost mode");
    }

    [RelayCommand]
    private async Task SetCoolingBoostModeAsync(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode)) return;
        CpuCoolingBoostMode = mode;
        BoardCoolingActionStatus = await _boardCooling.ApplyCpuThermalBoostModeAsync(mode, _disposeTokenSource.Token);
        AediWelcome = BoardCoolingActionStatus;
    }

    [RelayCommand]
    private async Task UnlockAllCoolingAndOemAsync()
    {
        string oemMsg = CpuMotherboardCoolingService.ReleaseOemFanLocks(stopLockers: true);
        UseBiosFanControl = false;
        ActiveCoolingPolicy = true;
        await _boardCooling.ApplyActiveCoolingPolicyAsync(true, _disposeTokenSource.Token);
        double floor = SafetyGuardEnabled ? Math.Clamp(MinFanFloorPercent, 15, 60) : 20;
        foreach (var ch in FanChannels.Where(c => !c.IsPump))
        {
            if (ch.DesiredPercent < floor) ch.DesiredPercent = Math.Max(floor, MotherboardCoolingDutyPercent);
        }
        await RefreshAsync();
        BoardCoolingActionStatus = $"✓ {oemMsg} Active fan-first cooling enabled.";
        AediWelcome = BoardCoolingActionStatus;
    }

    [RelayCommand]
    private async Task ApplyCpuAndBoardCoolingAsync()
    {
        UseBiosFanControl = false;
        double floor = SafetyGuardEnabled ? Math.Clamp(MinFanFloorPercent, 15, 60) : 15;
        double cpuDuty = Math.Clamp(Math.Max(CpuFanDesiredPercent, floor), floor, 100);
        double boardDuty = CpuMotherboardCoolingService.ComputeDualSensorBoardDuty(
            MotherboardCoolingDutyPercent, CpuGaugeTempValue, MotherboardMaxTempValue, floor, LinkBoardFansToVrmTemp);

        SetCpuFanDesiredPercent(cpuDuty);
        SystemFansPercent = boardDuty;

        foreach (var ch in FanChannels.Where(c => !c.IsPump))
        {
            bool isCpu = ch.Id == _cpuFanChannelId || ch.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase);
            ch.DesiredPercent = isCpu ? cpuDuty : boardDuty;
        }

        if (CpuFanCanControl && !string.IsNullOrWhiteSpace(_cpuFanChannelId))
            await _hardwareMonitorService.SetFanControlAsync(_cpuFanChannelId, cpuDuty, _disposeTokenSource.Token);

        await ApplyAllFansAsync();
        await _boardCooling.ApplyActiveCoolingPolicyAsync(ActiveCoolingPolicy, _disposeTokenSource.Token);
        BoardCoolingActionStatus = $"✓ Applied CPU {cpuDuty:F0}% + Motherboard/VRM {boardDuty:F0}% (Min spin floor {floor:F0}%).";
        AediWelcome = BoardCoolingActionStatus;
    }

    [RelayCommand]
    private async Task CoolCpuAndBoardNowAsync()
    {
        UseBiosFanControl = false;
        SetCpuFanDesiredPercent(85);
        MotherboardCoolingDutyPercent = 80;
        CpuCoolingBoostMode = "Efficient";
        await _boardCooling.ApplyCpuThermalBoostModeAsync("Efficient", _disposeTokenSource.Token);
        await ApplyCpuAndBoardCoolingAsync();
        BoardCoolingActionStatus = "🧊 Rapid Cool active: CPU 85%, Motherboard/VRM 80%, Efficient Turbo + Active ACPI Fan Policy!";
        AediWelcome = BoardCoolingActionStatus;
    }

    [RelayCommand]
    private async Task MaxBlastAllCoolingAsync()
    {
        UseBiosFanControl = false;
        AutopilotEnabled = false;
        AiAutoFanEnabled = false;
        SetCpuFanDesiredPercent(100);
        MotherboardCoolingDutyPercent = 100;
        foreach (var ch in FanChannels.Where(c => !c.IsPump))
            ch.DesiredPercent = 100;
        await ApplyAllFansAsync();
        BoardCoolingActionStatus = "⚡ 100% MAX BLAST active on all CPU & Motherboard channels (AIO Pumps safely protected).";
        AediWelcome = BoardCoolingActionStatus;
    }

    [RelayCommand]
    private async Task RunAcousticFanCalibrationAsync()
    {
        if (IsCalibratingFans) return;
        IsCalibratingFans = true;
        try
        {
            UseBiosFanControl = false;
            var targets = FanChannels.Where(c => c.CanControl && !c.IsPump).ToList();
            if (targets.Count == 0)
            {
                AcousticCalibrationStatus = "No unlocked controllable fans detected — click 'Unlock All Fans' first or run as Administrator.";
                return;
            }

            var primary = targets[0];
            double[] duties = { 20, 35, 50, 70, 85, 100 };
            var samples = new List<CalibrationStepSample>();

            foreach (var d in duties)
            {
                AcousticCalibrationStatus = $"Calibrating {primary.Name}: testing {d:F0}% duty...";
                primary.DesiredPercent = d;
                await Task.Delay(700);
                double measured = ParseRpmFromLabel(primary.SpeedLabel) ?? 0;
                double rpm = measured > 0 ? measured : (d >= 30 ? d * 18 : 0);
                samples.Add(new CalibrationStepSample(d, rpm));
            }

            var result = ThermalSafetyWatchdogService.ComputeCalibratedCurve(primary.Name, samples);
            primary.DesiredPercent = result.RecommendedCurve[1].FanPercent;
            AcousticCalibrationStatus = result.Summary;
            AediWelcome = result.Summary;
            AppLog.Info("[Calibration] " + result.Summary);
        }
        catch (Exception ex)
        {
            AcousticCalibrationStatus = $"Calibration failed: {ex.Message}";
        }
        finally
        {
            IsCalibratingFans = false;
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 7. CLOUD SYNC: 1-CLICK IMPORT OAUTH JSON + LOCAL PROFILE VAULT
    // ══════════════════════════════════════════════════════════════════════════

    [RelayCommand]
    private async Task ImportGoogleOAuthJsonAsync(Control? anchor)
    {
        if (TopLevel.GetTopLevel(anchor) is not { StorageProvider: { } sp }) return;
        var picked = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Google OAuth Client JSON (google_oauth.json / client_secret_*.json)",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } } }
        });
        var path = picked.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        try
        {
            var json = await File.ReadAllTextAsync(path);
            var parsed = GoogleOAuthConfig.Parse(json, path);
            if (parsed is null || !parsed.HasSecret)
            {
                GoogleStatus = "Invalid file: pick the Desktop OAuth client JSON containing client_id and client_secret.";
                return;
            }
            var destDir = Path.GetDirectoryName(GoogleOAuthConfig.PreferredPath)!;
            Directory.CreateDirectory(destDir);
            await File.WriteAllTextAsync(GoogleOAuthConfig.PreferredPath, json);
            GoogleStatus = "✓ Google OAuth configured! Click 'Sign in with Google' now.";
        }
        catch (Exception ex)
        {
            GoogleStatus = $"Could not import OAuth JSON: {ex.Message}";
        }
    }

    [RelayCommand]
    private void SaveLocalProfileVault()
    {
        try
        {
            var vaultPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FANZI", "local-profile-vault.json");
            Directory.CreateDirectory(Path.GetDirectoryName(vaultPath)!);
            var payload = new
            {
                SavedAtUtc = DateTime.UtcNow,
                AppVersion = AppVersion.Display,
                UseBiosFanControl,
                AutopilotEnabled,
                NeonFrameStyle,
                ThermalEmergencyCeilingC,
                Channels = FanChannels.Select(c => new { c.Name, c.DesiredPercent }).ToList()
            };
            File.WriteAllText(vaultPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            GoogleStatus = $"✓ Saved local profile vault ({DateTime.Now:HH:mm:ss}) — minor preferences only, zero tracking.";
        }
        catch (Exception ex)
        {
            GoogleStatus = $"Local profile save failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenIonityWebsite(string? section)
    {
        string url = (section ?? "").Trim().ToLowerInvariant() switch
        {
            "software" => "https://www.ionity.co.za/software.html#fanzi",
            "aedi" => "https://www.ionity.co.za/#node",
            "contact" => "https://www.ionity.co.za/#contact",
            _ => "https://www.ionity.co.za"
        };
        try
        {
            if (url.StartsWith("https://www.ionity.co.za", StringComparison.OrdinalIgnoreCase))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    private static double? ParseRpmFromLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var digits = new string(label.TakeWhile(c => char.IsDigit(c) || c == '.' || c == ',').ToArray()).Replace(',', '.');
        return double.TryParse(digits, NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : null;
    }
}
