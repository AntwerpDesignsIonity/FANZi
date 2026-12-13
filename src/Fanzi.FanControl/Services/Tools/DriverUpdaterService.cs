using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

/// <summary>Official vendor driver portal entry matched from PCI/USB IDs or manufacturer names.</summary>
public sealed record KnownDriverVendor(
    string Id,
    string DisplayName,
    string Category,
    string OfficialUrl,
    string[] HardwareIdTokens,
    string[] NameTokens);

/// <summary>One installed hardware driver (or problem device) discovered on this PC.</summary>
public sealed record InstalledDriverInfo(
    string DeviceName,
    string Manufacturer,
    string DeviceClass,
    string Version,
    string DriverDate,
    int? AgeDays,
    string InfName,
    string HardwareId,
    int ProblemCode,
    KnownDriverVendor? KnownVendor)
{
    public bool HasProblem => ProblemCode != 0;
    public bool IsAging => !HasProblem && AgeDays is >= 730; // 2+ years old
    public bool HasOfficialLink => KnownVendor is not null;
    public string KnownVendorName => KnownVendor?.DisplayName ?? Manufacturer;
    public string OfficialUrl => KnownVendor?.OfficialUrl ?? "";

    public string StatusLabel => HasProblem
        ? $"Problem (Code {ProblemCode})"
        : IsAging
            ? "Aging (>2 yrs)"
            : "Installed";

    public string StatusColor => HasProblem
        ? "#F87171"
        : IsAging
            ? "#FBBF24"
            : "#34D399";
}

/// <summary>One Microsoft-signed driver update reported by Windows Update Agent.</summary>
public sealed record PendingDriverUpdate(
    string Title,
    string DriverModel,
    string Manufacturer,
    string DriverClass,
    string DriverDate,
    double SizeMb,
    string UpdateId)
{
    public string SizeDisplay => SizeMb > 0 ? $"{SizeMb.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)} MB" : "Auto";
}

/// <summary>Result of running "Update All Drivers" (Windows Update drivers + PnP device rescan).</summary>
public sealed record DriverUpdateRunResult(
    int InstalledCount,
    int FailedCount,
    bool RebootRequired,
    string Summary);

/// <summary>
/// Curated, safe catalogue of known PC hardware vendors mapped to their official first-party driver portals.
/// Matches by PCI VEN_ / USB VID_ hardware IDs first, then by manufacturer / device name.
/// </summary>
public static class KnownDriverCatalog
{
    public static IReadOnlyList<KnownDriverVendor> Vendors { get; } = new KnownDriverVendor[]
    {
        new("nvidia", "NVIDIA GeForce / RTX", "GPU", "https://www.nvidia.com/en-us/drivers/",
            new[] { "VEN_10DE", "VID_0955" }, new[] { "NVIDIA" }),
        new("amd-gpu", "AMD Radeon Graphics", "GPU", "https://www.amd.com/en/support/download/drivers.html",
            new[] { "VEN_1002" }, new[] { "AMD Radeon", "ATI Technologies", "Advanced Micro Devices, Inc." }),
        new("amd-chipset", "AMD Ryzen Chipset", "Chipset", "https://www.amd.com/en/support/download/drivers.html",
            new[] { "VEN_1022" }, new[] { "AMD PSP", "AMD SMBus", "AMD GPIO", "AMD PCI" }),
        new("intel", "Intel Graphics / Chipset / Wi-Fi", "Intel", "https://www.intel.com/content/www/us/en/support/detect.html",
            new[] { "VEN_8086", "VID_8087" }, new[] { "Intel(R)", "Intel Corporation" }),
        new("realtek", "Realtek Audio / LAN / Wi-Fi", "Audio & Net", "https://www.realtek.com/Download/Index?cate_id=193",
            new[] { "VEN_10EC", "VID_0BDA" }, new[] { "Realtek" }),
        new("qualcomm", "Qualcomm / Killer Networking", "Network", "https://www.intel.com/content/www/us/en/download-center/home.html",
            new[] { "VEN_17CB", "VEN_1969" }, new[] { "Qualcomm", "Killer", "Atheros" }),
        new("broadcom", "Broadcom Network", "Network", "https://www.broadcom.com/support/download-search",
            new[] { "VEN_14E4", "VID_0A5C" }, new[] { "Broadcom" }),
        new("mediatek", "MediaTek Wi-Fi / Bluetooth", "Network", "https://www.catalog.update.microsoft.com/Search.aspx?q=MediaTek",
            new[] { "VEN_14C3", "VID_0E8D" }, new[] { "MediaTek" }),
        new("samsung", "Samsung NVMe / SSD", "Storage", "https://semiconductor.samsung.com/consumer-storage/support/tools/",
            new[] { "VEN_144D" }, new[] { "Samsung" }),
        new("wd", "Western Digital / SanDisk SSD", "Storage", "https://support-en.wd.com/app/products/downloads/softwaredownloads",
            new[] { "VEN_15B7" }, new[] { "Western Digital", "SanDisk", "WD_BLACK" }),
        new("crucial", "Crucial / Micron Storage", "Storage", "https://www.crucial.com/support/storage-executive",
            new[] { "VEN_C0A9" }, new[] { "Crucial", "Micron" }),
        new("asmedia", "ASMedia USB / SATA", "Chipset", "https://www.catalog.update.microsoft.com/Search.aspx?q=ASMedia",
            new[] { "VEN_1B21" }, new[] { "ASMedia" }),
        new("asus", "ASUS Motherboard / ROG", "Board", "https://www.asus.com/support/download-center/",
            new[] { "VEN_1043", "VID_0B05" }, new[] { "ASUSTeK", "ASUS" }),
        new("msi", "MSI Motherboard / Gaming", "Board", "https://www.msi.com/support/download",
            new[] { "VEN_1462", "VID_1462" }, new[] { "Micro-Star", "MSI" }),
        new("gigabyte", "Gigabyte / AORUS", "Board", "https://www.gigabyte.com/Support",
            new[] { "VEN_1458", "VID_048D" }, new[] { "Gigabyte", "AORUS" }),
        new("asrock", "ASRock Motherboard", "Board", "https://www.asrock.com/support/index.asp",
            new[] { "VEN_1849", "VID_26CE" }, new[] { "ASRock" }),
        new("corsair", "Corsair iCUE / Peripherals", "Peripherals", "https://www.corsair.com/us/en/s/downloads",
            new[] { "VID_1B1C" }, new[] { "Corsair" }),
        new("steelseries", "SteelSeries GG", "Peripherals", "https://steelseries.com/gg",
            new[] { "VID_1038" }, new[] { "SteelSeries" }),
        new("logitech", "Logitech G HUB", "Peripherals", "https://www.logitechg.com/en-us/innovation/g-hub.html",
            new[] { "VID_046D" }, new[] { "Logitech" }),
        new("razer", "Razer Synapse", "Peripherals", "https://www.razer.com/synapse-3",
            new[] { "VID_1532" }, new[] { "Razer" }),
    };

    public static KnownDriverVendor? Match(string? hardwareId, string? manufacturer, string? deviceName)
    {
        if (!string.IsNullOrWhiteSpace(hardwareId))
        {
            foreach (var v in Vendors)
            {
                foreach (var token in v.HardwareIdTokens)
                {
                    if (hardwareId.Contains(token, StringComparison.OrdinalIgnoreCase))
                        return v;
                }
            }
        }

        string combined = $"{manufacturer} {deviceName}";
        if (!string.IsNullOrWhiteSpace(combined))
        {
            foreach (var v in Vendors)
            {
                foreach (var token in v.NameTokens)
                {
                    if (combined.Contains(token, StringComparison.OrdinalIgnoreCase))
                        return v;
                }
            }
        }

        return null;
    }
}

/// <summary>
/// Scans installed Windows hardware drivers, matches known vendor drivers, checks Windows Update Agent
/// for official Microsoft-signed driver updates, and installs all available updates safely.
/// </summary>
public sealed class DriverUpdaterService
{
    private static readonly HashSet<string> InterestingClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Display", "Net", "Media", "MEDIA", "Bluetooth", "SCSIAdapter", "DiskDrive",
        "USB", "USBDevice", "HIDClass", "AudioEndpoint", "Sensor", "System", "Monitor", "Biometric"
    };

    /// <summary>Enumerates installed signed hardware drivers + any devices with ConfigManager errors.</summary>
    public Task<IReadOnlyList<InstalledDriverInfo>> ScanInstalledDriversAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult<IReadOnlyList<InstalledDriverInfo>>(Array.Empty<InstalledDriverInfo>());

        return Task.Run(() =>
            OperatingSystem.IsWindows()
                ? ScanInstalledDriversWindows(ct)
                : (IReadOnlyList<InstalledDriverInfo>)Array.Empty<InstalledDriverInfo>(), ct);
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<InstalledDriverInfo> ScanInstalledDriversWindows(CancellationToken ct)
    {
        var results = new List<InstalledDriverInfo>();
        var problemMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var errSearcher = new ManagementObjectSearcher(
                "SELECT DeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
            foreach (ManagementObject obj in errSearcher.Get())
            {
                if (ct.IsCancellationRequested) break;
                string? id = obj["DeviceID"]?.ToString();
                int code = Convert.ToInt32(obj["ConfigManagerErrorCode"] ?? 0);
                if (!string.IsNullOrEmpty(id) && code != 0)
                    problemMap[id] = code;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("DriverUpdater: Win32_PnPEntity error scan failed", ex);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var drvSearcher = new ManagementObjectSearcher(
                "SELECT DeviceName, Manufacturer, DeviceClass, DriverVersion, DriverDate, InfName, HardWareID, DeviceID FROM Win32_PnPSignedDriver");
            foreach (ManagementObject obj in drvSearcher.Get())
            {
                if (ct.IsCancellationRequested) break;

                string name = obj["DeviceName"]?.ToString()?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(name)) continue;

                string cls = obj["DeviceClass"]?.ToString()?.Trim() ?? "Other";
                string mfg = obj["Manufacturer"]?.ToString()?.Trim() ?? "";
                string ver = obj["DriverVersion"]?.ToString()?.Trim() ?? "";
                string rawDate = obj["DriverDate"]?.ToString()?.Trim() ?? "";
                string inf = obj["InfName"]?.ToString()?.Trim() ?? "";
                string hwId = obj["HardWareID"]?.ToString()?.Trim() ?? "";
                string devId = obj["DeviceID"]?.ToString()?.Trim() ?? "";

                problemMap.TryGetValue(devId, out int errCode);
                var known = KnownDriverCatalog.Match(hwId + " " + devId, mfg, name);

                // Keep all problem devices, all known-vendor devices, and core hardware classes (skip generic virtual noise)
                bool isGenericMicrosoftSystem = cls.Equals("System", StringComparison.OrdinalIgnoreCase)
                    && known is null
                    && errCode == 0
                    && (mfg.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) || mfg.Contains("Standard", StringComparison.OrdinalIgnoreCase));
                if (isGenericMicrosoftSystem) continue;

                if (errCode == 0 && known is null && !InterestingClasses.Contains(cls))
                    continue;

                string dedupeKey = $"{name}|{ver}|{cls}";
                if (!seen.Add(dedupeKey)) continue;

                var (dateStr, ageDays) = ParseWmiDriverDate(rawDate);
                results.Add(new InstalledDriverInfo(
                    name, mfg, cls, ver, dateStr, ageDays, inf,
                    string.IsNullOrEmpty(hwId) ? devId : hwId,
                    errCode, known));
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("DriverUpdater: Win32_PnPSignedDriver scan failed", ex);
        }

        return results
            .OrderByDescending(d => d.HasProblem)
            .ThenByDescending(d => d.KnownVendor is not null)
            .ThenByDescending(d => d.IsAging)
            .ThenBy(d => d.DeviceClass, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Queries Windows Update Agent for real available Microsoft-signed driver updates.</summary>
    public async Task<IReadOnlyList<PendingDriverUpdate>> ScanWindowsUpdateDriversAsync(
        Action<string>? onLog = null, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Array.Empty<PendingDriverUpdate>();

        onLog?.Invoke("Querying Microsoft Windows Update for driver updates...");
        const string ps =
            "$ErrorActionPreference='Stop'; " +
            "$s = New-Object -ComObject Microsoft.Update.Session; " +
            "$q = $s.CreateUpdateSearcher(); " +
            "$r = $q.Search(\"IsInstalled=0 and Type='Driver' and IsHidden=0\"); " +
            "$items = @(); " +
            "foreach ($u in $r.Updates) { " +
            "  $items += [pscustomobject]@{ " +
            "    Title = [string]$u.Title; " +
            "    DriverModel = [string]$u.DriverModel; " +
            "    Manufacturer = [string]$u.DriverManufacturer; " +
            "    DriverClass = [string]$u.DriverClass; " +
            "    DriverDate = if ($u.DriverVerDate) { $u.DriverVerDate.ToString('yyyy-MM-dd') } else { '' }; " +
            "    SizeMb = [math]::Round(($u.MaxDownloadSize / 1MB), 1); " +
            "    UpdateId = [string]$u.Identity.UpdateID " +
            "  } " +
            "}; " +
            "if ($items.Count -eq 0) { '[]' } else { ConvertTo-Json -InputObject @($items) -Compress -Depth 3 }";

        var (ok, stdout, stderr) = await RunPowerShellAsync(ps, ct);
        if (!ok)
        {
            onLog?.Invoke($"Windows Update query warning: {stderr.Trim()}");
            return Array.Empty<PendingDriverUpdate>();
        }

        var parsed = ParseWindowsUpdateJson(stdout);
        onLog?.Invoke(parsed.Count == 0
            ? "Windows Update: all Microsoft-catalog drivers are up to date."
            : $"Windows Update: found {parsed.Count} available driver update(s).");
        return parsed;
    }

    /// <summary>
    /// Downloads and installs all available Windows Update drivers via Microsoft.Update.Session,
    /// then runs pnputil /scan-devices to bind any waiting Plug-and-Play hardware.
    /// </summary>
    public async Task<DriverUpdateRunResult> UpdateAllDriversAsync(
        Action<string>? onLog = null, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return new DriverUpdateRunResult(0, 0, false, "Driver updates are only supported on Windows.");

        onLog?.Invoke("Checking Microsoft Windows Update for pending driver updates...");
        const string ps =
            "$ErrorActionPreference='Stop'; " +
            "$s = New-Object -ComObject Microsoft.Update.Session; " +
            "$q = $s.CreateUpdateSearcher(); " +
            "$r = $q.Search(\"IsInstalled=0 and Type='Driver' and IsHidden=0\"); " +
            "if ($r.Updates.Count -eq 0) { " +
            "  Write-Output 'RESULT_JSON:{\"installed\":0,\"failed\":0,\"reboot\":false}'; exit 0 " +
            "} " +
            "$toInstall = New-Object -ComObject Microsoft.Update.UpdateColl; " +
            "foreach ($u in $r.Updates) { " +
            "  if (-not $u.EulaAccepted) { $u.AcceptEula() } " +
            "  [void]$toInstall.Add($u); " +
            "  Write-Output ('Found: ' + $u.Title) " +
            "} " +
            "Write-Output ('Downloading ' + $toInstall.Count + ' driver update(s)...'); " +
            "$dl = $s.CreateUpdateDownloader(); $dl.Updates = $toInstall; [void]$dl.Download(); " +
            "Write-Output 'Installing downloaded driver update(s)...'; " +
            "$inst = $s.CreateUpdateInstaller(); $inst.Updates = $toInstall; $res = $inst.Install(); " +
            "$okCount = 0; $failCount = 0; " +
            "for ($i = 0; $i -lt $toInstall.Count; $i++) { " +
            "  $ur = $res.GetUpdateResult($i); " +
            "  if ($ur.ResultCode -eq 2) { $okCount++; Write-Output ('Installed: ' + $toInstall.Item($i).Title) } " +
            "  else { $failCount++; Write-Output ('Failed (' + $ur.ResultCode + '): ' + $toInstall.Item($i).Title) } " +
            "} " +
            "$out = @{ installed = $okCount; failed = $failCount; reboot = [bool]$res.RebootRequired } | ConvertTo-Json -Compress; " +
            "Write-Output ('RESULT_JSON:' + $out)";

        int installed = 0;
        int failed = 0;
        bool reboot = false;

        var (ok, stdout, stderr) = await RunPowerShellAsync(ps, ct, line =>
        {
            if (line.StartsWith("RESULT_JSON:", StringComparison.Ordinal))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line["RESULT_JSON:".Length..]);
                    installed = doc.RootElement.TryGetProperty("installed", out var i) ? i.GetInt32() : 0;
                    failed = doc.RootElement.TryGetProperty("failed", out var f) ? f.GetInt32() : 0;
                    reboot = doc.RootElement.TryGetProperty("reboot", out var r) && r.GetBoolean();
                }
                catch { }
            }
            else if (!string.IsNullOrWhiteSpace(line))
            {
                onLog?.Invoke(line);
            }
        });

        // Always trigger a PnP hardware scan so newly staged or missing devices bind cleanly
        onLog?.Invoke("Scanning Plug-and-Play hardware (pnputil /scan-devices)...");
        await RunProcessLinesAsync("pnputil.exe", "/scan-devices", onLog, ct);

        if (!ok && installed == 0)
        {
            string err = string.IsNullOrWhiteSpace(stderr) ? "Windows Update driver install failed (Administrator required)." : stderr.Trim();
            return new DriverUpdateRunResult(0, Math.Max(1, failed), reboot, err);
        }

        string summary = installed > 0
            ? $"Updated {installed} driver{(installed == 1 ? "" : "s")}" +
              (failed > 0 ? $" ({failed} skipped)" : "") +
              (reboot ? " — restart Windows to finish." : " — all up to date.")
            : "All Windows Update drivers are already up to date (PnP scan complete).";

        return new DriverUpdateRunResult(installed, failed, reboot, summary);
    }

    internal static IReadOnlyList<PendingDriverUpdate> ParseWindowsUpdateJson(string json)
    {
        var list = new List<PendingDriverUpdate>();
        if (string.IsNullOrWhiteSpace(json)) return list;

        int start = json.IndexOf('[');
        if (start < 0) start = json.IndexOf('{');
        if (start < 0) return list;

        try
        {
            using var doc = JsonDocument.Parse(json[start..]);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                    TryAddUpdate(el, list);
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                TryAddUpdate(doc.RootElement, list);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("DriverUpdater: failed to parse Windows Update JSON", ex);
        }

        return list;
    }

    private static void TryAddUpdate(JsonElement el, List<PendingDriverUpdate> list)
    {
        string title = el.TryGetProperty("Title", out var t) ? t.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(title)) return;
        list.Add(new PendingDriverUpdate(
            Title: title,
            DriverModel: el.TryGetProperty("DriverModel", out var m) ? m.GetString() ?? "" : "",
            Manufacturer: el.TryGetProperty("Manufacturer", out var mf) ? mf.GetString() ?? "" : "",
            DriverClass: el.TryGetProperty("DriverClass", out var c) ? c.GetString() ?? "" : "",
            DriverDate: el.TryGetProperty("DriverDate", out var d) ? d.GetString() ?? "" : "",
            SizeMb: el.TryGetProperty("SizeMb", out var s) && s.TryGetDouble(out var mb) ? mb : 0,
            UpdateId: el.TryGetProperty("UpdateId", out var id) ? id.GetString() ?? "" : ""));
    }

    internal static (string Formatted, int? AgeDays) ParseWmiDriverDate(string? wmiDate)
    {
        if (string.IsNullOrWhiteSpace(wmiDate) || wmiDate.Length < 8)
            return ("—", null);

        if (int.TryParse(wmiDate[..4], out int y)
            && int.TryParse(wmiDate.Substring(4, 2), out int m)
            && int.TryParse(wmiDate.Substring(6, 2), out int d))
        {
            try
            {
                var dt = new DateTime(y, m, d);
                int age = Math.Max(0, (int)(DateTime.Today - dt).TotalDays);
                return (dt.ToString("yyyy-MM-dd"), age);
            }
            catch { }
        }
        return ("—", null);
    }

    private static async Task<(bool Ok, string Stdout, string Stderr)> RunPowerShellAsync(
        string script, CancellationToken ct, Action<string>? onLine = null)
    {
        var stdout = new List<string>();
        var stderr = new List<string>();
        try
        {
            string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                }
            };
            p.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                stdout.Add(e.Data);
                onLine?.Invoke(e.Data);
            };
            p.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                stderr.Add(e.Data);
            };
            if (!p.Start()) return (false, "", "Failed to start powershell.exe");
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            await p.WaitForExitAsync(ct);
            return (p.ExitCode == 0, string.Join('\n', stdout), string.Join('\n', stderr));
        }
        catch (OperationCanceledException)
        {
            return (false, "", "Cancelled");
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }

    private static async Task RunProcessLinesAsync(string exe, string args, Action<string>? onLog, CancellationToken ct)
    {
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo(exe, args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                }
            };
            p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) onLog?.Invoke("  " + e.Data); };
            p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) onLog?.Invoke("  " + e.Data); };
            if (!p.Start()) return;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            await p.WaitForExitAsync(ct);
        }
        catch { }
    }
}
