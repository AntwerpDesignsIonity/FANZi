using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

// ══════════════════════════════════════════════════════════════════════════════
// v9.0.0 FLAGSHIP ALL-12-TABS AUTOMATION, DROPDOWNS & CAROUSELS
// Expands and simplifies every tab without removing any existing control!
// ══════════════════════════════════════════════════════════════════════════════

public partial class MainWindowViewModel
{
    // ── TAB 0: DASHBOARD MASTER AUTOMATION DROPDOWN ──
    public IReadOnlyList<string> DashboardAutomationPresets { get; } = new[]
    {
        "⚡ Smart Balanced + Safety Guard (Recommended)",
        "🔇 Whisper Silent Studio (Quiet Cool -15°C)",
        "🎮 AAA Gaming Max FPS + Active Cooling",
        "🎬 Creator Render + Max VRM Airflow",
        "🌿 Ultra Eco Power & RAM Saver"
    };

    [ObservableProperty] private int _selectedDashboardPresetIndex;

    partial void OnSelectedDashboardPresetIndexChanged(int value)
    {
        if (_suppressProfileSync || IsLoading) return;
        switch (value)
        {
            case 0:
                SafetyGuardEnabled = true;
                AutoProfilesEnabled = true;
                AediQuickModeCommand.Execute("Balanced");
                break;
            case 1:
                SafetyGuardEnabled = true;
                _ = SetCoolingBoostModeCommand.ExecuteAsync("QuietCool");
                AediQuickModeCommand.Execute("Whisper");
                break;
            case 2:
                SafetyGuardEnabled = true;
                _ = SetCoolingBoostModeCommand.ExecuteAsync("MaxTurbo");
                AediQuickModeCommand.Execute("Boost");
                PowerMonitorVm.ApplyPowerPresetCommand.Execute("HighPerf");
                break;
            case 3:
                SafetyGuardEnabled = true;
                _ = CoolCpuAndBoardNowCommand.ExecuteAsync(null);
                break;
            case 4:
                _ = SetCoolingBoostModeCommand.ExecuteAsync("QuietCool");
                PowerMonitorVm.ApplyPowerPresetCommand.Execute("UltraEco");
                _ = SystemCleanerVm.TrimRamCommand.ExecuteAsync(null);
                break;
        }
    }

    // ── TAB 1: FANS AUTOMATION DROPDOWN + 3-SLIDE COOLING CAROUSEL ──
    public IReadOnlyList<string> FansAutomationPresets { get; } = new[]
    {
        "🛡 Auto Dual-Sensor (CPU + Motherboard VRM)",
        "❄ Quiet Cool (-15°C Turbo Spike Off)",
        "⚙ Gaming Early Ramp (75% Duty)",
        "🔥 Heavy Render Soak (90% CPU + Board)",
        "🚨 100% Max Blast (Pumps Protected)"
    };

    [ObservableProperty] private int _selectedFansPresetIndex;
    [ObservableProperty] private int _fansCarouselIndex;
    public string FansCarouselBadge => $"{FansCarouselIndex + 1} / 3";
    partial void OnFansCarouselIndexChanged(int value) => OnPropertyChanged(nameof(FansCarouselBadge));

    [RelayCommand] private void NextFansCarousel() => FansCarouselIndex = (FansCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevFansCarousel() => FansCarouselIndex = (FansCarouselIndex + 2) % 3;

    partial void OnSelectedFansPresetIndexChanged(int value)
    {
        if (_suppressProfileSync || IsLoading) return;
        switch (value)
        {
            case 0:
                LinkBoardFansToVrmTemp = true;
                SafetyGuardEnabled = true;
                _ = UnlockAllCoolingAndOemCommand.ExecuteAsync(null);
                break;
            case 1:
                _ = SetCoolingBoostModeCommand.ExecuteAsync("QuietCool");
                break;
            case 2:
                SetCpuFanDesiredPercent(75);
                MotherboardCoolingDutyPercent = 72;
                _ = ApplyCpuAndBoardCoolingCommand.ExecuteAsync(null);
                break;
            case 3:
                SetCpuFanDesiredPercent(90);
                MotherboardCoolingDutyPercent = 88;
                _ = ApplyCpuAndBoardCoolingCommand.ExecuteAsync(null);
                break;
            case 4:
                _ = MaxBlastAllCoolingCommand.ExecuteAsync(null);
                break;
        }
    }

    // ── TAB 2: SENSORS FILTER DROPDOWN + 3-SLIDE TELEMETRY CAROUSEL ──
    public IReadOnlyList<string> SensorWatchPresets { get; } = new[]
    {
        "📡 Watch All Hardware Sensors (Live 1s)",
        "🧠 Focus: CPU Package & Per-Core Heatmap",
        "🔌 Focus: Motherboard VRM & Chipset Zones",
        "🎮 Focus: GPU Core, Hot Spot & Board Power",
        "💾 Export Full Hardware Sensor Report"
    };

    [ObservableProperty] private int _selectedSensorWatchIndex;
    [ObservableProperty] private int _sensorsCarouselIndex;
    public string SensorsCarouselBadge => $"{SensorsCarouselIndex + 1} / 3";
    partial void OnSensorsCarouselIndexChanged(int value) => OnPropertyChanged(nameof(SensorsCarouselBadge));

    [RelayCommand] private void NextSensorsCarousel() => SensorsCarouselIndex = (SensorsCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevSensorsCarousel() => SensorsCarouselIndex = (SensorsCarouselIndex + 2) % 3;

    partial void OnSelectedSensorWatchIndexChanged(int value)
    {
        if (_suppressProfileSync || IsLoading) return;
        if (value == 4) ExportHardwareReportCommand.Execute(null);
        else _ = RefreshCommand.ExecuteAsync(null);
    }

    // ── TAB 10: ALERTS & LOGS AUTOMATION DROPDOWN + 3-SLIDE CAROUSEL ──
    public IReadOnlyList<string> AlertsAutomationPresets { get; } = new[]
    {
        "🛡 Active Self-Heal (Toast + 100% Guard at 95°C)",
        "📋 Filter: All Telemetry & App Logs",
        "⚠ Filter: Warnings Only (WARN)",
        "🛑 Filter: Errors Only (ERROR)",
        "💾 Snapshot Local 512 KB Telemetry Now"
    };

    [ObservableProperty] private int _selectedAlertsPresetIndex;
    [ObservableProperty] private int _alertsCarouselIndex;
    public string AlertsCarouselBadge => $"{AlertsCarouselIndex + 1} / 3";
    partial void OnAlertsCarouselIndexChanged(int value) => OnPropertyChanged(nameof(AlertsCarouselBadge));

    [RelayCommand] private void NextAlertsCarousel() => AlertsCarouselIndex = (AlertsCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevAlertsCarousel() => AlertsCarouselIndex = (AlertsCarouselIndex + 2) % 3;

    partial void OnSelectedAlertsPresetIndexChanged(int value)
    {
        if (_suppressProfileSync || IsLoading) return;
        switch (value)
        {
            case 0: SafetyGuardEnabled = true; ToastNotificationsEnabled = true; SetLogFilterCommand.Execute("All"); break;
            case 1: SetLogFilterCommand.Execute("All"); break;
            case 2: SetLogFilterCommand.Execute("WARN"); break;
            case 3: SetLogFilterCommand.Execute("ERROR"); break;
            case 4: _ = SyncTelemetryNowCommand.ExecuteAsync(null); break;
        }
    }

    // ── TAB 11: SETTINGS QUICK-CATEGORY DROPDOWN + 3-SLIDE CAROUSEL ──
    public IReadOnlyList<string> SettingsQuickPresets { get; } = new[]
    {
        "💎 Signature Ionity Light-Blue Border + Auto Guard",
        "🌈 Full Spectrum Neon RGB Border + Gaming HUD",
        "🤫 Stealth Minimal (Platinum Frame + Quiet Tray)",
        "💾 Backup Local Profile Vault Now"
    };

    [ObservableProperty] private int _selectedSettingsPresetIndex;
    [ObservableProperty] private int _settingsCarouselIndex;
    public string SettingsCarouselBadge => $"{SettingsCarouselIndex + 1} / 3";
    partial void OnSettingsCarouselIndexChanged(int value) => OnPropertyChanged(nameof(SettingsCarouselBadge));

    [RelayCommand] private void NextSettingsCarousel() => SettingsCarouselIndex = (SettingsCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevSettingsCarousel() => SettingsCarouselIndex = (SettingsCarouselIndex + 2) % 3;

    partial void OnSelectedSettingsPresetIndexChanged(int value)
    {
        if (_suppressProfileSync || IsLoading) return;
        switch (value)
        {
            case 0: NeonFrameStyle = "LightBlue"; SafetyGuardEnabled = true; break;
            case 1: NeonFrameStyle = "NeonRGB"; OverlayGamingHudMode = true; break;
            case 2: NeonFrameStyle = "Platinum"; MinimizeToTray = true; CloseToTray = true; break;
            case 3: SaveLocalProfileVaultCommand.Execute(null); break;
        }
    }
}

// ── TAB 3: RGB STUDIO V9 AUTOMATION DROPDOWN + 3-SLIDE CAROUSEL ──
public sealed partial class RgbControlViewModel
{
    public IReadOnlyList<string> V9RgbAutomationPresets { get; } = new[]
    {
        "⚡ Sync All Boards + RAM + GPU + Windows 11",
        "💎 Signature Ionity Light Blue (#38BDF8)",
        "🟣 Cyber Violet Wave (#8B5CF6)",
        "🌡 Thermal Reactive Heatmap",
        "🌈 Hyper Rainbow Spectrum",
        "🌑 Night Stealth Blackout"
    };

    [ObservableProperty] private int _v9RgbPresetIndex;
    [ObservableProperty] private int _rgbCarouselIndex;
    public string RgbCarouselBadge => $"{RgbCarouselIndex + 1} / 3";
    partial void OnRgbCarouselIndexChanged(int value) => OnPropertyChanged(nameof(RgbCarouselBadge));

    [RelayCommand] private void NextRgbCarousel() => RgbCarouselIndex = (RgbCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevRgbCarousel() => RgbCarouselIndex = (RgbCarouselIndex + 2) % 3;

    partial void OnV9RgbPresetIndexChanged(int value)
    {
        if (IsTestHostProcess()) return;
        switch (value)
        {
            case 0: _ = GlobalAnyBoardTakeoverCommand.ExecuteAsync(null); break;
            case 1: _ = QuickGlobalColorCommand.ExecuteAsync("#38BDF8"); break;
            case 2: ApplyStudioSceneCommand.Execute("CyberViolet"); break;
            case 3: ApplyStudioSceneCommand.Execute("ThermalSync"); break;
            case 4: ApplyStudioSceneCommand.Execute("HyperRainbow"); break;
            case 5: ApplyStudioSceneCommand.Execute("StealthOff"); break;
        }
    }
}

// ── TAB 4: TASK MANAGER V9 AUTOMATION DROPDOWN + 3-SLIDE CAROUSEL ──
[SupportedOSPlatform("windows")]
public sealed partial class TaskManagerViewModel
{
    public IReadOnlyList<string> V9TaskPresets { get; } = new[]
    {
        "📊 Show All Active Processes (Live)",
        "🧠 Sort by Top RAM Hogs",
        "⚡ Sort by Top CPU Hogs",
        "🌐 Filter Browsers (Chrome / Edge / Brave)",
        "🎮 Filter Games & Launchers (Steam / Epic)"
    };

    [ObservableProperty] private int _v9TaskPresetIndex;
    [ObservableProperty] private bool _autoTrimHighRam = true;
    [ObservableProperty] private int _tasksCarouselIndex;
    public string TasksCarouselBadge => $"{TasksCarouselIndex + 1} / 3";
    partial void OnTasksCarouselIndexChanged(int value) => OnPropertyChanged(nameof(TasksCarouselBadge));

    [RelayCommand] private void NextTasksCarousel() => TasksCarouselIndex = (TasksCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevTasksCarousel() => TasksCarouselIndex = (TasksCarouselIndex + 2) % 3;

    partial void OnV9TaskPresetIndexChanged(int value)
    {
        switch (value)
        {
            case 0: Filter = ""; SetSortModeCommand.Execute("RAM"); break;
            case 1: Filter = ""; SetSortModeCommand.Execute("RAM"); break;
            case 2: Filter = ""; SetSortModeCommand.Execute("CPU"); break;
            case 3: Filter = "msedge"; break;
            case 4: Filter = "steam"; break;
        }
    }
}

// ── TAB 5: NETWORK MANAGER V9 AUTOMATION DROPDOWN + 3-SLIDE CAROUSEL ──
[SupportedOSPlatform("windows")]
public sealed partial class NetworkManagerViewModel
{
    public IReadOnlyList<string> V9NetworkPresets { get; } = new[]
    {
        "📡 Live Traffic + NetLimiter Monitor",
        "⚡ Run Instant Google Ping (8.8.8.8)",
        "🚀 Run Full Mbps Bandwidth Speed Test",
        "🛡 Open Network Advisor & LAN Scanner",
        "📶 Open Wi-Fi, Bluetooth & Radio Switchboard"
    };

    [ObservableProperty] private int _v9NetworkPresetIndex;
    [ObservableProperty] private int _netCarouselIndex;
    public string NetCarouselBadge => $"{NetCarouselIndex + 1} / 3";
    partial void OnNetCarouselIndexChanged(int value) => OnPropertyChanged(nameof(NetCarouselBadge));

    [RelayCommand] private void NextNetCarousel() => NetCarouselIndex = (NetCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevNetCarousel() => NetCarouselIndex = (NetCarouselIndex + 2) % 3;

    partial void OnV9NetworkPresetIndexChanged(int value)
    {
        switch (value)
        {
            case 0: NetworkSectionIndex = 0; break;
            case 1: NetworkSectionIndex = 0; if (PingGoogleCommand.CanExecute(null)) PingGoogleCommand.Execute(null); break;
            case 2: NetworkSectionIndex = 0; if (RunSpeedTestCommand.CanExecute(null)) RunSpeedTestCommand.Execute(null); break;
            case 3: NetworkSectionIndex = 1; break;
            case 4: NetworkSectionIndex = 2; break;
        }
    }
}

// ── TAB 6: POWER MONITOR V9 AUTOMATION DROPDOWN + 3-SLIDE CAROUSEL ──
[SupportedOSPlatform("windows")]
public sealed partial class PowerMonitorViewModel
{
    public IReadOnlyList<string> V9PowerPresets { get; } = new[]
    {
        "⚖ Balanced Smart Eco (Default)",
        "🌿 Ultra Eco Saver (70% CPU Cap)",
        "🚀 High Performance Gaming",
        "⚡ Ultimate Workstation Uncapped",
        "🔍 Scan Apps Blocking Sleep Now"
    };

    [ObservableProperty] private int _v9PowerPresetIndex;
    [ObservableProperty] private int _powerCarouselIndex;
    public string PowerCarouselBadge => $"{PowerCarouselIndex + 1} / 3";
    partial void OnPowerCarouselIndexChanged(int value) => OnPropertyChanged(nameof(PowerCarouselBadge));

    [RelayCommand] private void NextPowerCarousel() => PowerCarouselIndex = (PowerCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevPowerCarousel() => PowerCarouselIndex = (PowerCarouselIndex + 2) % 3;

    partial void OnV9PowerPresetIndexChanged(int value)
    {
        switch (value)
        {
            case 0: ApplyPowerPresetCommand.Execute("Balanced"); break;
            case 1: ApplyPowerPresetCommand.Execute("UltraEco"); break;
            case 2: ApplyPowerPresetCommand.Execute("HighPerf"); break;
            case 3: ApplyPowerPresetCommand.Execute("Ultimate"); break;
            case 4: if (DetectStayAwakeProcessesCommand.CanExecute(null)) DetectStayAwakeProcessesCommand.Execute(null); break;
        }
    }
}

// ── TAB 7: SYSTEM CLEANER V9 AUTOMATION DROPDOWN + 3-SLIDE CAROUSEL ──
[SupportedOSPlatform("windows")]
public sealed partial class SystemCleanerViewModel
{
    public IReadOnlyList<string> V9CleanerPresets { get; } = new[]
    {
        "✨ Ready — Choose 1-Click Automated Tune-Up",
        "⚡ Express Memory & DNS Refresh (Safe)",
        "🔍 Deep Scan Temp & Browser Caches",
        "💾 SSD Optimise (TRIM) C: Drive"
    };

    [ObservableProperty] private int _v9CleanerPresetIndex;
    [ObservableProperty] private int _cleanerCarouselIndex;
    public string CleanerCarouselBadge => $"{CleanerCarouselIndex + 1} / 3";
    partial void OnCleanerCarouselIndexChanged(int value) => OnPropertyChanged(nameof(CleanerCarouselBadge));

    [RelayCommand] private void NextCleanerCarousel() => CleanerCarouselIndex = (CleanerCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevCleanerCarousel() => CleanerCarouselIndex = (CleanerCarouselIndex + 2) % 3;

    partial void OnV9CleanerPresetIndexChanged(int value)
    {
        switch (value)
        {
            case 1:
                if (TrimRamCommand.CanExecute(null)) TrimRamCommand.Execute(null);
                if (FlushDnsCommand.CanExecute(null)) FlushDnsCommand.Execute(null);
                break;
            case 2:
                if (ScanCommand.CanExecute(null)) ScanCommand.Execute(null);
                break;
            case 3:
                if (OptimiseDriveCommand.CanExecute(null)) OptimiseDriveCommand.Execute(null);
                break;
        }
    }
}

// ── TAB 8: TOOLS SUITE V9 STUDIO JUMP DROPDOWN + 4-SLIDE CAROUSEL ──
[SupportedOSPlatform("windows")]
public sealed partial class ToolsViewModel
{
    private static readonly (string Label, string SectionId)[] V9StudioDirectory =
    {
        ("01 · Drivers & Disk S.M.A.R.T.", "0"),
        ("02 · OS Diagnostics & Auto-Fix", "1"),
        ("03 · Folder-Tree (TreeSize Free)", "2"),
        ("04 · 7-Zip Multi-Archive Studio", "3"),
        ("05 · Format Master (USB / ISO)", "4"),
        ("06 · Capture, Wallpaper & Screens", "5"),
        ("07 · BIOS, UEFI & TPM 2.0", "6"),
        ("08 · USB Port Debugger", "7"),
        ("09 · Safe Mode Boot Manager", "8"),
        ("10 · Support Readout & Tune-Up", "9"),
        ("11 · BSOD & Crash Analyzer", "10"),
        ("12 · App Master & Startup", "11"),
        ("13 · Security, Defender & Drive Bench", "12"),
        ("14 · Native Clipboard & Live Viewer", "13"),
        ("15 · Screen Resolution & DPI Scale", "14"),
        ("16 · Phone Lab, Safe Vault, BLE & AV", "15")
    };

    public IReadOnlyList<string> V9ToolsDropdownItems { get; } = V9StudioDirectory.Select(x => x.Label).ToArray();

    [ObservableProperty] private int _v9SelectedToolDropdownIndex;
    [ObservableProperty] private int _toolsCarouselIndex;
    public string ToolsCarouselBadge => $"{ToolsCarouselIndex + 1} / 4";
    partial void OnToolsCarouselIndexChanged(int value) => OnPropertyChanged(nameof(ToolsCarouselBadge));

    [RelayCommand] private void NextToolsCarousel() => ToolsCarouselIndex = (ToolsCarouselIndex + 1) % 4;
    [RelayCommand] private void PrevToolsCarousel() => ToolsCarouselIndex = (ToolsCarouselIndex + 3) % 4;

    partial void OnV9SelectedToolDropdownIndexChanged(int value)
    {
        if (value >= 0 && value < V9StudioDirectory.Length)
            SelectToolsSectionCommand.Execute(V9StudioDirectory[value].SectionId);
    }
}

// ── TAB 9: THERMAL BENCH V9 PRESET DROPDOWN + 3-SLIDE CAROUSEL ──
public sealed partial class ThermalBenchViewModel
{
    public IReadOnlyList<string> V9BenchPresets { get; } = new[]
    {
        "⏱ Standard 60s All-Core Cooler Test",
        "⚡ Quick 30s Thermal Pulse",
        "🔥 Extended 120s Heavy Soak",
        "🧵 Single-Core Boost Check (1 Thread)"
    };

    [ObservableProperty] private int _v9BenchPresetIndex;
    [ObservableProperty] private int _benchCarouselIndex;
    public string BenchCarouselBadge => $"{BenchCarouselIndex + 1} / 3";
    partial void OnBenchCarouselIndexChanged(int value) => OnPropertyChanged(nameof(BenchCarouselBadge));

    [RelayCommand] private void NextBenchCarousel() => BenchCarouselIndex = (BenchCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevBenchCarousel() => BenchCarouselIndex = (BenchCarouselIndex + 2) % 3;

    partial void OnV9BenchPresetIndexChanged(int value)
    {
        if (IsRunning) return;
        switch (value)
        {
            case 0: if (DurationChoices.Contains(60)) LoadSeconds = 60; Threads = ThreadChoices.LastOrDefault(); break;
            case 1: if (DurationChoices.Contains(30)) LoadSeconds = 30; Threads = ThreadChoices.LastOrDefault(); break;
            case 2: if (DurationChoices.Contains(120)) LoadSeconds = 120; Threads = ThreadChoices.LastOrDefault(); break;
            case 3: if (DurationChoices.Contains(30)) LoadSeconds = 30; Threads = 1; break;
        }
    }
}
