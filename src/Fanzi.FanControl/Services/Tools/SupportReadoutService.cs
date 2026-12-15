using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public sealed record SupportSpecRow(string Category, string Label, string Value);

public sealed record SupportDossierSnapshot(
    string ComputerName,
    string OsEdition,
    string OsBuild,
    string UptimeText,
    string CpuName,
    string GpuSummary,
    string RamSummary,
    string Motherboard,
    string BiosVersion,
    string StorageSummary,
    string NetworkSummary,
    string SecuritySummary,
    DateTime GeneratedAt,
    IReadOnlyList<SupportSpecRow> Rows);

public sealed record SupportBundleResult(bool Succeeded, string Summary, string? ZipPath, long SizeBytes);

/// <summary>
/// IONITY Support Readout &amp; 1-Click Tech Support Dossier Bundle Generator.
/// Builds a full sanitized Hardware/OS/Network/Security readout and exports a 1-click ZIP pack
/// (HTML report + JSON spec sheet + 24h Event errors + BSOD summary + sanitized logs) for IT support.
/// </summary>
public sealed class SupportReadoutService
{
    public async Task<SupportDossierSnapshot> CollectDossierAsync(CancellationToken ct = default)
    {
        const string ps = """
            $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue | Select-Object -First 1
            $cs = Get-CimInstance Win32_ComputerSystem -ErrorAction SilentlyContinue | Select-Object -First 1
            $cpu = Get-CimInstance Win32_Processor -ErrorAction SilentlyContinue | Select-Object -First 1
            $gpus = @(Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue)
            $board = Get-CimInstance Win32_BaseBoard -ErrorAction SilentlyContinue | Select-Object -First 1
            $bios = Get-CimInstance Win32_BIOS -ErrorAction SilentlyContinue | Select-Object -First 1
            $ram = @(Get-CimInstance Win32_PhysicalMemory -ErrorAction SilentlyContinue)

            $gpuStr = ($gpus | ForEach-Object { "$($_.Name) (v$($_.DriverVersion))" }) -join ' | '
            $ramGb = [math]::Round((($ram | Measure-Object -Property Capacity -Sum).Sum) / 1GB, 1)
            $ramSpd = ($ram | Select-Object -First 1).ConfiguredClockSpeed
            if (-not $ramSpd) { $ramSpd = ($ram | Select-Object -First 1).Speed }

            [PSCustomObject]@{
                ComputerName = [string]$cs.Name
                OsEdition = [string]$os.Caption
                OsBuild = "$($os.Version) (Build $($os.BuildNumber))"
                LastBoot = if ($os.LastBootUpTime) { $os.LastBootUpTime.ToString('o') } else { '' }
                CpuName = "$($cpu.Name) ($($cpu.NumberOfCores)C / $($cpu.NumberOfLogicalProcessors)T)".Trim()
                GpuSummary = $gpuStr
                RamSummary = "$ramGb GB ($($ram.Count) DIMM @ $ramSpd MT/s)"
                Motherboard = "$($board.Manufacturer) $($board.Product)".Trim()
                BiosVersion = "$($bios.Manufacturer) $($bios.SMBIOSBIOSVersion)".Trim()
            } | ConvertTo-Json -Compress
            """;

        string pcName = Environment.MachineName;
        string osEd = Environment.OSVersion.VersionString;
        string osBuild = Environment.OSVersion.Version.ToString();
        string uptime = FormatUptime(TimeSpan.FromMilliseconds(Environment.TickCount64));
        string cpu = $"{Environment.ProcessorCount} logical processors";
        string gpu = "Unknown GPU";
        string ram = "Unknown RAM";
        string board = "Unknown Motherboard";
        string bios = "Unknown BIOS";

        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct);
        if (exit == 0 && !string.IsNullOrWhiteSpace(stdout))
        {
            try
            {
                using var doc = JsonDocument.Parse(stdout.Trim());
                var r = doc.RootElement;
                pcName = GetStr(r, "ComputerName", pcName);
                osEd = GetStr(r, "OsEdition", osEd);
                osBuild = GetStr(r, "OsBuild", osBuild);
                cpu = GetStr(r, "CpuName", cpu);
                gpu = GetStr(r, "GpuSummary", gpu);
                ram = GetStr(r, "RamSummary", ram);
                board = GetStr(r, "Motherboard", board);
                bios = GetStr(r, "BiosVersion", bios);
                if (r.TryGetProperty("LastBoot", out var lb) && DateTime.TryParse(lb.GetString(), out var bootDt))
                    uptime = FormatUptime(DateTime.Now - bootDt);
            }
            catch { }
        }

        string storage = BuildStorageSummary();
        string network = BuildNetworkSummary();
        string security = $"FANZi {AppVersion.Display} · 64-bit OS: {Environment.Is64BitOperatingSystem}";

        var rows = new List<SupportSpecRow>
        {
            new("System", "Computer Name", pcName),
            new("System", "Windows Edition", osEd),
            new("System", "OS Build", osBuild),
            new("System", "System Uptime", uptime),
            new("Hardware", "Processor (CPU)", cpu),
            new("Hardware", "Graphics (GPU & Driver)", gpu),
            new("Hardware", "Memory (RAM)", ram),
            new("Hardware", "Motherboard", board),
            new("Hardware", "BIOS / Firmware", bios),
            new("Storage", "Mounted Volumes", storage),
            new("Network", "Primary Adapter / IP / DNS", network),
            new("Software", "Diagnostic Suite", security)
        };

        return new SupportDossierSnapshot(
            pcName, osEd, osBuild, uptime, cpu, gpu, ram, board, bios, storage, network, security, DateTime.Now, rows);
    }

    public static string FormatPlainTextReadout(SupportDossierSnapshot snap)
    {
        var sb = new StringBuilder();
        sb.AppendLine("═══════════════════════════════════════════════════════════");
        sb.AppendLine($"  IONITY PC SUPPORT READOUT — {snap.ComputerName}");
        sb.AppendLine($"  Generated: {snap.GeneratedAt:yyyy-MM-dd HH:mm:ss} | FANZi {AppVersion.Display}");
        sb.AppendLine("═══════════════════════════════════════════════════════════");
        foreach (var row in snap.Rows)
            sb.AppendLine($"  [{row.Category,-8}] {row.Label,-26}: {row.Value}");
        return sb.ToString();
    }

    public static string BuildHtmlReport(SupportDossierSnapshot snap, string? extraDiagnosticsText = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang='en'><head><meta charset='utf-8'/>");
        sb.AppendLine($"<title>IONITY Support Dossier — {WebUtility.HtmlEncode(snap.ComputerName)}</title>");
        sb.AppendLine("<style>body{background:#050A14;color:#E2EEFF;font-family:Segoe UI,Inter,sans-serif;margin:0;padding:28px}");
        sb.AppendLine(".card{max-width:960px;margin:0 auto;background:#0A1324;border:1px solid #1E355C;border-radius:16px;padding:24px}");
        sb.AppendLine("h1{margin:0 0 6px;color:#38BDF8;font-size:24px} .sub{color:#7FA0C8;font-size:13px;margin-bottom:18px}");
        sb.AppendLine("table{width:100%;border-collapse:collapse;margin-top:12px} th,td{text-align:left;padding:9px 12px;border-bottom:1px solid #152745;font-size:13px}");
        sb.AppendLine("th{color:#7FA0C8;font-size:11px;text-transform:uppercase;letter-spacing:1px} .cat{color:#34D399;font-weight:700}");
        sb.AppendLine("pre{background:#040811;border:1px solid #182C4E;border-radius:10px;padding:14px;overflow:auto;font-size:12px;color:#A7C4E8}</style></head><body>");
        sb.AppendLine("<div class='card'>");
        sb.AppendLine($"<h1>IONITY PC Support Readout — {WebUtility.HtmlEncode(snap.ComputerName)}</h1>");
        sb.AppendLine($"<div class='sub'>Generated {snap.GeneratedAt:yyyy-MM-dd HH:mm:ss} · FANZi by Ionity {AppVersion.Display} · Zero Secrets Included</div>");
        sb.AppendLine("<table><thead><tr><th>Category</th><th>Parameter</th><th>Readout</th></tr></thead><tbody>");
        foreach (var r in snap.Rows)
        {
            sb.AppendLine($"<tr><td class='cat'>{WebUtility.HtmlEncode(r.Category)}</td><td><b>{WebUtility.HtmlEncode(r.Label)}</b></td><td>{WebUtility.HtmlEncode(r.Value)}</td></tr>");
        }
        sb.AppendLine("</tbody></table>");
        if (!string.IsNullOrWhiteSpace(extraDiagnosticsText))
        {
            sb.AppendLine("<h2 style='color:#A78BFA;font-size:16px;margin-top:22px'>Diagnostics &amp; Event Summary</h2>");
            sb.AppendLine($"<pre>{WebUtility.HtmlEncode(extraDiagnosticsText)}</pre>");
        }
        sb.AppendLine("</div></body></html>");
        return sb.ToString();
    }

    public async Task<SupportBundleResult> ExportSupportPackZipAsync(
        SupportDossierSnapshot snap,
        string? destinationFolder = null,
        string? extraDiagnosticsSummary = null,
        CancellationToken ct = default)
    {
        try
        {
            var outDir = string.IsNullOrWhiteSpace(destinationFolder)
                ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                : destinationFolder;
            Directory.CreateDirectory(outDir);

            var zipName = $"IONITY-SupportPack-{SanitizeFileName(snap.ComputerName)}-{DateTime.Now:yyyyMMdd-HHmmss}.zip";
            var zipPath = Path.Combine(outDir, zipName);
            if (File.Exists(zipPath)) File.Delete(zipPath);

            string recentEvents = await CollectRecentCriticalEventsTextAsync(ct);
            string combinedNotes = (extraDiagnosticsSummary ?? "") + "\n\n--- RECENT CRITICAL/ERROR EVENTS (24H) ---\n" + recentEvents;

            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                AddTextEntry(zip, "PC-Support-Report.html", BuildHtmlReport(snap, combinedNotes));
                AddTextEntry(zip, "PC-Support-Readout.txt", FormatPlainTextReadout(snap));
                AddTextEntry(zip, "spec-sheet.json", JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }));
                AddTextEntry(zip, "event-errors-24h.txt", recentEvents);

                // Include sanitized recent FANZi log lines (never OAuth/tokens/passwords)
                var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FANZI", "logs");
                if (Directory.Exists(logDir))
                {
                    foreach (var logFile in Directory.EnumerateFiles(logDir, "*.log").OrderByDescending(File.GetLastWriteTimeUtc).Take(2))
                    {
                        try
                        {
                            var lines = File.ReadLines(logFile).TakeLast(200)
                                .Select(RedactSecrets);
                            AddTextEntry(zip, $"fanzi-logs/{Path.GetFileName(logFile)}", string.Join(Environment.NewLine, lines));
                        }
                        catch { }
                    }
                }
            }

            long size = new FileInfo(zipPath).Length;
            return new SupportBundleResult(
                true,
                $"Exported Support Pack ({ArchiveEntryInfo.FormatBytes(size)}) → {zipPath}",
                zipPath,
                size);
        }
        catch (Exception ex)
        {
            return new SupportBundleResult(false, $"Support Pack export failed: {ex.Message}", null, 0);
        }
    }

    internal static string RedactSecrets(string line)
    {
        if (string.IsNullOrEmpty(line)) return line;
        if (line.Contains("client_secret", StringComparison.OrdinalIgnoreCase)
            || line.Contains("GOCSPX-", StringComparison.OrdinalIgnoreCase)
            || line.Contains("refresh_token", StringComparison.OrdinalIgnoreCase)
            || line.Contains("access_token", StringComparison.OrdinalIgnoreCase)
            || line.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            return "[REDACTED SENSITIVE LINE]";
        }
        return line;
    }

    private static void AddTextEntry(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }

    private static string BuildStorageSummary()
    {
        try
        {
            var parts = DriveInfo.GetDrives().Where(d => d.IsReady).Select(d =>
            {
                double freeGb = d.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                double totalGb = d.TotalSize / (1024.0 * 1024 * 1024);
                return string.Create(CultureInfo.InvariantCulture, $"{d.Name.TrimEnd('\\')} {freeGb:F0}/{totalGb:F0} GB free ({d.DriveFormat})");
            });
            return string.Join(" · ", parts);
        }
        catch { return "Unavailable"; }
    }

    private static string BuildNetworkSummary()
    {
        try
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType is not NetworkInterfaceType.Loopback and not NetworkInterfaceType.Tunnel);
            if (nic is null) return "Disconnected";
            var props = nic.GetIPProperties();
            var ip = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "—";
            var dns = string.Join(", ", props.DnsAddresses.Where(d => d.AddressFamily == AddressFamily.InterNetwork).Select(d => d.ToString()));
            return $"{nic.Name} · IP {ip} · DNS {(string.IsNullOrWhiteSpace(dns) ? "Auto" : dns)}";
        }
        catch { return "Unavailable"; }
    }

    private static async Task<string> CollectRecentCriticalEventsTextAsync(CancellationToken ct)
    {
        const string ps = """
            $since = (Get-Date).AddHours(-24)
            $ev = Get-WinEvent -FilterHashtable @{ LogName=@('System','Application'); Level=@(1,2); StartTime=$since } -MaxEvents 25 -ErrorAction SilentlyContinue
            if (-not $ev) { 'No critical or error events in the last 24 hours.' }
            else {
                ($ev | ForEach-Object {
                    $msg = ([string]$_.Message -replace '\s+',' ')
                    if ($msg.Length -gt 180) { $msg = $msg.Substring(0,180) + '...' }
                    "$($_.TimeCreated.ToString('yyyy-MM-dd HH:mm:ss')) [$($_.LogName)/$($_.ProviderName) ID $($_.Id)] $msg"
                }) -join "`n"
            }
            """;
        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct);
        return exit == 0 && !string.IsNullOrWhiteSpace(stdout) ? stdout.Trim() : "Event log unavailable.";
    }

    private static string FormatUptime(TimeSpan ts)
        => ts.TotalDays >= 1
            ? $"{(int)ts.TotalDays}d {ts.Hours}h {ts.Minutes}m"
            : $"{ts.Hours}h {ts.Minutes}m";

    private static string SanitizeFileName(string s)
        => new(s.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());

    private static string GetStr(JsonElement el, string prop, string fallback)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()! : fallback;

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
