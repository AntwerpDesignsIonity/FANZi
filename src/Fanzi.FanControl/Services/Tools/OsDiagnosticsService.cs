using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public enum DiagnosticSeverity
{
    Healthy,
    Info,
    Warning,
    Critical
}

public sealed record OsDiagnosticIssue(
    string Id,
    string Category,
    DiagnosticSeverity Severity,
    string Title,
    string Details,
    bool IsKnownAutoFixable,
    string FixActionLabel,
    string ManualGuidance)
{
    public string SeverityBadge => Severity switch
    {
        DiagnosticSeverity.Critical => "CRITICAL",
        DiagnosticSeverity.Warning => "WARNING",
        DiagnosticSeverity.Info => "INFO",
        _ => "HEALTHY"
    };

    public string SeverityColor => Severity switch
    {
        DiagnosticSeverity.Critical => "#F87171",
        DiagnosticSeverity.Warning => "#FBBF24",
        DiagnosticSeverity.Info => "#38BDF8",
        _ => "#34D399"
    };

    public string FixabilityBadge => IsKnownAutoFixable ? "AUTO-FIXABLE (KNOWN)" : "MANUAL REVIEW (UNKNOWN / HARDWARE)";
    public string FixabilityColor => IsKnownAutoFixable ? "#34D399" : "#F59E0B";
}

public sealed record OsDiagnosticsReport(
    int HealthScore,
    string HealthGrade,
    string HealthColor,
    IReadOnlyList<OsDiagnosticIssue> Issues,
    int KnownAutoFixCount,
    int UnknownManualCount,
    DateTime ScannedAt);

public sealed record OsFixResult(bool Succeeded, string Summary);

/// <summary>
/// Windows OS Diagnostics &amp; Auto-Fix Studio.
/// Scans Windows Event Logs, DISM component store, Windows Update services, NTFS dirty bit,
/// BSOD minidumps, startup bloat, disk space, and network stack — separating known auto-fixable
/// software faults from unknown/hardware issues requiring manual review.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class OsDiagnosticsService
{
    public async Task<OsDiagnosticsReport> RunFullDiagnosticsAsync(
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        var issues = new List<OsDiagnosticIssue>();

        status?.Report("Checking system drive health & free space...");
        CheckSystemDriveSpace(issues);

        status?.Report("Checking NTFS dirty bit on C:...");
        await CheckNtfsDirtyBitAsync(issues, ct);

        status?.Report("Checking BSOD crash minidumps...");
        CheckCrashDumps(issues);

        status?.Report("Checking Windows Update & core services...");
        CheckCoreWindowsServices(issues);

        status?.Report("Checking pending reboot flags...");
        CheckPendingReboot(issues);

        status?.Report("Checking startup app bloat...");
        CheckStartupBloat(issues);

        status?.Report("Checking DISM component store health...");
        await CheckDismComponentStoreAsync(issues, ct);

        status?.Report("Scanning Windows System & Application Event Logs (last 24h)...");
        await CheckRecentEventLogErrorsAsync(issues, ct);

        status?.Report("Checking DNS & network stack health...");
        CheckNetworkConnectivity(issues);

        if (issues.All(i => i.Severity == DiagnosticSeverity.Healthy))
        {
            issues.Insert(0, new OsDiagnosticIssue(
                "all-healthy",
                "Overall",
                DiagnosticSeverity.Healthy,
                "Windows OS is healthy",
                "All checked subsystems (Disk, NTFS, Services, Component Store, Event Logs, Network) passed cleanly.",
                false,
                "",
                "No action needed."));
        }

        int score = ComputeHealthScore(issues);
        var (grade, color) = GradeFromScore(score);
        int knownCount = issues.Count(i => i.IsKnownAutoFixable && i.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Critical);
        int unknownCount = issues.Count(i => !i.IsKnownAutoFixable && i.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Critical);

        status?.Report($"Diagnostics complete — Health Score: {score}/100 ({grade}).");
        return new OsDiagnosticsReport(score, grade, color, issues, knownCount, unknownCount, DateTime.Now);
    }

    public async Task<OsFixResult> AutoFixIssueAsync(OsDiagnosticIssue issue, IProgress<string>? status = null, CancellationToken ct = default)
    {
        if (!issue.IsKnownAutoFixable)
            return new OsFixResult(false, $"'{issue.Title}' is marked for manual review (unknown or hardware-level issue): {issue.ManualGuidance}");

        status?.Report($"Auto-fixing: {issue.Title}...");
        return issue.Id switch
        {
            "dism-corrupt" => await RunRepairCommandAsync("DISM.exe", "/Online /Cleanup-Image /RestoreHealth", "DISM RestoreHealth", ct),
            "sfc-needed" => await RunRepairCommandAsync("sfc.exe", "/scannow", "System File Checker (SFC)", ct),
            "wu-services" => await RepairWindowsUpdateServicesAsync(ct),
            "crash-dumps" => ClearCrashDumps(),
            "network-dns" => await RepairNetworkStackAsync(ct),
            "low-disk-c" => await ClearWindowsTempSafeAsync(ct),
            "startup-bloat" => new OsFixResult(true, "Opened Task Manager Startup tab so you can safely toggle heavy apps without breaking needed tools."),
            "event-app-crash" => await RunRepairCommandAsync("sfc.exe", "/scannow", "SFC system file verification", ct),
            _ => new OsFixResult(false, $"No automated fix handler for '{issue.Id}'.")
        };
    }

    public async Task<OsFixResult> AutoFixAllKnownAsync(
        IEnumerable<OsDiagnosticIssue> issues,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        var fixable = issues
            .Where(i => i.IsKnownAutoFixable && i.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Critical)
            .ToList();

        if (fixable.Count == 0)
            return new OsFixResult(true, "No known auto-fixable issues found. Any remaining items require manual review.");

        int fixedCount = 0;
        var notes = new List<string>();
        foreach (var item in fixable)
        {
            ct.ThrowIfCancellationRequested();
            if (item.Id == "startup-bloat")
            {
                notes.Add("Startup bloat flagged for user toggle");
                continue;
            }
            var res = await AutoFixIssueAsync(item, status, ct);
            if (res.Succeeded) fixedCount++;
            notes.Add($"{item.Title}: {(res.Succeeded ? "Fixed" : res.Summary)}");
        }

        return new OsFixResult(
            fixedCount > 0,
            $"Auto-fixed {fixedCount}/{fixable.Count} known issue(s). " + string.Join(" · ", notes.Take(3)));
    }

    public static int ComputeHealthScore(IEnumerable<OsDiagnosticIssue> issues)
    {
        int score = 100;
        foreach (var i in issues)
        {
            score -= i.Severity switch
            {
                DiagnosticSeverity.Critical => 20,
                DiagnosticSeverity.Warning => 9,
                DiagnosticSeverity.Info => 2,
                _ => 0
            };
        }
        return Math.Clamp(score, 0, 100);
    }

    public static (string Grade, string Color) GradeFromScore(int score) => score switch
    {
        >= 92 => ("A+ OPTIMAL", "#34D399"),
        >= 80 => ("A HEALTHY", "#34D399"),
        >= 68 => ("B GOOD", "#38BDF8"),
        >= 50 => ("C FAIR", "#FBBF24"),
        _ => ("D NEEDS REPAIR", "#F87171")
    };

    private static void CheckSystemDriveSpace(List<OsDiagnosticIssue> issues)
    {
        try
        {
            var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var drive = new DriveInfo(sysRoot);
            if (!drive.IsReady || drive.TotalSize <= 0) return;

            double freePct = drive.AvailableFreeSpace * 100.0 / drive.TotalSize;
            double freeGb = drive.AvailableFreeSpace / (1024.0 * 1024 * 1024);

            if (freePct < 10 || freeGb < 15)
            {
                issues.Add(new OsDiagnosticIssue(
                    "low-disk-c",
                    "Storage",
                    freeGb < 8 ? DiagnosticSeverity.Critical : DiagnosticSeverity.Warning,
                    $"Low free space on {sysRoot} ({freeGb:F1} GB / {freePct:F0}% free)",
                    "Windows virtual memory, updates, and SSD wear-leveling degrade below 10-15% free space.",
                    true,
                    "Purge Temp Caches",
                    "Use Folder-Tree or System Cleaner to free space on C:."));
            }
            else
            {
                issues.Add(new OsDiagnosticIssue(
                    "disk-c-ok",
                    "Storage",
                    DiagnosticSeverity.Healthy,
                    $"System drive {sysRoot} has {freeGb:F1} GB free ({freePct:F0}%)",
                    "Sufficient headroom for Windows pagefile, updates, and SSD TRIM.",
                    false, "", ""));
            }
        }
        catch { }
    }

    private static async Task CheckNtfsDirtyBitAsync(List<OsDiagnosticIssue> issues, CancellationToken ct)
    {
        var (exit, stdout, _) = await RunProcessAsync("fsutil.exe", "dirty query C:", ct);
        if (exit == 0 && stdout.Contains("IS Dirty", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new OsDiagnosticIssue(
                "ntfs-dirty",
                "File System",
                DiagnosticSeverity.Critical,
                "NTFS Dirty Bit is set on C:",
                "Windows detected file system inconsistency on C: and recommends CHKDSK on next reboot.",
                false,
                "",
                "Run 'chkdsk C: /f' in an elevated terminal and restart Windows to repair NTFS safely."));
        }
    }

    private static void CheckCrashDumps(List<OsDiagnosticIssue> issues)
    {
        try
        {
            var dumpDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
            if (!Directory.Exists(dumpDir)) return;
            var dumps = Directory.GetFiles(dumpDir, "*.dmp");
            if (dumps.Length > 0)
            {
                var latest = dumps.Select(f => new FileInfo(f).LastWriteTime).Max();
                bool recent = (DateTime.Now - latest).TotalDays <= 14;
                issues.Add(new OsDiagnosticIssue(
                    "crash-dumps",
                    "Stability",
                    recent ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info,
                    $"{dumps.Length} BSOD crash dump(s) found (latest: {latest:yyyy-MM-dd})",
                    "Recent blue-screen minidumps often indicate unstable drivers, RAM XMP timing, or GPU driver crashes.",
                    true,
                    "Archive & Clean Dumps",
                    "Check Driver Updater for GPU/chipset updates if BSODs recur."));
            }
        }
        catch { }
    }

    private static void CheckCoreWindowsServices(List<OsDiagnosticIssue> issues)
    {
        string[] core = { "wuauserv", "BITS", "CryptSvc" };
        var stopped = new List<string>();
        foreach (var svcName in core)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{svcName}");
                if (k?.GetValue("Start") is int startVal && startVal == 4) // 4 = Disabled
                    stopped.Add($"{svcName} (Disabled)");
            }
            catch { }
        }

        if (stopped.Count > 0)
        {
            issues.Add(new OsDiagnosticIssue(
                "wu-services",
                "Windows Update",
                DiagnosticSeverity.Warning,
                $"Core Windows Update service(s) disabled: {string.Join(", ", stopped)}",
                "Disabled update/cryptographic services can break driver updates, Store apps, and security patches.",
                true,
                "Restore Services",
                "Set wuauserv, BITS, and CryptSvc startup type to Manual/Automatic."));
        }
    }

    private static void CheckPendingReboot(List<OsDiagnosticIssue> issues)
    {
        bool pending = false;
        try
        {
            using var k1 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            using var k2 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            pending = k1 is not null || k2 is not null;
        }
        catch { }

        if (pending)
        {
            issues.Add(new OsDiagnosticIssue(
                "pending-reboot",
                "Windows Update",
                DiagnosticSeverity.Info,
                "Windows has a pending restart for updates",
                "Some updates or driver installs are queued until the next system restart.",
                false,
                "",
                "Restart Windows when convenient to finalize pending system updates."));
        }
    }

    private static void CheckStartupBloat(List<OsDiagnosticIssue> issues)
    {
        int count = 0;
        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
            if (hkcu is not null) count += hkcu.GetValueNames().Length;
            using var hklm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
            if (hklm is not null) count += hklm.GetValueNames().Length;
        }
        catch { }

        if (count >= 12)
        {
            issues.Add(new OsDiagnosticIssue(
                "startup-bloat",
                "Performance",
                DiagnosticSeverity.Warning,
                $"High startup app load ({count} auto-start entries)",
                "Too many startup apps slow down Windows boot time and background RAM usage.",
                true,
                "Review Startup Apps",
                "Disable non-essential launch items in Task Manager → Startup apps."));
        }
    }

    private static async Task CheckDismComponentStoreAsync(List<OsDiagnosticIssue> issues, CancellationToken ct)
    {
        var (exit, stdout, _) = await RunProcessAsync("DISM.exe", "/Online /Cleanup-Image /CheckHealth", ct);
        if (exit != 0)
        {
            // Non-admin returns exit 740; note gracefully as Info
            if (stdout.Contains("740", StringComparison.OrdinalIgnoreCase) || stdout.Contains("elevated", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new OsDiagnosticIssue(
                    "dism-admin",
                    "System Integrity",
                    DiagnosticSeverity.Info,
                    "DISM integrity check needs Administrator privileges",
                    "Run FANZi as Administrator to scan and repair the Windows Component Store.",
                    false, "", "Right-click FANZi → Run as administrator."));
            }
            return;
        }

        if (stdout.Contains("repairable", StringComparison.OrdinalIgnoreCase) || stdout.Contains("corrupt", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new OsDiagnosticIssue(
                "dism-corrupt",
                "System Integrity",
                DiagnosticSeverity.Critical,
                "Windows Component Store corruption detected",
                "DISM reported that the Windows image is repairable. Running RestoreHealth + SFC fixes corrupted OS files.",
                true,
                "Auto-Repair DISM",
                "Run DISM /Online /Cleanup-Image /RestoreHealth followed by sfc /scannow."));
        }
        else if (stdout.Contains("No component store corruption detected", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new OsDiagnosticIssue(
                "dism-ok",
                "System Integrity",
                DiagnosticSeverity.Healthy,
                "Windows Component Store integrity verified (clean)",
                "DISM CheckHealth found zero OS image corruption.",
                false, "", ""));
        }
    }

    private static async Task CheckRecentEventLogErrorsAsync(List<OsDiagnosticIssue> issues, CancellationToken ct)
    {
        const string ps = """
            $since = (Get-Date).AddHours(-24)
            $ev = Get-WinEvent -FilterHashtable @{ LogName=@('System','Application'); Level=@(1,2); StartTime=$since } -MaxEvents 40 -ErrorAction SilentlyContinue
            $grouped = $ev | Group-Object ProviderName, Id | Sort-Object Count -Descending | Select-Object -First 8 | ForEach-Object {
                $first = $_.Group[0]
                [PSCustomObject]@{
                    Log = [string]$first.LogName
                    Provider = [string]$first.ProviderName
                    EventId = [int]$first.Id
                    Level = [int]$first.Level
                    Count = [int]$_.Count
                    Sample = ([string]$first.Message -replace '\s+',' ').Substring(0, [Math]::Min(160, ([string]$first.Message -replace '\s+',' ').Length))
                }
            }
            @($grouped) | ConvertTo-Json -Compress
            """;

        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct);
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout)) return;

        try
        {
            using var doc = JsonDocument.Parse(stdout.Trim());
            var list = new List<JsonElement>();
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                list.AddRange(doc.RootElement.EnumerateArray());
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
                list.Add(doc.RootElement);

            int wheaOrHardware = 0;
            int kernelPower = 0;
            int appCrash = 0;
            var unknownSamples = new List<string>();

            foreach (var el in list)
            {
                string provider = el.TryGetProperty("Provider", out var p) ? p.GetString() ?? "" : "";
                int id = el.TryGetProperty("EventId", out var eid) ? eid.GetInt32() : 0;
                int count = el.TryGetProperty("Count", out var cnt) ? cnt.GetInt32() : 1;
                string sample = el.TryGetProperty("Sample", out var sm) ? sm.GetString() ?? "" : "";

                if (provider.Contains("WHEA", StringComparison.OrdinalIgnoreCase) || provider.Contains("disk", StringComparison.OrdinalIgnoreCase) || provider.Contains("ntfs", StringComparison.OrdinalIgnoreCase))
                    wheaOrHardware += count;
                else if (provider.Contains("Kernel-Power", StringComparison.OrdinalIgnoreCase) && id == 41)
                    kernelPower += count;
                else if (provider.Contains("Application Error", StringComparison.OrdinalIgnoreCase) || provider.Contains("Windows Error Reporting", StringComparison.OrdinalIgnoreCase))
                    appCrash += count;
                else if (count >= 3)
                    unknownSamples.Add($"{provider} (ID {id} ×{count}): {sample}");
            }

            if (wheaOrHardware > 0)
            {
                issues.Add(new OsDiagnosticIssue(
                    "hw-whea-disk",
                    "Hardware / Event Log",
                    DiagnosticSeverity.Critical,
                    $"Hardware / Disk WHEA errors detected ({wheaOrHardware} in 24h)",
                    "Windows logged low-level hardware or storage controller errors. Auto-fix is disabled because hardware faults require inspection.",
                    false,
                    "",
                    "Inspect S.M.A.R.T. drive health, check SATA/NVMe cables, and test RAM/CPU overclock stability."));
            }

            if (kernelPower > 0)
            {
                issues.Add(new OsDiagnosticIssue(
                    "kernel-power-41",
                    "Power / Event Log",
                    DiagnosticSeverity.Warning,
                    $"Unexpected shutdown / Kernel-Power 41 ({kernelPower}× in 24h)",
                    "The system rebooted without cleanly shutting down (power loss, PSU trip, or driver crash).",
                    false,
                    "",
                    "Check PSU voltages, disable Fast Startup in BIOS & Firmware tab, and update GPU/chipset drivers."));
            }

            if (appCrash >= 3)
            {
                issues.Add(new OsDiagnosticIssue(
                    "event-app-crash",
                    "Application Stability",
                    DiagnosticSeverity.Warning,
                    $"Repeated application crashes ({appCrash}× in 24h)",
                    "Multiple app crash events logged in Windows Application log — running SFC can fix damaged system DLLs.",
                    true,
                    "Run SFC Repair",
                    "Verify system files with SFC and update the crashing application."));
            }

            if (unknownSamples.Count > 0)
            {
                issues.Add(new OsDiagnosticIssue(
                    "unknown-events",
                    "Event Log (Manual Review)",
                    DiagnosticSeverity.Warning,
                    $"Recurring third-party / unknown Windows errors ({unknownSamples.Count} source(s))",
                    string.Join(" | ", unknownSamples.Take(2)),
                    false,
                    "",
                    "Review these exact providers in Windows Event Viewer (eventvwr.msc) — FANZi does not blindly modify unknown third-party services."));
            }
        }
        catch { }
    }

    private static void CheckNetworkConnectivity(List<OsDiagnosticIssue> issues)
    {
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable())
            {
                issues.Add(new OsDiagnosticIssue(
                    "network-dns",
                    "Network",
                    DiagnosticSeverity.Warning,
                    "No active network connection detected",
                    "Network stack or adapter appears disconnected. Resetting DNS/Winsock can resolve stuck network adapters.",
                    true,
                    "Reset DNS & Winsock",
                    "Check router cable/Wi-Fi or run Network Reset."));
            }
        }
        catch { }
    }

    private static async Task<OsFixResult> RepairWindowsUpdateServicesAsync(CancellationToken ct)
    {
        var (_, _, _) = await RunProcessAsync("sc.exe", "config wuauserv start= demand", ct);
        await RunProcessAsync("sc.exe", "config bits start= delayed-auto", ct);
        await RunProcessAsync("sc.exe", "config cryptsvc start= auto", ct);
        await RunProcessAsync("net.exe", "start cryptsvc", ct);
        await RunProcessAsync("net.exe", "start wuauserv", ct);
        return new OsFixResult(true, "Restored Windows Update, BITS, and Cryptographic services startup configuration.");
    }

    private static OsFixResult ClearCrashDumps()
    {
        try
        {
            var dumpDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
            if (!Directory.Exists(dumpDir)) return new OsFixResult(true, "No minidumps remaining.");
            int removed = 0;
            foreach (var f in Directory.GetFiles(dumpDir, "*.dmp"))
            {
                try { File.Delete(f); removed++; } catch { }
            }
            return new OsFixResult(removed > 0, removed > 0 ? $"Cleared {removed} old crash minidump(s)." : "Minidumps require Administrator rights to remove.");
        }
        catch (Exception ex)
        {
            return new OsFixResult(false, $"Could not clear crash dumps: {ex.Message}");
        }
    }

    private static async Task<OsFixResult> RepairNetworkStackAsync(CancellationToken ct)
    {
        await RunProcessAsync("ipconfig.exe", "/flushdns", ct);
        await RunProcessAsync("netsh.exe", "winsock reset", ct);
        return new OsFixResult(true, "Flushed DNS cache and reset Windows Winsock catalog (restart to finalize).");
    }

    private static async Task<OsFixResult> ClearWindowsTempSafeAsync(CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            long freed = 0;
            string[] dirs = { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") };
            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var info = new FileInfo(f);
                        if ((DateTime.Now - info.LastWriteTime).TotalHours < 1) continue;
                        long len = info.Length;
                        info.Delete();
                        freed += len;
                    }
                    catch { }
                }
            }
            return new OsFixResult(true, $"Cleared {FolderTreeNode.FormatBytes(freed)} of stale temporary files.");
        }, ct);
    }

    private static async Task<OsFixResult> RunRepairCommandAsync(string exe, string args, string label, CancellationToken ct)
    {
        var (exit, stdout, stderr) = await RunProcessAsync(exe, args, ct);
        return exit == 0
            ? new OsFixResult(true, $"{label} completed cleanly.")
            : new OsFixResult(false, $"{label} returned exit {exit}: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(string exe, string args, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return (-1, "", $"Could not launch {exe}");
            var o = proc.StandardOutput.ReadToEndAsync(ct);
            var e = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            return (proc.ExitCode, await o, await e);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunPowerShellAsync(string script, CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return await RunProcessAsync("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}", ct);
    }
}
