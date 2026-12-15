using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public sealed record DriveBenchResult(
    string DriveRoot,
    double SeqWriteMbPerSec,
    double SeqReadMbPerSec,
    double Random4kIops,
    string Rating,
    string RatingColor,
    string Summary)
{
    public string WriteText => string.Create(CultureInfo.InvariantCulture, $"{SeqWriteMbPerSec:F0} MB/s");
    public string ReadText => string.Create(CultureInfo.InvariantCulture, $"{SeqReadMbPerSec:F0} MB/s");
    public string IopsText => string.Create(CultureInfo.InvariantCulture, $"{Random4kIops:N0} IOPS");
}

public sealed record BatteryHealthInfo(
    bool HasBattery,
    string StatusText,
    int ChargePercent,
    int DesignCapacityMwh,
    int FullChargeCapacityMwh,
    double WearPercent,
    int CycleCount,
    string HealthVerdict,
    string VerdictColor);

public sealed record HardwareFaultDevice(string Name, string Class, int ErrorCode, string Detail);

/// <summary>
/// IONITY Hardware Stress &amp; Quick Stability Check:
/// - Drive Read/Write Speed Benchmark (CrystalDiskMark Lite — sequential MB/s + 4K IOPS, auto-cleans temp file)
/// - Battery Health &amp; Wear Readout (Design vs Full Charge mWh, Wear %, Cycle Count, powercfg /batteryreport)
/// - Device Manager Hardware Fault Scan + Windows Memory Diagnostic launcher (mdsched.exe)
/// </summary>
public sealed class HardwareCheckBenchService
{
    public async Task<DriveBenchResult> RunDriveBenchmarkAsync(
        string driveRoot,
        int testSizeMb = 64,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        var root = string.IsNullOrWhiteSpace(driveRoot) ? Path.GetTempPath() : driveRoot.Trim();
        var targetDir = Directory.Exists(root) ? root : Path.GetTempPath();
        int clampedMb = Math.Clamp(testSizeMb, 8, 256);

        // Write inside a writable subdirectory (Temp on C:\ so we don't hit root ACL errors)
        string workDir = targetDir.Equals(@"C:\", StringComparison.OrdinalIgnoreCase)
            ? Path.GetTempPath()
            : targetDir;
        string testFile = Path.Combine(workDir, $"fanzi-bench-{Guid.NewGuid():N}.tmp");

        try
        {
            return await Task.Run(() =>
            {
                const int chunkSize = 1024 * 1024; // 1 MB sequential block
                byte[] buffer = new byte[chunkSize];
                new Random(42).NextBytes(buffer);

                status?.Report($"Benchmarking Sequential Write ({clampedMb} MB) on {driveRoot}...");
                var swWrite = Stopwatch.StartNew();
                using (var fs = new FileStream(testFile, FileMode.Create, FileAccess.Write, FileShare.None, chunkSize, FileOptions.WriteThrough))
                {
                    for (int i = 0; i < clampedMb; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        fs.Write(buffer, 0, chunkSize);
                    }
                    fs.Flush(true);
                }
                swWrite.Stop();
                double writeMbSec = clampedMb / Math.Max(0.01, swWrite.Elapsed.TotalSeconds);

                status?.Report($"Benchmarking Sequential Read ({clampedMb} MB) on {driveRoot}...");
                var swRead = Stopwatch.StartNew();
                using (var fs = new FileStream(testFile, FileMode.Open, FileAccess.Read, FileShare.Read, chunkSize, FileOptions.SequentialScan))
                {
                    while (fs.Read(buffer, 0, chunkSize) > 0)
                        ct.ThrowIfCancellationRequested();
                }
                swRead.Stop();
                double readMbSec = clampedMb / Math.Max(0.01, swRead.Elapsed.TotalSeconds);

                status?.Report("Sampling 4 KB Random Read IOPS...");
                const int randOps = 256;
                byte[] block4k = new byte[4096];
                var rng = new Random(7);
                long maxBlocks = Math.Max(1, (long)clampedMb * 256 - 1);
                var swRand = Stopwatch.StartNew();
                using (var fs = new FileStream(testFile, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess))
                {
                    for (int i = 0; i < randOps; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        fs.Seek(rng.NextInt64(0, maxBlocks) * 4096L, SeekOrigin.Begin);
                        _ = fs.Read(block4k, 0, 4096);
                    }
                }
                swRand.Stop();
                double iops = randOps / Math.Max(0.002, swRand.Elapsed.TotalSeconds);

                var (rating, color) = ClassifyDriveSpeed(readMbSec, writeMbSec);
                string summary = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{driveRoot} — Read {readMbSec:F0} MB/s · Write {writeMbSec:F0} MB/s · 4K {iops:N0} IOPS ({rating})");
                return new DriveBenchResult(driveRoot, writeMbSec, readMbSec, iops, rating, color, summary);
            }, ct);
        }
        finally
        {
            try { if (File.Exists(testFile)) File.Delete(testFile); } catch { }
        }
    }

    public static (string Rating, string Color) ClassifyDriveSpeed(double readMbSec, double writeMbSec)
    {
        double avg = (readMbSec + writeMbSec) / 2.0;
        return avg switch
        {
            >= 1500 => ("NVMe Gen4/Gen5 Fast", "#34D399"),
            >= 400 => ("NVMe / SATA SSD", "#38BDF8"),
            >= 120 => ("HDD / USB 3.0", "#FBBF24"),
            _ => ("Slow / USB 2.0 or Degrading", "#F87171")
        };
    }

    public async Task<BatteryHealthInfo> ReadBatteryHealthAsync(CancellationToken ct = default)
    {
        const string ps = """
            $b = Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue | Select-Object -First 1
            if (-not $b) { [PSCustomObject]@{ HasBattery=$false } | ConvertTo-Json -Compress; exit 0 }
            $static = Get-CimInstance -Namespace root\wmi -ClassName BatteryStaticData -ErrorAction SilentlyContinue | Select-Object -First 1
            $full = Get-CimInstance -Namespace root\wmi -ClassName BatteryFullChargedCapacity -ErrorAction SilentlyContinue | Select-Object -First 1
            $cyc = Get-CimInstance -Namespace root\wmi -ClassName BatteryCycleCount -ErrorAction SilentlyContinue | Select-Object -First 1
            [PSCustomObject]@{
                HasBattery = $true
                Charge = [int]$b.EstimatedChargeRemaining
                Status = [string]$b.Status
                Design = if ($static) { [int]$static.DesignedCapacity } else { 0 }
                Full = if ($full) { [int]$full.FullChargedCapacity } else { 0 }
                Cycles = if ($cyc) { [int]$cyc.CycleCount } else { 0 }
            } | ConvertTo-Json -Compress
            """;

        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct);
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout))
            return new BatteryHealthInfo(false, "Desktop PC (No Battery / UPS)", 0, 0, 0, 0, 0, "AC Desktop Power", "#38BDF8");

        try
        {
            using var doc = JsonDocument.Parse(stdout.Trim());
            var r = doc.RootElement;
            if (!r.TryGetProperty("HasBattery", out var hb) || !hb.GetBoolean())
                return new BatteryHealthInfo(false, "Desktop PC (No Battery Detected)", 0, 0, 0, 0, 0, "AC Desktop Power", "#38BDF8");

            int charge = r.TryGetProperty("Charge", out var c) ? c.GetInt32() : 0;
            string st = r.TryGetProperty("Status", out var s) ? s.GetString() ?? "OK" : "OK";
            int design = r.TryGetProperty("Design", out var d) ? d.GetInt32() : 0;
            int full = r.TryGetProperty("Full", out var f) ? f.GetInt32() : 0;
            int cycles = r.TryGetProperty("Cycles", out var cy) ? cy.GetInt32() : 0;

            double wear = design > 0 && full > 0 ? Math.Clamp((1.0 - (double)full / design) * 100.0, 0, 100) : 0;
            var (verdict, color) = wear switch
            {
                <= 15 => ($"Healthy ({100 - wear:F0}% capacity left)", "#34D399"),
                <= 35 => ($"Moderate Wear ({wear:F0}% lost)", "#FBBF24"),
                _ => ($"Replace Soon ({wear:F0}% wear)", "#F87171")
            };

            return new BatteryHealthInfo(true, $"{charge}% ({st})", charge, design, full, wear, cycles, verdict, color);
        }
        catch
        {
            return new BatteryHealthInfo(false, "Desktop PC (No Battery)", 0, 0, 0, 0, 0, "AC Desktop Power", "#38BDF8");
        }
    }

    public async Task<IReadOnlyList<HardwareFaultDevice>> ScanHardwareFaultsAsync(CancellationToken ct = default)
    {
        const string ps = """
            $faults = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.ConfigManagerErrorCode -ne 0 } | Select-Object -First 25
            $res = foreach ($f in $faults) {
                [PSCustomObject]@{
                    Name = [string]$f.Name
                    Class = [string]$f.PNPClass
                    Code = [int]$f.ConfigManagerErrorCode
                }
            }
            @($res) | ConvertTo-Json -Compress
            """;

        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct);
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout))
            return Array.Empty<HardwareFaultDevice>();

        var list = new List<HardwareFaultDevice>();
        try
        {
            using var doc = JsonDocument.Parse(stdout.Trim());
            var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : doc.RootElement.ValueKind == JsonValueKind.Object ? new List<JsonElement> { doc.RootElement } : new List<JsonElement>();

            foreach (var el in arr)
            {
                string name = el.TryGetProperty("Name", out var n) ? n.GetString() ?? "Unknown Device" : "Unknown Device";
                string cls = el.TryGetProperty("Class", out var c) ? c.GetString() ?? "Device" : "Device";
                int code = el.TryGetProperty("Code", out var cd) ? cd.GetInt32() : 0;
                list.Add(new HardwareFaultDevice(name, cls, code, UsbDebugService.DescribeProblemCode(code)));
            }
        }
        catch { }
        return list;
    }

    public async Task<(bool Succeeded, string Message)> GenerateAndOpenBatteryReportAsync(CancellationToken ct = default)
    {
        var outPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "IONITY-Battery-Report.html");
        var psi = new ProcessStartInfo("powercfg.exe", $"/batteryreport /output \"{outPath}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        if (proc is null) return (false, "Could not run powercfg.");
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode == 0 && File.Exists(outPath))
        {
            try { Process.Start(new ProcessStartInfo(outPath) { UseShellExecute = true }); } catch { }
            return (true, $"Generated & opened official Battery Report → {outPath}");
        }
        return (false, "No battery present on this PC (battery report applies to laptops / UPS).");
    }

    public static void LaunchWindowsMemoryDiagnostic()
    {
        try { Process.Start(new ProcessStartInfo("mdsched.exe") { UseShellExecute = true }); } catch { }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunPowerShellAsync(string script, CancellationToken ct)
    {
        try
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}")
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
