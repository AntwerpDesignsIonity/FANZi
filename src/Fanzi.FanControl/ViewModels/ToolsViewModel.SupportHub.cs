using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services.Tools;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v5.1.0 PC Maintenance &amp; Support Readout Hub partial for <see cref="ToolsViewModel"/>:
/// - Section 9: Support Readout, 1-Click Support Pack (.zip), Full PC Tune-Up Wizard &amp; Health Trend History
/// - Section 10: BSOD &amp; Windows Crash Analyzer (BlueScreenView Lite)
/// - Section 11: App Master (Startup Manager + Clean App Uninstaller &amp; Leftover Scanner)
/// - Section 12: Windows Security / Defender / BitLocker Hub + Drive Speed Bench, Battery Health &amp; Hardware Faults
/// </summary>
public sealed partial class ToolsViewModel
{
    private readonly SupportReadoutService _supportReadout = new();
    private readonly BsodCrashAnalyzerService _bsodAnalyzer = new();
    private readonly AppMasterService _appMaster = new();
    private readonly SecurityDefenderService _securityHub = new();
    private readonly HardwareCheckBenchService _hwCheck = new();
    private readonly MaintenanceWizardService _maintenance = new();

    private SupportDossierSnapshot? _lastDossier;

    // ══════════════════════════════════════════════════════════════════════════
    // SECTION 9: SUPPORT READOUT, SUPPORT PACK (.ZIP), TUNE-UP WIZARD & TRENDS
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<SupportSpecRow> SupportSpecRows { get; } = new();
    public ObservableCollection<HealthTrendEntry> HealthTrendHistory { get; } = new();

    [ObservableProperty] private bool _isSupportReadoutBusy;
    [ObservableProperty] private string _supportReadoutStatus = "Click 'Collect Support Readout' for a full PC hardware/OS/network spec sheet, or export a 1-click Support Pack (.zip).";
    [ObservableProperty] private bool _isTuneUpRunning;
    [ObservableProperty] private double _tuneUpProgressPercent;
    [ObservableProperty] private string _tuneUpStatus = "Run the 1-Click Full PC Tune-Up Wizard (OS Diagnostics → Auto-Fix Known → Temp Clean → DNS Flush → Crash Summary).";

    [RelayCommand]
    private async Task CollectSupportReadoutAsync()
    {
        if (IsSupportReadoutBusy) return;
        IsSupportReadoutBusy = true;
        SupportReadoutStatus = "Collecting full Hardware, OS, BIOS, Storage & Network Support Readout...";
        try
        {
            _lastDossier = await _supportReadout.CollectDossierAsync(_lifetime.Token);
            SupportSpecRows.Clear();
            foreach (var r in _lastDossier.Rows) SupportSpecRows.Add(r);
            ReloadHealthHistory();
            SupportReadoutStatus = $"Support Readout ready for {_lastDossier.ComputerName} ({_lastDossier.Rows.Count} sections · Uptime {_lastDossier.UptimeText}).";
            Log("  ✓ " + SupportReadoutStatus);
        }
        catch (Exception ex) { SupportReadoutStatus = $"Readout failed: {ex.Message}"; }
        finally { IsSupportReadoutBusy = false; }
    }

    [RelayCommand]
    private async Task CopySupportReadoutTextAsync(Control? anchor)
    {
        if (_lastDossier is null) await CollectSupportReadoutAsync();
        if (_lastDossier is null) return;
        var text = SupportReadoutService.FormatPlainTextReadout(_lastDossier);
        if (TopLevel.GetTopLevel(anchor)?.Clipboard is { } clip)
        {
            await clip.SetTextAsync(text);
            SupportReadoutStatus = "✓ Copied full PC Support Readout to clipboard — ready to paste into any ticket or chat.";
        }
    }

    [RelayCommand]
    private async Task ExportSupportPackZipAsync()
    {
        if (IsSupportReadoutBusy) return;
        IsSupportReadoutBusy = true;
        SupportReadoutStatus = "Packaging HTML Report, JSON Spec Sheet, 24h Event Errors & sanitized logs into Support Pack (.zip)...";
        try
        {
            _lastDossier ??= await _supportReadout.CollectDossierAsync(_lifetime.Token);
            var res = await _supportReadout.ExportSupportPackZipAsync(_lastDossier, null, DiagnosticsStatus, _lifetime.Token);
            SupportReadoutStatus = res.Summary;
            Log((res.Succeeded ? "  ✓ " : "  ✕ ") + res.Summary);
            if (res.Succeeded && !string.IsNullOrWhiteSpace(res.ZipPath))
                FolderTreeService.OpenInExplorer(res.ZipPath);
        }
        finally { IsSupportReadoutBusy = false; }
    }

    [RelayCommand]
    private async Task RunFullPcTuneUpWizardAsync()
    {
        if (!OperatingSystem.IsWindows() || IsTuneUpRunning) return;
        IsTuneUpRunning = true;
        TuneUpProgressPercent = 0;
        Log("");
        Log($"▶ Full PC Tune-Up Wizard   {DateTime.Now:HH:mm:ss}");
        try
        {
            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                TuneUpProgressPercent = p.Percent;
                TuneUpStatus = p.Status;
                Log("  " + p.Status);
            });
            var res = await _maintenance.RunFullTuneUpAsync(progress, _lifetime.Token);
            TuneUpStatus = res.Summary;
            ReloadHealthHistory();
            Log("  ✓ " + res.Summary);
        }
        catch (Exception ex)
        {
            TuneUpStatus = $"Tune-Up error: {ex.Message}";
            Log("  ✕ " + TuneUpStatus);
        }
        finally { IsTuneUpRunning = false; }
    }

    [RelayCommand]
    private async Task EnableWeeklyMaintenanceScheduleAsync()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (ok, msg) = await _maintenance.SetWeeklyMaintenanceScheduleAsync(true, _lifetime.Token);
        TuneUpStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
    }

    [RelayCommand]
    private async Task DisableWeeklyMaintenanceScheduleAsync()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (ok, msg) = await _maintenance.SetWeeklyMaintenanceScheduleAsync(false, _lifetime.Token);
        TuneUpStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
    }

    private void ReloadHealthHistory()
    {
        if (!OperatingSystem.IsWindows()) return;
        HealthTrendHistory.Clear();
        foreach (var h in _maintenance.LoadHistory().Take(15)) HealthTrendHistory.Add(h);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // SECTION 10: BSOD & WINDOWS CRASH ANALYZER (BLUESCREENVIEW LITE)
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<CrashEventEntry> CrashEntries { get; } = new();
    [ObservableProperty] private bool _isCrashAnalyzing;
    [ObservableProperty] private string _crashVerdict = "READY";
    [ObservableProperty] private string _crashVerdictColor = "#38BDF8";
    [ObservableProperty] private int _bsodCount30d;
    [ObservableProperty] private int _appCrashCount7d;
    [ObservableProperty] private string _crashAnalyzerStatus = "Click 'Analyze BSOD & Crash Logs' to inspect minidumps, BugCheck stop codes, Kernel-Power 41, and app crashes.";

    [RelayCommand]
    private async Task AnalyzeBsodAndCrashesAsync()
    {
        if (IsCrashAnalyzing) return;
        IsCrashAnalyzing = true;
        CrashAnalyzerStatus = "Scanning C:\\Windows\\Minidump, WER BugChecks & Application crash logs...";
        try
        {
            var report = await _bsodAnalyzer.AnalyzeCrashesAsync(_lifetime.Token);
            CrashEntries.Clear();
            foreach (var c in report.Entries) CrashEntries.Add(c);
            BsodCount30d = report.TotalBsods30d;
            AppCrashCount7d = report.TotalAppCrashes7d;
            CrashVerdict = report.StabilityVerdict;
            CrashVerdictColor = report.VerdictColor;
            CrashAnalyzerStatus = $"Found {report.Entries.Count} crash/stability event(s) ({BsodCount30d} BSODs in 30d · {AppCrashCount7d} app crashes in 7d).";
            Log("  ✓ " + CrashAnalyzerStatus);
        }
        catch (Exception ex) { CrashAnalyzerStatus = $"Crash analysis failed: {ex.Message}"; }
        finally { IsCrashAnalyzing = false; }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // SECTION 11: APP MASTER (STARTUP MANAGER + CLEAN UNINSTALLER)
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<StartupEntryInfo> StartupEntries { get; } = new();
    public ObservableCollection<InstalledAppInfo> InstalledApps { get; } = new();
    public ObservableCollection<string> LeftoverFolders { get; } = new();

    [ObservableProperty] private string _appMasterSearch = "";
    [ObservableProperty] private string _appMasterStatus = "Toggle Windows startup apps cleanly or uninstall programs and sweep leftover AppData folders.";

    partial void OnAppMasterSearchChanged(string value)
    {
        if (OperatingSystem.IsWindows() && ToolsSectionIndex == 11)
            RefreshInstalledApps();
    }

    [RelayCommand]
    private void RefreshAppMaster()
    {
        if (!OperatingSystem.IsWindows()) return;
        StartupEntries.Clear();
        foreach (var s in _appMaster.ListStartupEntries()) StartupEntries.Add(s);
        RefreshInstalledApps();
        AppMasterStatus = $"Loaded {StartupEntries.Count} startup item(s) and {InstalledApps.Count} installed app(s).";
    }

    private void RefreshInstalledApps()
    {
        if (!OperatingSystem.IsWindows()) return;
        InstalledApps.Clear();
        foreach (var a in _appMaster.ListInstalledApps(AppMasterSearch)) InstalledApps.Add(a);
    }

    [RelayCommand]
    private void ToggleStartupEntry(StartupEntryInfo? entry)
    {
        if (!OperatingSystem.IsWindows() || entry is null) return;
        var (ok, msg) = _appMaster.ToggleStartupEntry(entry);
        AppMasterStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
        if (ok) RefreshAppMaster();
    }

    [RelayCommand]
    private void UninstallApp(InstalledAppInfo? app)
    {
        if (!OperatingSystem.IsWindows() || app is null) return;
        var (ok, msg) = AppMasterService.LaunchUninstaller(app);
        AppMasterStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
    }

    [RelayCommand]
    private void ScanAppLeftovers(InstalledAppInfo? app)
    {
        if (!OperatingSystem.IsWindows() || app is null) return;
        var folders = _appMaster.ScanLeftoverFolders(app.DisplayName, app.Publisher);
        LeftoverFolders.Clear();
        foreach (var f in folders) LeftoverFolders.Add(f);
        AppMasterStatus = folders.Count > 0
            ? $"Found {folders.Count} matching AppData/ProgramData folder(s) for '{app.DisplayName}' — review carefully before recycling."
            : $"No leftover AppData/ProgramData folders found for '{app.DisplayName}'.";
    }

    [RelayCommand]
    private void RecycleLeftoverFolder(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;
        var (ok, msg) = FolderTreeService.SendToRecycleBin(folderPath);
        AppMasterStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
        if (ok) LeftoverFolders.Remove(folderPath);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // SECTION 12: SECURITY / DEFENDER HUB + DRIVE BENCH + BATTERY + HW FAULTS
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<SecurityCheckRow> SecurityChecks { get; } = new();
    public ObservableCollection<HardwareFaultDevice> HardwareFaults { get; } = new();

    [ObservableProperty] private bool _isSecurityHubBusy;
    [ObservableProperty] private string _winSecurityGrade = "READY";
    [ObservableProperty] private string _winSecurityColor = "#38BDF8";
    [ObservableProperty] private string _winSecurityStatus = "Inspect Windows Defender, Firewall profiles, BitLocker encryption, and recent Windows Updates.";

    [ObservableProperty] private string _benchTargetDrive = @"C:\";
    [ObservableProperty] private bool _isDriveBenching;
    [ObservableProperty] private string _driveBenchReadText = "— MB/s";
    [ObservableProperty] private string _driveBenchWriteText = "— MB/s";
    [ObservableProperty] private string _driveBenchIopsText = "— IOPS";
    [ObservableProperty] private string _driveBenchRating = "READY";
    [ObservableProperty] private string _driveBenchRatingColor = "#38BDF8";
    [ObservableProperty] private string _driveBenchStatus = "Run a safe 64 MB Sequential Read/Write & 4K IOPS benchmark on any drive.";

    [ObservableProperty] private string _batteryStatusLine = "Click 'Check Battery & Hardware' to inspect battery wear %, cycle count, and Device Manager faults.";
    [ObservableProperty] private string _batteryVerdict = "—";
    [ObservableProperty] private string _batteryVerdictColor = "#38BDF8";

    [RelayCommand]
    private async Task InspectWindowsSecurityAsync()
    {
        if (IsSecurityHubBusy) return;
        IsSecurityHubBusy = true;
        WinSecurityStatus = "Inspecting Windows Defender, Firewall profiles, BitLocker & Windows Updates...";
        try
        {
            var snap = await _securityHub.InspectSecurityAsync(_lifetime.Token);
            SecurityChecks.Clear();
            foreach (var c in snap.Checks) SecurityChecks.Add(c);
            WinSecurityGrade = $"{snap.SecurityGrade} ({snap.SecurityScore}/100)";
            WinSecurityColor = snap.GradeColor;
            WinSecurityStatus = $"{snap.DefenderSummary} · {snap.FirewallSummary}";
            Log("  ✓ " + WinSecurityStatus);
        }
        finally { IsSecurityHubBusy = false; }
    }

    [RelayCommand]
    private async Task UpdateDefenderDefinitionsAsync()
    {
        if (IsSecurityHubBusy) return;
        IsSecurityHubBusy = true;
        WinSecurityStatus = "Updating Windows Defender antivirus definitions...";
        try
        {
            var (ok, msg) = await _securityHub.UpdateDefenderDefinitionsAsync(_lifetime.Token);
            WinSecurityStatus = msg;
            Log((ok ? "  ✓ " : "  ⚠ ") + msg);
            if (ok) await InspectWindowsSecurityAsync();
        }
        finally { IsSecurityHubBusy = false; }
    }

    [RelayCommand]
    private async Task RunDefenderQuickScanAsync()
    {
        if (IsSecurityHubBusy) return;
        IsSecurityHubBusy = true;
        WinSecurityStatus = "Running Windows Defender Quick Malware Scan...";
        try
        {
            var (ok, msg) = await _securityHub.RunDefenderQuickScanAsync(_lifetime.Token);
            WinSecurityStatus = msg;
            Log((ok ? "  ✓ " : "  ⚠ ") + msg);
        }
        finally { IsSecurityHubBusy = false; }
    }

    [RelayCommand] private void OpenWindowsSecurityCenter() => SecurityDefenderService.OpenWindowsSecurityCenter();
    [RelayCommand] private void OpenWindowsUpdateCenter() => SecurityDefenderService.OpenWindowsUpdateCenter();

    [RelayCommand]
    private async Task RunDriveSpeedBenchmarkAsync()
    {
        if (IsDriveBenching) return;
        IsDriveBenching = true;
        Log($"▶ Drive Speed Benchmark: {BenchTargetDrive}");
        try
        {
            var progress = new Progress<string>(s => DriveBenchStatus = s);
            var res = await _hwCheck.RunDriveBenchmarkAsync(BenchTargetDrive, 64, progress, _lifetime.Token);
            DriveBenchReadText = res.ReadText;
            DriveBenchWriteText = res.WriteText;
            DriveBenchIopsText = res.IopsText;
            DriveBenchRating = res.Rating;
            DriveBenchRatingColor = res.RatingColor;
            DriveBenchStatus = res.Summary;
            Log("  ✓ " + res.Summary);
        }
        catch (Exception ex) { DriveBenchStatus = $"Drive benchmark failed: {ex.Message}"; }
        finally { IsDriveBenching = false; }
    }

    [RelayCommand]
    private async Task CheckBatteryAndHardwareFaultsAsync()
    {
        BatteryStatusLine = "Inspecting Battery Wear, Cycle Count & Device Manager hardware faults...";
        var bat = await _hwCheck.ReadBatteryHealthAsync(_lifetime.Token);
        BatteryVerdict = bat.HealthVerdict;
        BatteryVerdictColor = bat.VerdictColor;
        BatteryStatusLine = bat.HasBattery
            ? $"Charge: {bat.StatusText} · Design {bat.DesignCapacityMwh:N0} mWh vs Full {bat.FullChargeCapacityMwh:N0} mWh · Wear {bat.WearPercent:F1}% · {bat.CycleCount} cycles"
            : bat.StatusText;

        var faults = await _hwCheck.ScanHardwareFaultsAsync(_lifetime.Token);
        HardwareFaults.Clear();
        foreach (var f in faults) HardwareFaults.Add(f);
        Log($"  ✓ Battery/HW Check: {BatteryVerdict} · {HardwareFaults.Count} Device Manager fault(s).");
    }

    [RelayCommand]
    private async Task GenerateBatteryReportAsync()
    {
        var (ok, msg) = await _hwCheck.GenerateAndOpenBatteryReportAsync(_lifetime.Token);
        BatteryStatusLine = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
    }

    [RelayCommand]
    private void LaunchMemoryDiagnostic() => HardwareCheckBenchService.LaunchWindowsMemoryDiagnostic();
}
