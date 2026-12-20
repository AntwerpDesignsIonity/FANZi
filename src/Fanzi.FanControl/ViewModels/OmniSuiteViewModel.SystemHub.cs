using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v6.3.0 Partial for <see cref="OmniSuiteViewModel"/>:
/// - Sleep / Hibernate AC+DC Timers, Countdown Timer, FANZi Stay-Awake Lock &amp; Stay-Awake Process Detector
/// - Native FANZi Clipboard Manager &amp; Live Clipboard History Viewer
/// - Master Radio &amp; Connection Switches (Wi-Fi, Bluetooth, Ethernet, All Connections)
/// - Screen Resolution Changer + Windows DPI &amp; Live Application Viewport Scaling
/// </summary>
public partial class OmniSuiteViewModel
{
    private readonly SystemControlHubService _sysHub = new();

    // ── Pillar 05 Sidebar Group & Folder Visibility ──────────────────────────
    [ObservableProperty] private bool _isSystemGroupExpanded = true;
    public bool ShowSystemGroup => SelectedSidebarFilter is "All Sections" or "System & Display";
    public string SystemGroupChevron => IsSystemGroupExpanded ? "▾" : "▸";
    partial void OnIsSystemGroupExpandedChanged(bool value) => OnPropertyChanged(nameof(SystemGroupChevron));
    [RelayCommand] private void ToggleSystemGroup() => IsSystemGroupExpanded = !IsSystemGroupExpanded;

    public bool IsSleepClipboardFolder => ActiveFolder == "sleep-clipboard";
    public bool IsRadiosDisplayFolder => ActiveFolder == "radios-display";

    // ── 1. SLEEP / HIBERNATE / STAY-AWAKE DETECTOR ───────────────────────────
    public IReadOnlyList<string> ScheduledPowerActions { get; } = new[] { "Sleep", "Hibernate", "DisplayOff" };

    [ObservableProperty] private double _sleepDisplayAcMin = 10;
    [ObservableProperty] private double _sleepSystemAcMin = 30;
    [ObservableProperty] private double _hibernateAcMin = 60;
    [ObservableProperty] private double _sleepDisplayDcMin = 5;
    [ObservableProperty] private double _sleepSystemDcMin = 15;
    [ObservableProperty] private double _hibernateDcMin = 30;
    [ObservableProperty] private bool _fanziStayAwakeSystem;
    [ObservableProperty] private bool _fanziStayAwakeDisplay;
    [ObservableProperty] private string _selectedCountdownAction = "Sleep";
    [ObservableProperty] private double _countdownMinutes = 30;
    [ObservableProperty] private string _sleepHubStatus = "Configure AC/Battery Sleep & Hibernate timers, engage Stay-Awake, or scan processes keeping Windows awake.";
    [ObservableProperty] private string _overrideProcessName = "";
    public ObservableCollection<StayAwakeBlockerEntry> StayAwakeBlockers { get; } = new();

    public string CountdownMinutesLabel => $"{Math.Round(CountdownMinutes):F0}m";
    partial void OnCountdownMinutesChanged(double value) => OnPropertyChanged(nameof(CountdownMinutesLabel));

    [RelayCommand]
    private void ApplyAllSleepTimers()
    {
        var r = _sysHub.SetPowerTimers(
            (int)Math.Round(SleepDisplayAcMin), (int)Math.Round(SleepSystemAcMin), (int)Math.Round(HibernateAcMin),
            (int)Math.Round(SleepDisplayDcMin), (int)Math.Round(SleepSystemDcMin), (int)Math.Round(HibernateDcMin));
        SleepHubStatus = r.Message;
    }

    [RelayCommand]
    private void DisableAllSleepTimers()
    {
        SleepDisplayAcMin = 0; SleepSystemAcMin = 0; HibernateAcMin = 0;
        SleepDisplayDcMin = 0; SleepSystemDcMin = 0; HibernateDcMin = 0;
        SleepHubStatus = _sysHub.DisableAllSleepAndHibernateTimers().Message;
    }

    [RelayCommand]
    private void ApplyFanziStayAwake()
    {
        SleepHubStatus = _sysHub.SetFanziStayAwake(FanziStayAwakeSystem, FanziStayAwakeDisplay).Message;
    }

    [RelayCommand]
    private void StartPowerCountdown()
    {
        var r = _sysHub.SchedulePowerAction(SelectedCountdownAction, (int)Math.Round(CountdownMinutes));
        SleepHubStatus = r.Message;
    }

    [RelayCommand]
    private void CancelPowerCountdown()
    {
        SleepHubStatus = _sysHub.CancelScheduledPowerAction().Message;
    }

    [RelayCommand]
    private async Task ScanStayAwakeProcessesAsync()
    {
        SleepHubStatus = "Scanning powercfg /requests and active stay-awake processes...";
        var items = await _sysHub.DetectStayAwakeProcessesAsync();
        StayAwakeBlockers.Clear();
        foreach (var item in items) StayAwakeBlockers.Add(item);
        SleepHubStatus = $"Detected {items.Count} wake/stay-awake entry(s) at {DateTime.Now:HH:mm:ss}.";
    }

    [RelayCommand]
    private void OverrideStayAwakeProcess(string? procName)
    {
        string target = string.IsNullOrWhiteSpace(procName) ? OverrideProcessName : procName;
        SleepHubStatus = _sysHub.AddPowerRequestOverride(target).Message;
    }

    // ── 2. NATIVE FANZI CLIPBOARD & LIVE CLIPBOARD VIEWER ────────────────────
    [ObservableProperty] private bool _clipboardAutoCapture = true;
    [ObservableProperty] private int _clipboardTransformIndex = 1;
    [ObservableProperty] private string _clipboardFormatBadge = "Auto-Watching";
    [ObservableProperty] private string _clipboardLivePreview = "(Auto-Capture active — anything you Ctrl+C appears here automatically)";
    [ObservableProperty] private string _clipboardCustomInput = "";
    [ObservableProperty] private string _clipboardStatusText = "● AUTO-CAPTURE ON — Native FANZi Clipboard Viewer watching Ctrl+C live.";
    public ObservableCollection<ClipboardHistoryEntry> ClipboardHistory { get; } = new();

    public IReadOnlyList<string> ClipboardTransformOptions { get; } = new[]
    {
        "🧹 Clean Spaces & Tracking URLs",
        "📊 Tabs / Table → Markdown Table",
        "📄 Tabs / Table → CSV",
        "• Rows → Bullet Summary",
        "{ } Pretty-Print JSON",
        "🔗 Extract URLs, Emails & Figures"
    };

    [RelayCommand]
    private void RefreshClipboardViewer()
    {
        var snap = _sysHub.PollClipboardSnapshot();
        ApplyClipboardSnapshot(snap);
        ClipboardStatusText = $"● Auto-Sync Live ({snap.Category}, {snap.SizeChars:N0} chars, {snap.History.Count} saved items).";
    }

    [RelayCommand]
    private void TransformOmniClipboard()
    {
        string mode = ClipboardTransformIndex switch
        {
            0 => "CleanText", 1 => "TsvToMarkdown", 2 => "TsvToCsv",
            3 => "BulletSummary", 4 => "JsonPretty", 5 => "ExtractEntities", _ => "CleanText"
        };
        var (ok, transformed, msg, snap) = _sysHub.TransformAndCopyClipboard(ClipboardLivePreview, mode, copyToWindows: true);
        if (ok) { ClipboardLivePreview = transformed; ApplyClipboardSnapshot(snap); }
        ClipboardStatusText = "⚡ " + msg;
    }

    [RelayCommand]
    private void ExportOmniClipboard()
    {
        ClipboardStatusText = "💾 " + _sysHub.ExportHistoryMarkdown().Message;
    }

    [RelayCommand]
    private void SaveCustomClip(string? pinFlag)
    {
        bool pin = string.Equals(pinFlag, "pin", StringComparison.OrdinalIgnoreCase);
        var snap = _sysHub.AddCustomClip(ClipboardCustomInput, copyToSystem: true, pin: pin);
        ApplyClipboardSnapshot(snap);
        ClipboardStatusText = pin ? "Saved & pinned clip to FANZi Clipboard + copied to Windows." : "Copied custom text to Windows & FANZi Clipboard.";
    }

    [RelayCommand]
    private void CopyClipBack(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        ClipboardStatusText = _sysHub.RestoreClipToWindows(id).Message;
    }

    [RelayCommand]
    private void TogglePinClip(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var snap = _sysHub.TogglePinClip(id);
        ClipboardHistory.Clear();
        foreach (var h in snap.History) ClipboardHistory.Add(h);
    }

    [RelayCommand]
    private void DeleteClipEntry(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var snap = _sysHub.DeleteClip(id);
        ClipboardHistory.Clear();
        foreach (var h in snap.History) ClipboardHistory.Add(h);
    }

    [RelayCommand]
    private void ClearAllClipboard()
    {
        var r = _sysHub.ClearSystemAndHistoryClipboard(clearHistory: true);
        ClipboardStatusText = r.Message;
        RefreshClipboardViewer();
    }

    private void ApplyClipboardSnapshot(ClipboardSnapshot snap)
    {
        ClipboardFormatBadge = $"{snap.Format} ({snap.SizeChars} chars)";
        ClipboardLivePreview = string.IsNullOrWhiteSpace(snap.CurrentText) ? "(Clipboard is empty)" : snap.CurrentText;
        ClipboardHistory.Clear();
        foreach (var h in snap.History) ClipboardHistory.Add(h);
    }

    // ── 3. WI-FI, BLUETOOTH, ETHERNET & ALL CONNECTIONS ──────────────────────
    [ObservableProperty] private string _radiosStatusText = "Click 'Scan Connections' to inspect Wi-Fi, Bluetooth & Ethernet radios, or toggle any connection below.";
    [ObservableProperty] private string _selectedAdapterName = "";
    public ObservableCollection<RadioConnectionEntry> RadioConnections { get; } = new();

    [RelayCommand]
    private async Task ScanRadioConnectionsAsync()
    {
        var items = await _sysHub.GetConnectionStatesAsync();
        RadioConnections.Clear();
        foreach (var item in items) RadioConnections.Add(item);
        if (string.IsNullOrWhiteSpace(SelectedAdapterName) && items.Count > 0)
            SelectedAdapterName = items[0].Name;
        RadiosStatusText = $"Detected {items.Count} wireless radio(s) & network adapter(s) ({items.Count(i => i.IsEnabled)} active).";
    }

    [RelayCommand]
    private async Task ToggleWifiRadioAsync(string? onOff)
    {
        bool enable = !string.Equals(onOff, "off", StringComparison.OrdinalIgnoreCase);
        RadiosStatusText = (await _sysHub.SetRadioKindStateAsync("WiFi", enable)).Message;
        await ScanRadioConnectionsAsync();
    }

    [RelayCommand]
    private async Task ToggleBluetoothRadioAsync(string? onOff)
    {
        bool enable = !string.Equals(onOff, "off", StringComparison.OrdinalIgnoreCase);
        RadiosStatusText = (await _sysHub.SetRadioKindStateAsync("Bluetooth", enable)).Message;
        await ScanRadioConnectionsAsync();
    }

    [RelayCommand]
    private async Task ToggleAllConnectionsAsync(string? onOff)
    {
        bool enable = !string.Equals(onOff, "off", StringComparison.OrdinalIgnoreCase);
        RadiosStatusText = (await _sysHub.SetAllConnectionsStateAsync(enable)).Message;
        await ScanRadioConnectionsAsync();
    }

    [RelayCommand]
    private async Task ToggleSelectedAdapterAsync(string? onOff)
    {
        bool enable = !string.Equals(onOff, "off", StringComparison.OrdinalIgnoreCase);
        RadiosStatusText = (await _sysHub.SetAdapterStateAsync(SelectedAdapterName, enable)).Message;
        await ScanRadioConnectionsAsync();
    }

    // ── 4. SCREEN RESOLUTION & WINDOWS VIEWPORT / DPI SCALING ────────────────
    public IReadOnlyList<int> WindowsDpiPresets { get; } = new[] { 100, 125, 150, 175, 200 };

    [ObservableProperty] private string _currentDisplaySummary = "Click 'Load Display Modes' to inspect native screen resolutions, refresh rates & DPI scale.";
    [ObservableProperty] private DisplayModeEntry? _selectedDisplayMode;
    [ObservableProperty] private int _selectedWindowsDpi = 100;
    [ObservableProperty] private double _fanziViewportScale = 1.0;
    public ObservableCollection<DisplayModeEntry> SupportedDisplayModes { get; } = new();

    public string FanziViewportScaleLabel => $"{Math.Round(FanziViewportScale * 100):F0}%";

    partial void OnFanziViewportScaleChanged(double value)
    {
        double clamped = Math.Clamp(value, 0.80, 1.35);
        if (Math.Abs(clamped - value) > 0.0001)
        {
            FanziViewportScale = clamped;
            return;
        }
        OnPropertyChanged(nameof(FanziViewportScaleLabel));
    }

    [RelayCommand]
    private void LoadDisplayModes()
    {
        var ov = _sysHub.GetDisplayOverview();
        SupportedDisplayModes.Clear();
        foreach (var m in ov.SupportedModes) SupportedDisplayModes.Add(m);
        SelectedDisplayMode = ov.SupportedModes.FirstOrDefault(m => m.IsCurrent) ?? ov.SupportedModes.FirstOrDefault();
        SelectedWindowsDpi = ov.WindowsDpiPercent;
        CurrentDisplaySummary = $"Active: {ov.CurrentMode.Label} | Windows DPI Scale: {ov.WindowsDpiPercent}% | {ov.SupportedModes.Count} hardware modes detected.";
    }

    [RelayCommand]
    private void ApplySelectedResolution()
    {
        if (SelectedDisplayMode == null)
        {
            CurrentDisplaySummary = "Click 'Load Display Modes' and select a screen resolution first.";
            return;
        }
        var r = _sysHub.SetScreenResolution(SelectedDisplayMode.Width, SelectedDisplayMode.Height, SelectedDisplayMode.RefreshHz);
        CurrentDisplaySummary = r.Message;
    }

    [RelayCommand]
    private void ApplyWindowsDpiScale()
    {
        CurrentDisplaySummary = _sysHub.SetWindowsDpiScalePercent(SelectedWindowsDpi).Message;
    }

    [RelayCommand]
    private void ResetViewportScale() => FanziViewportScale = 1.0;

    [RelayCommand]
    private void OpenWindowsDisplayPanel() => SystemControlHubService.OpenWindowsDisplaySettings();

    // ── 5. TOP BAR TAB & FUNCTION QUICK-JUMP DROPDOWN ────────────────────────
    public sealed record QuickJumpItem(string Label, string Target)
    {
        public override string ToString() => Label;
    }

    public IReadOnlyList<QuickJumpItem> QuickJumpOptions { get; } = new QuickJumpItem[]
    {
        new("▾ Jump to Tab / Tool...", ""),
        new("▸ Sleep, Hibernate & Stay-Awake", "studio:sleep-awake"),
        new("▸ Native Clipboard & Live Viewer", "studio:clipboard"),
        new("▸ Wi-Fi, Bluetooth & All Connections", "studio:radios"),
        new("▸ Screen Resolution & Viewport Scale", "studio:resolution"),
        new("▸ Network Diagnostics & Wireshark .PCAP", "studio:net-pcap"),
        new("▸ Phone Battery Lab & Shizuku", "studio:phone-lab"),
        new("▸ Phone & Local Terminal", "studio:phone-terminal"),
        new("▸ Files, Safe Vault & Quick Share", "studio:vault-files"),
        new("▸ BLE & IoT GATT Debugger", "studio:ble-gatt"),
        new("▸ Strict Focus Lockout", "studio:focus-lockout"),
        new("▸ Antivirus, Spyware & Proxy Fix", "studio:antivirus-proxy"),
        new("── Core Tabs ──", ""),
        new("Dashboard (HUD & Thermal AI)", "tab:0"),
        new("Fans & Smart Curves", "tab:1"),
        new("Sensors & Thermal Heatmap", "tab:2"),
        new("RGB Lighting Studio", "tab:3"),
        new("Tasks & Process Manager", "tab:4"),
        new("Network & NetLimiter", "tab:5"),
        new("Power & Hibernation", "tab:6"),
        new("System Cleaner", "tab:7"),
        new("Tools & Maintenance Hub", "tab:8"),
        new("Thermal Benchmark", "tab:9"),
        new("Alerts & Telemetry Logs", "tab:10"),
        new("Settings & Cloud Sync", "tab:11"),
        new("── Tools Studios ──", ""),
        new("Format Master (USB / ISO)", "studio:format-master"),
        new("Folder-Tree (TreeSize)", "studio:folder-tree"),
        new("7-Zip Multi-Archive Studio", "studio:7zip"),
        new("Screenshots, Wallpaper & Screensaver", "studio:screenshots"),
        new("Network Advisor & IP Changer", "studio:network-advisor"),
        new("OS Diagnostics & Auto-Fix", "studio:os-diagnostics"),
        new("BIOS, UEFI & TPM Deck", "studio:bios"),
        new("USB Port Debugger", "studio:usb-debug"),
        new("Safe Mode Boot Manager", "studio:safe-mode"),
        new("Support Readout & Full PC Tune-Up", "studio:support-hub"),
        new("BSOD & Crash Analyzer", "studio:bsod"),
        new("App Master (Startup & Uninstaller)", "studio:app-master"),
        new("Security, Defender & Drive Bench", "studio:security-bench"),
        new("Per-App Auto Profiles", "studio:auto-profiles"),
        new("Live Gaming HUD", "studio:gaming-hud"),
        new("Built-in Live Visual Tour", "studio:visual-tour"),
    };

    [ObservableProperty] private QuickJumpItem? _selectedQuickJump;

    partial void OnSelectedQuickJumpChanged(QuickJumpItem? value)
    {
        if (value == null || string.IsNullOrEmpty(value.Target)) return;
        string target = value.Target;
        if (target.StartsWith("omni:", StringComparison.Ordinal))
        {
            SelectFolder(target["omni:".Length..]);
        }
        else if (target.StartsWith("tab:", StringComparison.Ordinal) && int.TryParse(target["tab:".Length..], out int tabIdx))
        {
            ActiveFolder = "";
            NavigateCoreTabCallback?.Invoke(tabIdx);
        }
        else if (target.StartsWith("studio:", StringComparison.Ordinal))
        {
            ActiveFolder = "";
            OpenStudioCallback?.Invoke(target["studio:".Length..]);
        }
        SelectedQuickJump = QuickJumpOptions[0];
    }
}
