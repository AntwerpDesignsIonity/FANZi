using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public sealed record HealthTrendEntry(
    DateTime Timestamp,
    int HealthScore,
    double SystemDriveFreeGb,
    int KnownIssuesFixed,
    int BsodCount30d,
    long BytesFreed,
    string Notes)
{
    public string DateText => Timestamp.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string SummaryLine => string.Create(
        CultureInfo.InvariantCulture,
        $"Score {HealthScore}/100 · C: {SystemDriveFreeGb:F1} GB free · Freed {FolderTreeNode.FormatBytes(BytesFreed)} · {KnownIssuesFixed} fix(es)");
}

public sealed record TuneUpWizardResult(
    int ScoreBefore,
    int ScoreAfter,
    int KnownIssuesFixed,
    long BytesFreed,
    int BsodCount30d,
    string Summary);

/// <summary>
/// 1-Click Full PC Tune-Up Wizard &amp; Weekly Health Trend History.
/// Orchestrates OS Diagnostics → Auto-Fix Known → Safe Temp Purge → DNS Flush → Crash Summary,
/// and records lightweight KB-sized historical snapshots so users &amp; IT techs can track health over time.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MaintenanceWizardService
{
    private const int MaxHistoryEntries = 52;
    private readonly string _historyPath;

    public MaintenanceWizardService(string? historyPath = null)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FANZI");
        Directory.CreateDirectory(dir);
        _historyPath = historyPath ?? Path.Combine(dir, "health-history.json");
    }

    public IReadOnlyList<HealthTrendEntry> LoadHistory()
    {
        try
        {
            if (!File.Exists(_historyPath)) return Array.Empty<HealthTrendEntry>();
            var json = File.ReadAllText(_historyPath);
            var list = JsonSerializer.Deserialize<List<HealthTrendEntry>>(json);
            return list?.OrderByDescending(x => x.Timestamp).ToList() ?? (IReadOnlyList<HealthTrendEntry>)Array.Empty<HealthTrendEntry>();
        }
        catch { return Array.Empty<HealthTrendEntry>(); }
    }

    public void AppendHistory(HealthTrendEntry entry)
    {
        try
        {
            var list = LoadHistory().ToList();
            list.Insert(0, entry);
            if (list.Count > MaxHistoryEntries)
                list = list.Take(MaxHistoryEntries).ToList();
            File.WriteAllText(_historyPath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public async Task<TuneUpWizardResult> RunFullTuneUpAsync(
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        var diag = new OsDiagnosticsService();
        var crashes = new BsodCrashAnalyzerService();

        progress?.Report((12, "Stage 1/5: Scanning Windows OS Health & Event Logs..."));
        var before = await diag.RunFullDiagnosticsAsync(null, ct);

        progress?.Report((35, $"Stage 2/5: Auto-fixing {before.KnownAutoFixCount} known OS issue(s)..."));
        int fixedCount = 0;
        if (before.KnownAutoFixCount > 0)
        {
            var fixRes = await diag.AutoFixAllKnownAsync(before.Issues, null, ct);
            if (fixRes.Succeeded) fixedCount = before.KnownAutoFixCount;
        }

        progress?.Report((58, "Stage 3/5: Purging stale Windows Temp & prefetch caches..."));
        long freedBytes = await Task.Run(() => PurgeStaleTemp(ct), ct);

        progress?.Report((75, "Stage 4/5: Flushing DNS resolver cache & analyzing BSOD crash logs..."));
        await FlushDnsAsync(ct);
        var crashReport = await crashes.AnalyzeCrashesAsync(ct);

        progress?.Report((92, "Stage 5/5: Re-scoring PC Health & logging trend snapshot..."));
        var after = await diag.RunFullDiagnosticsAsync(null, ct);

        double freeGb = GetSystemDriveFreeGb();
        var entry = new HealthTrendEntry(
            DateTime.Now,
            after.HealthScore,
            freeGb,
            fixedCount,
            crashReport.TotalBsods30d,
            freedBytes,
            $"Full Tune-Up ({before.HealthScore}→{after.HealthScore})");
        AppendHistory(entry);

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"Full Tune-Up complete! Health {before.HealthScore} → {after.HealthScore}/100 · Freed {FolderTreeNode.FormatBytes(freedBytes)} · {fixedCount} auto-fix(es) · {crashReport.TotalBsods30d} BSOD(s) in 30d.");
        progress?.Report((100, summary));
        return new TuneUpWizardResult(before.HealthScore, after.HealthScore, fixedCount, freedBytes, crashReport.TotalBsods30d, summary);
    }

    public async Task<(bool Succeeded, string Message)> SetWeeklyMaintenanceScheduleAsync(bool enable, CancellationToken ct = default)
    {
        const string taskName = "FANZi_Weekly_Maintenance_Check";
        try
        {
            if (!enable)
            {
                var (exit, _, _) = await RunProcessAsync("schtasks.exe", $"/Delete /TN \"{taskName}\" /F", ct);
                return (true, exit == 0 ? "Removed weekly maintenance schedule." : "Weekly maintenance schedule is off.");
            }

            var exePath = Process.GetCurrentProcess().MainModule?.FileName ?? "";
            if (string.IsNullOrWhiteSpace(exePath))
                return (false, "Could not locate FANZi executable path.");

            var (e2, _, err) = await RunProcessAsync(
                "schtasks.exe",
                $"/Create /SC WEEKLY /D SUN /ST 10:00 /TN \"{taskName}\" /TR \"\\\"{exePath}\\\" --minimized\" /F",
                ct);
            return e2 == 0
                ? (true, "Scheduled weekly Sunday 10:00 AM FANZi maintenance check in Windows Task Scheduler.")
                : (false, $"Scheduling requires Administrator privileges: {err.Trim()}");
        }
        catch (Exception ex) { return (false, $"Schedule update failed: {ex.Message}"); }
    }

    private static long PurgeStaleTemp(CancellationToken ct)
    {
        long freed = 0;
        var dirs = new[] { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") };
        foreach (var dir in dirs.Where(Directory.Exists))
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var fi = new FileInfo(f);
                    if ((DateTime.Now - fi.LastWriteTime).TotalMinutes < 30) continue;
                    long len = fi.Length;
                    fi.Delete();
                    freed += len;
                }
                catch { }
            }
        }
        return freed;
    }

    private static double GetSystemDriveFreeGb()
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
            return d.IsReady ? d.AvailableFreeSpace / (1024.0 * 1024 * 1024) : 0;
        }
        catch { return 0; }
    }

    private static async Task FlushDnsAsync(CancellationToken ct)
        => await RunProcessAsync("ipconfig.exe", "/flushdns", ct);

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
            if (proc is null) return (-1, "", "");
            var o = proc.StandardOutput.ReadToEndAsync(ct);
            var e = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            return (proc.ExitCode, await o, await e);
        }
        catch (Exception ex) { return (-1, "", ex.Message); }
    }
}
