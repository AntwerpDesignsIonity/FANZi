using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public sealed record CrashEventEntry(
    DateTime Timestamp,
    string Kind,            // "BSOD Minidump", "BugCheck", "Kernel-Power", "App Crash"
    string StopCode,        // e.g. "0x00000116 (VIDEO_TDR_FAILURE)"
    string SuspectedSource,
    string PlainEnglishFix,
    string SeverityColor,
    string RawDetails)
{
    public string TimeText => Timestamp.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}

public sealed record CrashAnalysisReport(
    int TotalBsods30d,
    int TotalAppCrashes7d,
    string StabilityVerdict,
    string VerdictColor,
    IReadOnlyList<CrashEventEntry> Entries);

/// <summary>
/// Built-in BSOD &amp; Windows Crash Analyzer (BlueScreenView Lite).
/// Inspects C:\Windows\Minidump\*.dmp files, WER BugCheck events (ID 1001), Kernel-Power 41,
/// and Application Error crashes (ID 1000) — translating raw hex Stop Codes into clear fix steps.
/// </summary>
public sealed class BsodCrashAnalyzerService
{
    private static readonly Regex HexStopCodeRx = new(@"0x[0-9A-Fa-f]{4,8}", RegexOptions.Compiled);

    private static readonly Dictionary<string, (string Name, string Fix)> KnownStopCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0x0000000A"] = ("IRQL_NOT_LESS_OR_EQUAL", "Usually a buggy kernel driver or unstable RAM overclock. Update motherboard/GPU drivers and test RAM stability."),
        ["0x0000001A"] = ("MEMORY_MANAGEMENT", "RAM fault, unstable XMP/EXPO timing, or corrupt pagefile. Run Windows Memory Diagnostic (mdsched) and check XMP."),
        ["0x0000003B"] = ("SYSTEM_SERVICE_EXCEPTION", "Graphics driver or kernel security/anti-cheat crash. Update GPU driver & run SFC / DISM in OS Diagnostics."),
        ["0x00000050"] = ("PAGE_FAULT_IN_NONPAGED_AREA", "Faulty RAM stick, antivirus filter driver, or NTFS error. Run Memory Diagnostic and CHKDSK."),
        ["0x0000007E"] = ("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "Driver compatibility crash after Windows Update. Check Driver Updater for chipset/GPU updates."),
        ["0x0000009F"] = ("DRIVER_POWER_STATE_FAILURE", "A device driver stalled during Sleep/Hibernation. Disable Fast Startup & USB Selective Suspend in BIOS & Firmware tab."),
        ["0x000000D1"] = ("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "Network, storage, or USB driver accessed invalid memory. Update NIC/chipset drivers."),
        ["0x000000EF"] = ("CRITICAL_PROCESS_DIED", "Essential Windows system process crashed or SSD disconnected. Check S.M.A.R.T. health and run DISM + SFC."),
        ["0x00000116"] = ("VIDEO_TDR_FAILURE", "GPU driver stopped responding and failed to reset. Clean-reinstall NVIDIA/AMD/Intel GPU driver & check GPU temperatures."),
        ["0x00000124"] = ("WHEA_UNCORRECTABLE_ERROR", "Hardware-level CPU/PCIe/VRM error (often unstable undervolt/overclock or overheating). Reset BIOS overclock & check temps."),
        ["0x00000133"] = ("DPC_WATCHDOG_VIOLATION", "SSD firmware, Wi-Fi, or GPU driver hung CPU interrupt queue. Update NVMe/Wi-Fi/GPU drivers."),
        ["0x00000139"] = ("KERNEL_SECURITY_CHECK_FAILURE", "Corrupted kernel data structure from outdated driver or faulty RAM. Run SFC + Memory Diagnostic.")
    };

    public static (string StopLabel, string Advice) TranslateStopCode(string? hexCode)
    {
        if (string.IsNullOrWhiteSpace(hexCode))
            return ("Unknown Stop Code", "Inspect Windows Event Viewer & update GPU/chipset drivers.");

        var normalized = NormalizeHexCode(hexCode);
        if (KnownStopCodes.TryGetValue(normalized, out var info))
            return ($"{normalized} ({info.Name})", info.Fix);

        return ($"{normalized} (Windows BugCheck)", "Update motherboard chipset & GPU drivers, then run OS Diagnostics (DISM + SFC).");
    }

    public static string NormalizeHexCode(string hex)
    {
        var clean = hex.Trim();
        if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            clean = clean[2..];
        if (uint.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint val))
            return $"0x{val:X8}";
        return hex.Trim().ToUpperInvariant();
    }

    public async Task<CrashAnalysisReport> AnalyzeCrashesAsync(CancellationToken ct = default)
    {
        var entries = new List<CrashEventEntry>();
        int bsodCount = 0;
        int appCrashCount = 0;

        // 1. Inspect C:\Windows\Minidump\*.dmp
        try
        {
            var dumpDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
            if (Directory.Exists(dumpDir))
            {
                foreach (var file in Directory.GetFiles(dumpDir, "*.dmp").OrderByDescending(File.GetLastWriteTime).Take(15))
                {
                    var fi = new FileInfo(file);
                    bool validMdmp = IsMinidumpHeaderValid(file);
                    bsodCount++;
                    entries.Add(new CrashEventEntry(
                        fi.LastWriteTime,
                        "BSOD Minidump",
                        validMdmp ? "Kernel Minidump (.dmp)" : "Crash Dump File",
                        fi.Name,
                        "Open Driver Updater & run Memory Diagnostic if blue screens repeat.",
                        "#F87171",
                        $"{fi.FullName} ({ArchiveEntryInfo.FormatBytes(fi.Length)})"));
                }
            }
        }
        catch { }

        // 2. Query Windows System BugCheck (1001) + Kernel-Power (41) + Application Crashes (1000)
        const string ps = """
            $bsodSince = (Get-Date).AddDays(-30)
            $appSince = (Get-Date).AddDays(-7)
            $out = @()

            $sys = Get-WinEvent -FilterHashtable @{ LogName='System'; Id=@(1001,41); StartTime=$bsodSince } -MaxEvents 20 -ErrorAction SilentlyContinue
            foreach ($e in $sys) {
                $msg = ([string]$e.Message -replace '\s+',' ')
                if ($msg.Length -gt 240) { $msg = $msg.Substring(0,240) }
                $out += [PSCustomObject]@{ Time=$e.TimeCreated.ToString('o'); Id=[int]$e.Id; Provider=[string]$e.ProviderName; Msg=$msg }
            }

            $app = Get-WinEvent -FilterHashtable @{ LogName='Application'; Id=@(1000); StartTime=$appSince } -MaxEvents 15 -ErrorAction SilentlyContinue
            foreach ($e in $app) {
                $msg = ([string]$e.Message -replace '\s+',' ')
                if ($msg.Length -gt 240) { $msg = $msg.Substring(0,240) }
                $out += [PSCustomObject]@{ Time=$e.TimeCreated.ToString('o'); Id=[int]$e.Id; Provider=[string]$e.ProviderName; Msg=$msg }
            }
            @($out) | ConvertTo-Json -Compress
            """;

        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct);
        if (exit == 0 && !string.IsNullOrWhiteSpace(stdout))
        {
            try
            {
                using var doc = JsonDocument.Parse(stdout.Trim());
                var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement.EnumerateArray().ToList()
                    : doc.RootElement.ValueKind == JsonValueKind.Object ? new List<JsonElement> { doc.RootElement } : new List<JsonElement>();

                foreach (var el in arr)
                {
                    DateTime dt = el.TryGetProperty("Time", out var t) && DateTime.TryParse(t.GetString(), out var parsedDt) ? parsedDt : DateTime.Now;
                    int id = el.TryGetProperty("Id", out var eid) ? eid.GetInt32() : 0;
                    string prov = el.TryGetProperty("Provider", out var p) ? p.GetString() ?? "" : "";
                    string msg = el.TryGetProperty("Msg", out var m) ? m.GetString() ?? "" : "";

                    if (id == 1001 && msg.Contains("bugcheck", StringComparison.OrdinalIgnoreCase))
                    {
                        bsodCount++;
                        var match = HexStopCodeRx.Match(msg);
                        var (label, advice) = TranslateStopCode(match.Success ? match.Value : null);
                        entries.Add(new CrashEventEntry(dt, "BugCheck (BSOD)", label, prov, advice, "#F87171", msg));
                    }
                    else if (id == 41)
                    {
                        entries.Add(new CrashEventEntry(
                            dt, "Kernel-Power 41", "Unexpected Reboot / Power Loss", prov,
                            "System lost power or hard-reset. Check PSU rails, disable Fast Startup, and monitor CPU/GPU temps.",
                            "#FBBF24", msg));
                    }
                    else if (id == 1000)
                    {
                        appCrashCount++;
                        var appMatch = Regex.Match(msg, @"Faulting application name:\s*([^,\s]+)", RegexOptions.IgnoreCase);
                        string appName = appMatch.Success ? appMatch.Groups[1].Value : "Application";
                        entries.Add(new CrashEventEntry(
                            dt, "App Crash", $"Faulting App: {appName}", prov,
                            "Update or repair this application; run SFC in OS Diagnostics if system DLLs are involved.",
                            "#38BDF8", msg));
                    }
                }
            }
            catch { }
        }

        var sorted = entries.OrderByDescending(e => e.Timestamp).Take(40).ToList();
        var (verdict, color) = bsodCount > 0
            ? ($"{bsodCount} BSOD(s) in 30d — Action Recommended", "#F87171")
            : appCrashCount >= 5
                ? ($"0 BSODs · {appCrashCount} App Crash(es) in 7d", "#FBBF24")
                : ("Rock Solid — Zero BSODs Detected", "#34D399");

        return new CrashAnalysisReport(bsodCount, appCrashCount, verdict, color, sorted);
    }

    private static bool IsMinidumpHeaderValid(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            byte[] header = new byte[4];
            return fs.Read(header, 0, 4) == 4 && header[0] == 'M' && header[1] == 'D' && header[2] == 'M' && header[3] == 'P';
        }
        catch { return false; }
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
