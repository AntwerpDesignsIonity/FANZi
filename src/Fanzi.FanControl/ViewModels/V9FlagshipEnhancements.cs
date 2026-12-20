using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

// ══════════════════════════════════════════════════════════════════════════════
// v9.0 FLAGSHIP: MARIO AUDIO, MOUSE-FOLLOW AURA, GEAR CONSOLIDATION,
// ZERO-TYPING DROPDOWNS, CLICKABLE BULLET POINTS & CROSS-TAB RELATIONS
// ══════════════════════════════════════════════════════════════════════════════

public partial class MainWindowViewModel
{
    // ── MARIO SOUND ENGINE + MOUSE-FOLLOWING SENSING AURA SETTINGS ──
    public IReadOnlyList<string> MarioSoundPackOptions { get; } = new[]
    {
        "🍄 Ionity Super Mario Pack (Full Relations)",
        "⚡ Subtle Coin & Click Only",
        "🔕 Muted (Silent)"
    };

    [ObservableProperty] private bool _marioSoundEnabled = true;
    [ObservableProperty] private bool _marioHoverCoinEnabled = true;
    [ObservableProperty] private int _marioSoundPackIndex;
    [ObservableProperty] private double _marioSoundVolume = 0.28;
    [ObservableProperty] private bool _mouseFollowAuraEnabled = true;

    public string MarioSoundVolumeText => $"{Math.Round(MarioSoundVolume * 100):F0}%";

    partial void OnMarioSoundEnabledChanged(bool value)
    {
        MarioSoundService.Enabled = value;
        if (value && !_suppressProfileSync && !IsLoading) MarioSoundService.Play("coin", 0.55);
        if (_suppressProfileSync) return;
        _appSettings.MarioSoundEnabled = value;
        _ = SaveSettingsAsync();
    }

    partial void OnMarioHoverCoinEnabledChanged(bool value)
    {
        MarioSoundService.HoverCoinEnabled = value;
        if (_suppressProfileSync) return;
        _appSettings.MarioHoverCoinEnabled = value;
        _ = SaveSettingsAsync();
    }

    partial void OnMarioSoundPackIndexChanged(int value)
    {
        string pack = value switch { 1 => MarioSoundService.PackSubtle, 2 => MarioSoundService.PackMuted, _ => MarioSoundService.PackMario };
        MarioSoundService.SoundPack = pack;
        if (!_suppressProfileSync && !IsLoading && pack != MarioSoundService.PackMuted)
            MarioSoundService.Play("powerup", 0.55);
        if (_suppressProfileSync) return;
        _appSettings.MarioSoundPack = pack;
        _ = SaveSettingsAsync();
    }

    partial void OnMarioSoundVolumeChanged(double value)
    {
        double clamped = Math.Clamp(value, 0.0, 1.0);
        MarioSoundService.MasterVolume = clamped;
        OnPropertyChanged(nameof(MarioSoundVolumeText));
        if (_suppressProfileSync) return;
        _appSettings.MarioSoundVolume = clamped;
        _ = SaveSettingsAsync();
    }

    partial void OnMouseFollowAuraEnabledChanged(bool value)
    {
        if (_suppressProfileSync) return;
        _appSettings.MouseFollowAuraEnabled = value;
        _ = SaveSettingsAsync();
    }

    [RelayCommand]
    private void PlayMarioSample(string? sfx)
    {
        MarioSoundService.Play(string.IsNullOrWhiteSpace(sfx) ? "powerup" : sfx!, 0.70);
    }

    // ── ENLARGED TOP-RIGHT GEAR DROPDOWN: CONSOLIDATES CTRL+K, HUD, TOUR & OVERLAY ──
    public IReadOnlyList<string> GearQuickLaunchItems { get; } = new[]
    {
        "⚙ Choose Tool, Overlay or Tour from Gear...",
        "⌘ Open Command Palette (Ctrl+K)",
        "◈ Toggle Live Gaming HUD (FPS · Watts · Ping)",
        "✦ Start 4-Step Visual Tour",
        "▣ Toggle Desktop Overlay Card (Ctrl+O)",
        "● Minimize Overlay to Floating Ball Form",
        "🍄 Test Mario 1-Up Chime",
        "⚙ Open Full Settings & Cloud Sync Tab"
    };

    [ObservableProperty] private int _selectedGearQuickLaunchIndex;

    partial void OnSelectedGearQuickLaunchIndexChanged(int value)
    {
        if (value <= 0) return;
        ShowSettingsGearPopup = false;
        switch (value)
        {
            case 1: ToggleCommandPaletteCommand.Execute(null); MarioSoundService.Play("appear", 0.55); break;
            case 2: ToggleGamingHudCommand.Execute(null); MarioSoundService.Play("powerup", 0.55); break;
            case 3: StartVisualTourCommand.Execute(null); MarioSoundService.Play("appear", 0.55); break;
            case 4: ToggleMiniOverlayCommand.Execute(null); MarioSoundService.Play("pipe", 0.55); break;
            case 5:
                if (!MiniOverlayVisible) ToggleMiniOverlayCommand.Execute(null);
                OverlayBallMode = true;
                MarioSoundService.Play("pipe", 0.55);
                break;
            case 6: MarioSoundService.Play("1up", 0.70); break;
            case 7: SelectedTabIndex = SettingsTabIndex; break;
        }
        SelectedGearQuickLaunchIndex = 0;
    }

    [RelayCommand]
    private void LaunchFromGear(string? action)
    {
        ShowSettingsGearPopup = false;
        switch (action)
        {
            case "palette": ToggleCommandPaletteCommand.Execute(null); MarioSoundService.Play("appear", 0.55); break;
            case "hud": ToggleGamingHudCommand.Execute(null); MarioSoundService.Play("powerup", 0.55); break;
            case "tour": StartVisualTourCommand.Execute(null); MarioSoundService.Play("appear", 0.55); break;
            case "overlay": ToggleMiniOverlayCommand.Execute(null); MarioSoundService.Play("pipe", 0.55); break;
            case "ball":
                if (!MiniOverlayVisible) ToggleMiniOverlayCommand.Execute(null);
                OverlayBallMode = !OverlayBallMode;
                MarioSoundService.Play("pipe", 0.55);
                break;
        }
    }

    // ── ZERO-TYPING AEDi CO-PILOT INSTANT DROPDOWN ──
    public IReadOnlyList<string> AediInstantDropdownItems { get; } = new[]
    {
        "⚡ Pick 1-Click AEDi Automation (No Typing)...",
        "• Auto-Tune Quiet Cooling & -15°C Silicon",
        "• Boost AAA Gaming FPS + Network Priority",
        "• Free RAM + Flush DNS + Scan System Junk",
        "• Verify CPU, Motherboard VRM & Pump Safety",
        "• Unlock & Sync All Motherboard + OS RGB",
        "• Detect Hidden Apps Blocking Sleep",
        "• Export Full Hardware & Sensor Report"
    };

    [ObservableProperty] private int _selectedAediInstantIndex;

    partial void OnSelectedAediInstantIndexChanged(int value)
    {
        if (value <= 0 || _suppressProfileSync) return;
        switch (value)
        {
            case 1:
                _ = SetCoolingBoostModeCommand.ExecuteAsync("QuietCool");
                AediQuickModeCommand.Execute("Whisper");
                MarioSoundService.Play("powerup", 0.55);
                break;
            case 2:
                _ = SetCoolingBoostModeCommand.ExecuteAsync("MaxTurbo");
                AediQuickModeCommand.Execute("Boost");
                PowerMonitorVm.ApplyPowerPresetCommand.Execute("HighPerf");
                MarioSoundService.Play("powerup", 0.60);
                break;
            case 3:
                _ = SystemCleanerVm.TrimRamCommand.ExecuteAsync(null);
                _ = SystemCleanerVm.FlushDnsCommand.ExecuteAsync(null);
                SelectedTabIndex = 7;
                MarioSoundService.Play("1up", 0.60);
                break;
            case 4:
                SafetyGuardEnabled = true;
                AediAnalyzeSystemCommand.Execute(null);
                MarioSoundService.Play("coin", 0.55);
                break;
            case 5:
                SelectedTabIndex = 3;
                _ = RgbControl.GlobalAnyBoardTakeoverCommand.ExecuteAsync(null);
                MarioSoundService.Play("powerup", 0.55);
                break;
            case 6:
                SelectedTabIndex = 6;
                if (PowerMonitorVm.DetectStayAwakeProcessesCommand.CanExecute(null))
                    PowerMonitorVm.DetectStayAwakeProcessesCommand.Execute(null);
                MarioSoundService.Play("pipe", 0.55);
                break;
            case 7:
                ExportHardwareReportCommand.Execute(null);
                MarioSoundService.Play("1up", 0.60);
                break;
        }
        SelectedAediInstantIndex = 0;
    }

    // ── UNIVERSAL CROSS-TAB RELATION ROUTER (CONNECTS ALL 12 TABS DIRECTLY) ──
    private void WireV9CrossTabRelationsAndMarioAudio()
    {
        RgbControl.RelationJumpCallback = JumpRelation;
        TaskManagerVm.RelationJumpCallback = JumpRelation;
        NetworkManagerVm.RelationJumpCallback = JumpRelation;
        PowerMonitorVm.RelationJumpCallback = JumpRelation;
        SystemCleanerVm.RelationJumpCallback = JumpRelation;
        ToolsVm.RelationJumpCallback = JumpRelation;
        BenchVm.RelationJumpCallback = JumpRelation;
    }

    private void HandleV9TabChanged(int value)
    {
        if (!_suppressProfileSync && !IsLoading)
            MarioSoundService.Play("pipe", 0.45, noStopImportant: true);
        if (value == 5)
            NetworkManagerVm.RefreshQuickAppChoices();
    }

    [RelayCommand]
    public void JumpRelation(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        MarioSoundService.Play("pipe", 0.52);

        if (target.StartsWith("tab:", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(target["tab:".Length..], out int tabIdx) && tabIdx is >= 0 and <= 11)
        {
            SelectedTabIndex = tabIdx;
            return;
        }

        if (target.StartsWith("net:app:", StringComparison.OrdinalIgnoreCase))
        {
            string exe = target["net:app:".Length..].Trim();
            SelectedTabIndex = 5;
            NetworkManagerVm.NetworkSectionIndex = 0;
            if (!string.IsNullOrEmpty(exe))
                NetworkManagerVm.RateLimitAppName = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : exe + ".exe";
            NetworkManagerVm.RefreshQuickAppChoices();
            return;
        }

        if (target.StartsWith("net:sec:", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(target["net:sec:".Length..], out int netSec))
        {
            SelectedTabIndex = 5;
            NetworkManagerVm.NetworkSectionIndex = netSec;
            return;
        }

        if (target.StartsWith("tools:sec:", StringComparison.OrdinalIgnoreCase))
        {
            SelectedTabIndex = 8;
            ToolsVm.SelectToolsSectionCommand.Execute(target["tools:sec:".Length..]);
            return;
        }

        if (target.StartsWith("studio:", StringComparison.OrdinalIgnoreCase))
        {
            OpenLiveStudioCommand.Execute(target["studio:".Length..]);
        }
    }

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
        MarioSoundService.Play("powerup", 0.55);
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
        MarioSoundService.Play("powerup", 0.55);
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
        if (value == 4) { MarioSoundService.Play("1up", 0.55); ExportHardwareReportCommand.Execute(null); }
        else { MarioSoundService.Play("coin", 0.50); _ = RefreshCommand.ExecuteAsync(null); }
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

    public IReadOnlyList<string> AlertThresholdPresets { get; } = new[]
    {
        "⚡ Choose CPU Alert Ceiling (No Typing)...",
        "• Silent Desktop: Warn at 92 °C",
        "• Balanced Gaming: Warn at 85 °C",
        "• Strict Workstation: Warn at 78 °C"
    };

    [ObservableProperty] private int _selectedAlertsPresetIndex;
    [ObservableProperty] private int _selectedAlertThresholdIndex;
    [ObservableProperty] private int _alertsCarouselIndex;
    public string AlertsCarouselBadge => $"{AlertsCarouselIndex + 1} / 3";
    partial void OnAlertsCarouselIndexChanged(int value) => OnPropertyChanged(nameof(AlertsCarouselBadge));

    [RelayCommand] private void NextAlertsCarousel() => AlertsCarouselIndex = (AlertsCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevAlertsCarousel() => AlertsCarouselIndex = (AlertsCarouselIndex + 2) % 3;

    partial void OnSelectedAlertThresholdIndexChanged(int value)
    {
        if (value <= 0 || _suppressProfileSync) return;
        CpuWarningThresholdDegrees = value switch { 1 => 92, 2 => 85, 3 => 78, _ => 85 };
        MarioSoundService.Play("coin", 0.50);
    }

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
        "🍄 Mario Sound FX + Mouse-Follow Sensing Aura",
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
            case 2: MarioSoundEnabled = true; MouseFollowAuraEnabled = true; MarioSoundService.Play("1up", 0.60); break;
            case 3: NeonFrameStyle = "Platinum"; MinimizeToTray = true; CloseToTray = true; break;
            case 4: SaveLocalProfileVaultCommand.Execute(null); MarioSoundService.Play("1up", 0.55); break;
        }
    }
}

// ── TAB 3: RGB STUDIO V9 AUTOMATION DROPDOWN + RELATIONS ──
public sealed partial class RgbControlViewModel
{
    public Action<string>? RelationJumpCallback { get; set; }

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
    [RelayCommand] private void JumpRelation(string? target) => RelationJumpCallback?.Invoke(target ?? "");

    partial void OnV9RgbPresetIndexChanged(int value)
    {
        if (IsTestHostProcess()) return;
        MarioSoundService.Play("powerup", 0.55);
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

// ── TAB 4: TASK MANAGER ZERO-TYPING FILTER DROPDOWN + NETLIMITER BRIDGE ──
[SupportedOSPlatform("windows")]
public sealed partial class TaskManagerViewModel
{
    public Action<string>? RelationJumpCallback { get; set; }

    public IReadOnlyList<string> V9TaskPresets { get; } = new[]
    {
        "📊 Show All Active Processes (Live)",
        "🧠 Sort by Top RAM Hogs",
        "⚡ Sort by Top CPU Hogs",
        "🌐 Filter Browsers (Edge / Chrome)",
        "🎮 Filter Games & Launchers (Steam)",
        "🛠 Filter Dev & System Hosts (dotnet / svchost)"
    };

    [ObservableProperty] private int _v9TaskPresetIndex;
    [ObservableProperty] private bool _autoTrimHighRam = true;
    [ObservableProperty] private int _tasksCarouselIndex;
    public string TasksCarouselBadge => $"{TasksCarouselIndex + 1} / 3";
    partial void OnTasksCarouselIndexChanged(int value) => OnPropertyChanged(nameof(TasksCarouselBadge));

    [RelayCommand] private void NextTasksCarousel() => TasksCarouselIndex = (TasksCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevTasksCarousel() => TasksCarouselIndex = (TasksCarouselIndex + 2) % 3;
    [RelayCommand] private void JumpRelation(string? target) => RelationJumpCallback?.Invoke(target ?? "");

    [RelayCommand]
    private void SendSelectedToNetLimiter()
    {
        var proc = Processes.FirstOrDefault(p => p.IsSelected) ?? Processes.FirstOrDefault();
        string exe = proc?.Name ?? "chrome.exe";
        RelationJumpCallback?.Invoke($"net:app:{exe}");
    }

    partial void OnV9TaskPresetIndexChanged(int value)
    {
        MarioSoundService.Play("coin", 0.45);
        switch (value)
        {
            case 0: Filter = ""; SetSortModeCommand.Execute("RAM"); break;
            case 1: Filter = ""; SetSortModeCommand.Execute("RAM"); break;
            case 2: Filter = ""; SetSortModeCommand.Execute("CPU"); break;
            case 3: Filter = "msedge"; break;
            case 4: Filter = "steam"; break;
            case 5: Filter = "dotnet"; break;
        }
    }
}

// ── TAB 5: NETWORK MANAGER ZERO-TYPING LIVE APP PICKER & CAP DROPDOWN ──
[SupportedOSPlatform("windows")]
public sealed partial class NetworkManagerViewModel
{
    public Action<string>? RelationJumpCallback { get; set; }

    public IReadOnlyList<string> V9NetworkPresets { get; } = new[]
    {
        "📡 Live Traffic + NetLimiter Monitor",
        "⚡ Run Instant Google Ping (8.8.8.8)",
        "🚀 Run Full Mbps Bandwidth Speed Test",
        "🛡 Open Network Advisor & LAN Scanner",
        "📶 Open Wi-Fi, Bluetooth & Radio Switchboard"
    };

    public ObservableCollection<string> DetectedNetAppsDropdown { get; } = new()
    {
        "⚡ Pick Running App (Zero Typing)...",
        "chrome.exe",
        "msedge.exe",
        "steam.exe",
        "discord.exe",
        "onedrive.exe",
        "Teams.exe",
        "Spotify.exe",
        "EpicGamesLauncher.exe"
    };

    public IReadOnlyList<string> QuickCapDropdownItems { get; } = new[]
    {
        "⚡ Pick Bandwidth Action...",
        "• Cap at 512 kbps (Background Saver)",
        "• Cap at 2 Mbps (Updater Limit)",
        "• Cap at 5 Mbps (Standard Stream)",
        "• Cap at 10 Mbps (HD Gaming Safe)",
        "• Cap at 25 Mbps (High Speed)",
        "⛔ Block App Internet (Windows Firewall)",
        "✓ Unblock & Restore Full Speed"
    };

    [ObservableProperty] private int _v9NetworkPresetIndex;
    [ObservableProperty] private int _selectedNetAppDropdownIndex;
    [ObservableProperty] private int _selectedQuickCapIndex;
    [ObservableProperty] private int _netCarouselIndex;
    public string NetCarouselBadge => $"{NetCarouselIndex + 1} / 3";
    partial void OnNetCarouselIndexChanged(int value) => OnPropertyChanged(nameof(NetCarouselBadge));

    [RelayCommand] private void NextNetCarousel() => NetCarouselIndex = (NetCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevNetCarousel() => NetCarouselIndex = (NetCarouselIndex + 2) % 3;
    [RelayCommand] private void JumpRelation(string? target) => RelationJumpCallback?.Invoke(target ?? "");

    public void RefreshQuickAppChoices()
    {
        try
        {
            var liveNames = ActiveProcesses
                .Select(p => p.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n : n + ".exe")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .ToList();

            var defaults = new[] { "chrome.exe", "msedge.exe", "steam.exe", "discord.exe", "onedrive.exe", "Teams.exe" };
            foreach (var d in defaults)
            {
                if (!liveNames.Contains(d, StringComparer.OrdinalIgnoreCase))
                    liveNames.Add(d);
            }

            DetectedNetAppsDropdown.Clear();
            DetectedNetAppsDropdown.Add("⚡ Pick Running App (Zero Typing)...");
            foreach (var app in liveNames)
                DetectedNetAppsDropdown.Add(app);
        }
        catch { }
    }

    partial void OnSelectedNetAppDropdownIndexChanged(int value)
    {
        if (value <= 0 || value >= DetectedNetAppsDropdown.Count) return;
        RateLimitAppName = DetectedNetAppsDropdown[value];
        MarioSoundService.Play("coin", 0.45);
    }

    partial void OnSelectedQuickCapIndexChanged(int value)
    {
        if (value <= 0) return;
        if (string.IsNullOrWhiteSpace(RateLimitAppName) && DetectedNetAppsDropdown.Count > 1)
            RateLimitAppName = DetectedNetAppsDropdown[1];

        switch (value)
        {
            case 1: ApplyPresetLimitCommand.Execute("512"); MarioSoundService.Play("powerup", 0.50); break;
            case 2: ApplyPresetLimitCommand.Execute("2000"); MarioSoundService.Play("powerup", 0.50); break;
            case 3: ApplyPresetLimitCommand.Execute("5000"); MarioSoundService.Play("powerup", 0.50); break;
            case 4: ApplyPresetLimitCommand.Execute("10000"); MarioSoundService.Play("powerup", 0.50); break;
            case 5: ApplyPresetLimitCommand.Execute("25000"); MarioSoundService.Play("powerup", 0.50); break;
            case 6: if (BlockAppCommand.CanExecute(null)) BlockAppCommand.Execute(null); MarioSoundService.Play("stomp", 0.55); break;
            case 7: if (UnblockAppCommand.CanExecute(null)) UnblockAppCommand.Execute(null); MarioSoundService.Play("1up", 0.55); break;
        }
        SelectedQuickCapIndex = 0;
    }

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

// ── TAB 6: POWER MONITOR ZERO-TYPING SLEEP SCHEDULE DROPDOWN + RELATIONS ──
[SupportedOSPlatform("windows")]
public sealed partial class PowerMonitorViewModel
{
    public Action<string>? RelationJumpCallback { get; set; }

    public IReadOnlyList<string> V9PowerPresets { get; } = new[]
    {
        "⚖ Balanced Smart Eco (Default)",
        "🌿 Ultra Eco Saver (70% CPU Cap)",
        "🚀 High Performance Gaming",
        "⚡ Ultimate Workstation Uncapped",
        "🔍 Scan Apps Blocking Sleep Now"
    };

    public IReadOnlyList<string> QuickSleepTimerPresets { get; } = new[]
    {
        "⏱ Pick 1-Click Sleep Schedule (Zero Typing)...",
        "• Workstation Always Awake (0m Sleep / 15m Screen)",
        "• Office Balanced (10m Screen / 30m Sleep / 60m Hib)",
        "• Laptop Battery Saver (5m Screen / 15m Sleep / 30m Hib)",
        "• Presentation / Movie Mode (Never Turn Screen Off)"
    };

    [ObservableProperty] private int _v9PowerPresetIndex;
    [ObservableProperty] private int _selectedSleepPresetIndex;
    [ObservableProperty] private int _powerCarouselIndex;
    public string PowerCarouselBadge => $"{PowerCarouselIndex + 1} / 3";
    partial void OnPowerCarouselIndexChanged(int value) => OnPropertyChanged(nameof(PowerCarouselBadge));

    [RelayCommand] private void NextPowerCarousel() => PowerCarouselIndex = (PowerCarouselIndex + 1) % 3;
    [RelayCommand] private void PrevPowerCarousel() => PowerCarouselIndex = (PowerCarouselIndex + 2) % 3;
    [RelayCommand] private void JumpRelation(string? target) => RelationJumpCallback?.Invoke(target ?? "");

    partial void OnSelectedSleepPresetIndexChanged(int value)
    {
        if (value <= 0) return;
        switch (value)
        {
            case 1: DisplayTimeoutMin = 15; SleepTimeoutMin = 0; HibernateTimeoutMin = 0; break;
            case 2: DisplayTimeoutMin = 10; SleepTimeoutMin = 30; HibernateTimeoutMin = 60; break;
            case 3: DisplayTimeoutMin = 5; SleepTimeoutMin = 15; HibernateTimeoutMin = 30; DisplayDcTimeoutMin = 3; SleepDcTimeoutMin = 10; break;
            case 4: if (KeepAwakeTimersCommand.CanExecute(null)) KeepAwakeTimersCommand.Execute(null); MarioSoundService.Play("powerup", 0.55); SelectedSleepPresetIndex = 0; return;
        }
        if (ApplyTimersCommand.CanExecute(null)) ApplyTimersCommand.Execute(null);
        MarioSoundService.Play("powerup", 0.55);
        SelectedSleepPresetIndex = 0;
    }

    partial void OnV9PowerPresetIndexChanged(int value)
    {
        MarioSoundService.Play("powerup", 0.50);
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

// ── TAB 7: SYSTEM CLEANER V9 AUTOMATION DROPDOWN + RELATIONS ──
[SupportedOSPlatform("windows")]
public sealed partial class SystemCleanerViewModel
{
    public Action<string>? RelationJumpCallback { get; set; }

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
    [RelayCommand] private void JumpRelation(string? target) => RelationJumpCallback?.Invoke(target ?? "");

    partial void OnV9CleanerPresetIndexChanged(int value)
    {
        MarioSoundService.Play("1up", 0.55);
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

// ── TAB 8: TOOLS SUITE ZERO-TYPING SNIPPET & FOLDER DROPDOWNS + RELATIONS ──
[SupportedOSPlatform("windows")]
public sealed partial class ToolsViewModel
{
    public Action<string>? RelationJumpCallback { get; set; }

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

    public IReadOnlyList<string> QuickClipboardTemplates { get; } = new[]
    {
        "⚡ Insert Ready Snippet (Zero Typing)...",
        "• Ionity Support Header (www.ionity.co.za)",
        "• Markdown 3-Column Table Template",
        "• Windows Network & DNS Reset Snippet",
        "• Timestamped Diagnostic Sign-Off"
    };

    [ObservableProperty] private int _v9SelectedToolDropdownIndex;
    [ObservableProperty] private int _selectedClipTemplateIndex;
    [ObservableProperty] private int _toolsCarouselIndex;
    public string ToolsCarouselBadge => $"{ToolsCarouselIndex + 1} / 4";
    partial void OnToolsCarouselIndexChanged(int value) => OnPropertyChanged(nameof(ToolsCarouselBadge));

    [RelayCommand] private void NextToolsCarousel() => ToolsCarouselIndex = (ToolsCarouselIndex + 1) % 4;
    [RelayCommand] private void PrevToolsCarousel() => ToolsCarouselIndex = (ToolsCarouselIndex + 3) % 4;
    [RelayCommand] private void JumpRelation(string? target) => RelationJumpCallback?.Invoke(target ?? "");

    partial void OnSelectedClipTemplateIndexChanged(int value)
    {
        if (value <= 0) return;
        string snippet = value switch
        {
            1 => "Ionity Global (Pty) Ltd — Official Technical Readout · https://www.ionity.co.za · ai@ionity.today",
            2 => "| System / Module | Status | Notes |\n| --- | --- | --- |\n| Core Node | Online | Verified by FANZi v9.0 |",
            3 => "ipconfig /flushdns; netsh winsock reset; netsh int ip reset",
            4 => $"[Verified {DateTime.Now:yyyy-MM-dd HH:mm}] — FANZi IO-nity Automated Diagnostic Pass.",
            _ => ""
        };
        if (!string.IsNullOrEmpty(snippet))
        {
            ToolsClipboardInput = snippet;
            SaveToolsClipCommand.Execute("pin");
            MarioSoundService.Play("coin", 0.55);
        }
        SelectedClipTemplateIndex = 0;
    }

    partial void OnV9SelectedToolDropdownIndexChanged(int value)
    {
        if (value >= 0 && value < V9StudioDirectory.Length)
        {
            MarioSoundService.Play("pipe", 0.45);
            SelectToolsSectionCommand.Execute(V9StudioDirectory[value].SectionId);
        }
    }
}

// ── TAB 9: THERMAL BENCH V9 PRESET DROPDOWN + RELATIONS ──
public sealed partial class ThermalBenchViewModel
{
    public Action<string>? RelationJumpCallback { get; set; }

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
    [RelayCommand] private void JumpRelation(string? target) => RelationJumpCallback?.Invoke(target ?? "");

    partial void OnV9BenchPresetIndexChanged(int value)
    {
        if (IsRunning) return;
        MarioSoundService.Play("coin", 0.50);
        switch (value)
        {
            case 0: if (DurationChoices.Contains(60)) LoadSeconds = 60; Threads = ThreadChoices.LastOrDefault(); break;
            case 1: if (DurationChoices.Contains(30)) LoadSeconds = 30; Threads = ThreadChoices.LastOrDefault(); break;
            case 2: if (DurationChoices.Contains(120)) LoadSeconds = 120; Threads = ThreadChoices.LastOrDefault(); break;
            case 3: if (DurationChoices.Contains(30)) LoadSeconds = 30; Threads = 1; break;
        }
    }
}
