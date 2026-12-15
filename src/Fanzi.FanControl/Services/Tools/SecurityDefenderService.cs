using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public sealed record SecurityCheckRow(string Name, string Status, string Detail, bool IsHealthy)
{
    public string StatusColor => IsHealthy ? "#34D399" : "#FBBF24";
    public string Badge => IsHealthy ? "PROTECTED" : "ATTENTION";
}

public sealed record WindowsSecuritySnapshot(
    int SecurityScore,
    string SecurityGrade,
    string GradeColor,
    string DefenderSummary,
    string FirewallSummary,
    string BitLockerSummary,
    string UpdateSummary,
    IReadOnlyList<SecurityCheckRow> Checks);

/// <summary>
/// Windows Security, Defender, Firewall, BitLocker &amp; Windows Update Status Hub.
/// Provides live posture readout plus 1-click Defender Definition Update and Quick Malware Scan.
/// </summary>
public sealed class SecurityDefenderService
{
    public async Task<WindowsSecuritySnapshot> InspectSecurityAsync(CancellationToken ct = default)
    {
        const string ps = """
            $mp = Get-MpComputerStatus -ErrorAction SilentlyContinue
            $fw = @(Get-NetFirewallProfile -ErrorAction SilentlyContinue)
            $bl = @(Get-BitLockerVolume -ErrorAction SilentlyContinue)
            $hf = @(Get-HotFix -ErrorAction SilentlyContinue | Sort-Object InstalledOn -Descending | Select-Object -First 5)

            [PSCustomObject]@{
                DefenderAvail = ($null -ne $mp)
                RealTime = if ($mp) { [bool]$mp.RealTimeProtectionEnabled } else { $false }
                Antivirus = if ($mp) { [bool]$mp.AntivirusEnabled } else { $false }
                SigAgeDays = if ($mp) { [int]$mp.AntivirusSignatureAge } else { -1 }
                SigVersion = if ($mp) { [string]$mp.AntivirusSignatureVersion } else { '' }
                QuickScanAge = if ($mp) { [int]$mp.QuickScanAge } else { -1 }
                Firewalls = @($fw | ForEach-Object { [PSCustomObject]@{ Name=[string]$_.Name; Enabled=[bool]$_.Enabled } })
                BitLocker = @($bl | ForEach-Object { [PSCustomObject]@{ Mount=[string]$_.MountPoint; Status=[string]$_.ProtectionStatus; Enc=[int]$_.EncryptionPercentage } })
                HotFixes = @($hf | ForEach-Object { "$($_.HotFixID) ($(if($_.InstalledOn){$_.InstalledOn.ToString('yyyy-MM-dd')}else{'—'}))" })
            } | ConvertTo-Json -Depth 4 -Compress
            """;

        var checks = new List<SecurityCheckRow>();
        int score = 100;
        string defSum = "Windows Defender status unavailable";
        string fwSum = "Firewall status unavailable";
        string blSum = "BitLocker not enabled (or requires Admin)";
        string updSum = "Recent Windows Updates checked";

        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct);
        if (exit == 0 && !string.IsNullOrWhiteSpace(stdout))
        {
            try
            {
                using var doc = JsonDocument.Parse(stdout.Trim());
                var r = doc.RootElement;

                bool defAvail = r.TryGetProperty("DefenderAvail", out var da) && da.GetBoolean();
                bool rt = r.TryGetProperty("RealTime", out var rtp) && rtp.GetBoolean();
                int sigAge = r.TryGetProperty("SigAgeDays", out var sa) ? sa.GetInt32() : -1;
                string sigVer = r.TryGetProperty("SigVersion", out var sv) ? sv.GetString() ?? "" : "";
                int scanAge = r.TryGetProperty("QuickScanAge", out var qa) ? qa.GetInt32() : -1;

                if (defAvail)
                {
                    bool sigFresh = sigAge >= 0 && sigAge <= 7;
                    defSum = rt
                        ? $"Real-Time ON · Defs v{sigVer} ({sigAge}d old)"
                        : "Real-Time Protection OFF (or third-party AV active)";
                    if (!rt) score -= 18;
                    if (!sigFresh && sigAge >= 0) score -= 10;

                    checks.Add(new SecurityCheckRow("Windows Defender Real-Time", rt ? "Active" : "Disabled / 3rd-Party", defSum, rt));
                    checks.Add(new SecurityCheckRow("Antivirus Definitions", sigFresh ? $"Fresh ({sigAge}d)" : $"Aging ({sigAge}d)", $"Version {sigVer} · Last Quick Scan: {(scanAge >= 0 ? scanAge + "d ago" : "Unknown")}", sigFresh));
                }

                if (r.TryGetProperty("Firewalls", out var fws) && fws.ValueKind == JsonValueKind.Array)
                {
                    var enabledProfiles = new List<string>();
                    var disabledProfiles = new List<string>();
                    foreach (var f in fws.EnumerateArray())
                    {
                        string n = f.TryGetProperty("Name", out var fn) ? fn.GetString() ?? "" : "";
                        bool en = f.TryGetProperty("Enabled", out var fe) && fe.GetBoolean();
                        if (en) enabledProfiles.Add(n); else disabledProfiles.Add(n);
                    }
                    bool allOn = disabledProfiles.Count == 0 && enabledProfiles.Count > 0;
                    fwSum = allOn
                        ? $"All Profiles ON ({string.Join(", ", enabledProfiles)})"
                        : $"Disabled: {string.Join(", ", disabledProfiles)}";
                    if (!allOn) score -= 20;
                    checks.Add(new SecurityCheckRow("Windows Defender Firewall", allOn ? "All Active" : "Partial", fwSum, allOn));
                }

                if (r.TryGetProperty("BitLocker", out var bls) && bls.ValueKind == JsonValueKind.Array && bls.GetArrayLength() > 0)
                {
                    var parts = new List<string>();
                    bool anyOn = false;
                    foreach (var b in bls.EnumerateArray())
                    {
                        string m = b.TryGetProperty("Mount", out var bm) ? bm.GetString() ?? "" : "";
                        string st = b.TryGetProperty("Status", out var bs) ? bs.GetString() ?? "" : "";
                        int enc = b.TryGetProperty("Enc", out var be) ? be.GetInt32() : 0;
                        if (st.Equals("On", StringComparison.OrdinalIgnoreCase) || st == "1") anyOn = true;
                        parts.Add($"{m} {st} ({enc}%)");
                    }
                    blSum = string.Join(" · ", parts);
                    checks.Add(new SecurityCheckRow("BitLocker Drive Encryption", anyOn ? "Protected" : "Off", blSum, anyOn));
                }
                else
                {
                    checks.Add(new SecurityCheckRow("BitLocker Drive Encryption", "Off / Admin Needed", "No active BitLocker volumes reported.", true));
                }

                if (r.TryGetProperty("HotFixes", out var hfs) && hfs.ValueKind == JsonValueKind.Array && hfs.GetArrayLength() > 0)
                {
                    var kbs = hfs.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList();
                    updSum = $"Latest patches: {string.Join(", ", kbs.Take(3))}";
                    checks.Add(new SecurityCheckRow("Windows Update Patches", $"{kbs.Count} recent", updSum, true));
                }
            }
            catch { }
        }

        score = Math.Clamp(score, 20, 100);
        var (grade, color) = ScoreToSecurityGrade(score);
        return new WindowsSecuritySnapshot(score, grade, color, defSum, fwSum, blSum, updSum, checks);
    }

    public async Task<(bool Succeeded, string Message)> UpdateDefenderDefinitionsAsync(CancellationToken ct = default)
    {
        var mp = FindMpCmdRun();
        if (mp is null) return (false, "MpCmdRun.exe not found (Windows Defender may be disabled).");
        var (exit, stdout, stderr) = await RunProcessAsync(mp, "-SignatureUpdate", ct);
        return exit == 0
            ? (true, "Windows Defender virus & spyware definitions updated cleanly.")
            : (false, $"Definition update returned exit {exit}: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
    }

    public async Task<(bool Succeeded, string Message)> RunDefenderQuickScanAsync(CancellationToken ct = default)
    {
        var mp = FindMpCmdRun();
        if (mp is null) return (false, "MpCmdRun.exe not found (Windows Defender may be disabled).");
        var (exit, stdout, stderr) = await RunProcessAsync(mp, "-Scan -ScanType 1", ct);
        return exit == 0
            ? (true, "Windows Defender Quick Scan finished — zero threats found.")
            : exit == 2
                ? (false, "⚠ Windows Defender Quick Scan detected threats — open Windows Security immediately!")
                : (false, $"Quick Scan returned exit {exit}: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
    }

    public static void OpenWindowsSecurityCenter() => LaunchUri("windowsdefender:");
    public static void OpenWindowsUpdateCenter() => LaunchUri("ms-settings:windowsupdate");

    public static (string Grade, string Color) ScoreToSecurityGrade(int score) => score switch
    {
        >= 92 => ("A+ SECURE", "#34D399"),
        >= 80 => ("A STRONG", "#34D399"),
        >= 65 => ("B MODERATE", "#38BDF8"),
        _ => ("C NEEDS ATTENTION", "#FBBF24")
    };

    private static string? FindMpCmdRun()
    {
        var std = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        return File.Exists(std) ? std : null;
    }

    private static void LaunchUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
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
        catch (Exception ex) { return (-1, "", ex.Message); }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunPowerShellAsync(string script, CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return await RunProcessAsync("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}", ct);
    }
}
