using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

public sealed record AdapterIpConfig(
    string Name,
    string Description,
    string InterfaceType,
    bool IsUp,
    bool IsDhcp,
    string IpAddress,
    string SubnetMask,
    string Gateway,
    string DnsServers,
    string MacAddress)
{
    public string DisplayTitle => $"{Name} ({(IsUp ? "Connected" : "Disconnected")}) — {(string.IsNullOrWhiteSpace(IpAddress) ? "No IP" : IpAddress)}";
}

public sealed record LanDeviceItem(
    string IpAddress,
    string Hostname,
    string MacAddress,
    string Vendor,
    long PingMs,
    string OpenRiskPorts,
    int SecurityScore,
    string SecurityGrade,
    string SecurityColor,
    string SecurityNote);

public sealed record WifiNetworkItem(
    string Ssid,
    string Bssid,
    int SignalPercent,
    string Authentication,
    string Encryption,
    string Channel,
    int SecurityScore,
    string SecurityGrade,
    string SecurityColor,
    string Advice);

public sealed record BluetoothDeviceItem(
    string Name,
    string Status,
    string DeviceClass,
    int SecurityScore,
    string SecurityGrade,
    string SecurityColor,
    string Advice);

public sealed record NetworkAdvisorSummary(
    int OverallScore,
    string OverallGrade,
    string OverallColor,
    string HeadlineAdvice,
    IReadOnlyList<LanDeviceItem> LanDevices,
    IReadOnlyList<WifiNetworkItem> WifiNetworks,
    IReadOnlyList<BluetoothDeviceItem> BluetoothDevices);

/// <summary>
/// IONITY Network Advisor — Easy IP / DHCP / DNS Changer, LAN Device &amp; Port Scanner,
/// Wi-Fi BSSID Security Rater, Bluetooth Device Scanner, and Network Security Rating Engine.
/// </summary>
public sealed class NetworkAdvisorService
{
    private static readonly (int Port, string Label, int Penalty)[] RiskyPorts =
    {
        (23, "Telnet(23)", 35),
        (21, "FTP(21)", 22),
        (445, "SMB(445)", 18),
        (3389, "RDP(3389)", 20),
        (5900, "VNC(5900)", 25),
        (80, "HTTP(80)", 5),
        (22, "SSH(22)", 4),
        (443, "HTTPS(443)", 0)
    };

    private static readonly Dictionary<string, string> OuiVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["00-1A-2B"] = "Ayecom", ["3C-5A-B4"] = "Google", ["DC-A6-32"] = "Raspberry Pi",
        ["B8-27-EB"] = "Raspberry Pi", ["F0-18-98"] = "Apple", ["A4-83-E7"] = "Apple",
        ["AC-BC-32"] = "Apple", ["28-CF-E9"] = "Apple", ["00-1B-63"] = "Apple",
        ["00-50-56"] = "VMware", ["00-0C-29"] = "VMware", ["00-15-5D"] = "Microsoft Hyper-V",
        ["08-00-27"] = "VirtualBox", ["D8-BB-C1"] = "Micro-Star (MSI)", ["04-D9-F5"] = "ASUS",
        ["2C-FD-A1"] = "ASUS", ["70-85-C2"] = "ASRock", ["18-C0-4D"] = "Gigabyte",
        ["B4-2E-99"] = "Gigabyte", ["E0-D5-5E"] = "Gigabyte", ["00-E0-4C"] = "Realtek",
        ["74-DA-38"] = "Edimax", ["50-C7-BF"] = "TP-Link", ["B0-BE-76"] = "TP-Link",
        ["C0-25-E9"] = "TP-Link", ["14-CC-20"] = "TP-Link", ["20-4E-7F"] = "Netgear",
        ["A0-40-A0"] = "Netgear", ["00-14-BF"] = "Linksys", ["78-8A-20"] = "Ubiquiti",
        ["FC-EC-DA"] = "Ubiquiti", ["E4-5F-01"] = "Raspberry Pi", ["30-AE-A4"] = "Espressif IoT",
        ["24-0A-C4"] = "Espressif IoT", ["84-F3-EB"] = "Espressif IoT", ["44-65-0D"] = "Amazon",
        ["F4-F5-D8"] = "Google Nest", ["00-17-88"] = "Philips Hue", ["D4-6E-0E"] = "TP-Link",
        ["B8-AE-ED"] = "Intel", ["34-13-E8"] = "Intel", ["A4-4C-C8"] = "Dell",
        ["F8-B1-56"] = "Dell", ["3C-D9-2B"] = "HP", ["00-25-B3"] = "HP",
        ["98-FA-9B"] = "Lenovo", ["54-E1-AD"] = "Lenovo", ["D0-50-99"] = "ASRock"
    };

    // ── Easy IP & DNS Changer ────────────────────────────────────────────────

    public IReadOnlyList<AdapterIpConfig> GetAdapters()
    {
        var list = new List<AdapterIpConfig>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                var props = nic.GetIPProperties();
                var ipv4 = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                var gw = props.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
                var dns = props.DnsAddresses.Where(d => d.AddressFamily == AddressFamily.InterNetwork).Select(d => d.ToString()).ToList();

                bool dhcp = true;
                try { if (OperatingSystem.IsWindows()) dhcp = props.GetIPv4Properties()?.IsDhcpEnabled ?? true; } catch { }

                var macBytes = nic.GetPhysicalAddress().GetAddressBytes();
                var mac = macBytes.Length == 6 ? string.Join("-", macBytes.Select(b => b.ToString("X2"))) : "—";

                list.Add(new AdapterIpConfig(
                    nic.Name,
                    nic.Description,
                    nic.NetworkInterfaceType.ToString(),
                    nic.OperationalStatus == OperationalStatus.Up,
                    dhcp,
                    ipv4?.Address.ToString() ?? "",
                    ipv4?.IPv4Mask?.ToString() ?? "255.255.255.0",
                    gw?.Address.ToString() ?? "",
                    string.Join(", ", dns),
                    mac));
            }
        }
        catch { }
        return list.OrderByDescending(a => a.IsUp).ThenBy(a => a.Name).ToList();
    }

    public async Task<(bool Succeeded, string Message)> ApplyDhcpAsync(string adapterName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(adapterName))
            return (false, "Select a network adapter first.");

        var escaped = adapterName.Replace("\"", "");
        var (e1, _, err1) = await RunProcessAsync("netsh.exe", $"interface ipv4 set address name=\"{escaped}\" source=dhcp", ct);
        var (e2, _, err2) = await RunProcessAsync("netsh.exe", $"interface ipv4 set dnsservers name=\"{escaped}\" source=dhcp", ct);
        if (e1 == 0 && e2 == 0)
            return (true, $"Switched '{adapterName}' to Automatic DHCP (IP + DNS).");
        return (false, $"DHCP update requires Administrator privileges: {(string.IsNullOrWhiteSpace(err1) ? err2 : err1).Trim()}");
    }

    public async Task<(bool Succeeded, string Message)> ApplyStaticIpAsync(
        string adapterName,
        string ipAddress,
        string subnetMask,
        string gateway,
        string primaryDns,
        string? secondaryDns = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(adapterName))
            return (false, "Select a network adapter first.");
        if (!IsValidIpv4(ipAddress))
            return (false, $"Invalid IPv4 address: '{ipAddress}'");
        if (!IsValidIpv4(subnetMask))
            return (false, $"Invalid subnet mask: '{subnetMask}'");
        if (!string.IsNullOrWhiteSpace(gateway) && !IsValidIpv4(gateway))
            return (false, $"Invalid default gateway: '{gateway}'");

        var escaped = adapterName.Replace("\"", "");
        string gwPart = string.IsNullOrWhiteSpace(gateway) ? "" : $" gateway={gateway.Trim()}";
        var (e1, stdout, err1) = await RunProcessAsync(
            "netsh.exe",
            $"interface ipv4 set address name=\"{escaped}\" static {ipAddress.Trim()} {subnetMask.Trim()}{gwPart}",
            ct);

        if (e1 != 0)
            return (false, $"Static IP failed (run as Administrator): {(string.IsNullOrWhiteSpace(err1) ? stdout : err1).Trim()}");

        if (IsValidIpv4(primaryDns))
            await ApplyDnsAsync(adapterName, primaryDns, secondaryDns, ct);

        return (true, $"Applied Static IP {ipAddress.Trim()} / {subnetMask.Trim()} on '{adapterName}'.");
    }

    public async Task<(bool Succeeded, string Message)> ApplyDnsAsync(
        string adapterName,
        string primaryDns,
        string? secondaryDns = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(adapterName))
            return (false, "Select a network adapter first.");
        if (!IsValidIpv4(primaryDns))
            return (false, $"Invalid Primary DNS IPv4: '{primaryDns}'");

        var escaped = adapterName.Replace("\"", "");
        var (e1, stdout, err1) = await RunProcessAsync(
            "netsh.exe",
            $"interface ipv4 set dnsservers name=\"{escaped}\" static {primaryDns.Trim()} primary validate=no",
            ct);
        if (e1 != 0)
            return (false, $"DNS update failed (run as Administrator): {(string.IsNullOrWhiteSpace(err1) ? stdout : err1).Trim()}");

        if (IsValidIpv4(secondaryDns))
        {
            await RunProcessAsync(
                "netsh.exe",
                $"interface ipv4 add dnsservers name=\"{escaped}\" {secondaryDns!.Trim()} index=2 validate=no",
                ct);
        }

        await RunProcessAsync("ipconfig.exe", "/flushdns", ct);
        return (true, $"DNS updated on '{adapterName}' → {primaryDns.Trim()}{(IsValidIpv4(secondaryDns) ? " / " + secondaryDns!.Trim() : "")}.");
    }

    // ── Full Network Advisor Scan (LAN + Wi-Fi + Bluetooth + Security Score) ─

    public async Task<NetworkAdvisorSummary> ScanAllAsync(IProgress<string>? status = null, CancellationToken ct = default)
    {
        status?.Report("Scanning LAN subnet, ARP devices, and risk ports...");
        var lanTask = ScanLanDevicesAsync(ct);

        status?.Report("Scanning nearby Wi-Fi networks & encryption strength...");
        var wifiTask = ScanWifiNetworksAsync(ct);

        status?.Report("Scanning Bluetooth devices & radio posture...");
        var btTask = ScanBluetoothDevicesAsync(ct);

        await Task.WhenAll(lanTask, wifiTask, btTask);

        var lan = await lanTask;
        var wifi = await wifiTask;
        var bt = await btTask;

        var (score, grade, color, advice) = ComputeOverallSecurityRating(lan, wifi, bt);
        status?.Report($"Scan complete — {lan.Count} LAN device(s), {wifi.Count} Wi-Fi network(s), {bt.Count} Bluetooth device(s). Rating: {grade}.");
        return new NetworkAdvisorSummary(score, grade, color, advice, lan, wifi, bt);
    }

    public async Task<IReadOnlyList<LanDeviceItem>> ScanLanDevicesAsync(CancellationToken ct = default)
    {
        var activeAdapter = GetAdapters().FirstOrDefault(a => a.IsUp && IsValidIpv4(a.IpAddress));
        var subnetPrefix = activeAdapter is not null ? GetClassCPrefix(activeAdapter.IpAddress) : null;

        var alivePings = new Dictionary<string, long>(StringComparer.Ordinal);

        if (subnetPrefix is not null)
        {
            using var sem = new SemaphoreSlim(48);
            var tasks = Enumerable.Range(1, 254).Select(async host =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    var ip = $"{subnetPrefix}.{host}";
                    using var ping = new Ping();
                    var reply = await ping.SendPingAsync(ip, 260);
                    if (reply.Status == IPStatus.Success)
                    {
                        lock (alivePings) alivePings[ip] = reply.RoundtripTime;
                    }
                }
                catch { }
                finally { sem.Release(); }
            });
            await Task.WhenAll(tasks);
        }

        // Merge with ARP cache so silent firewalled LAN devices also appear
        var arpMap = await ReadArpTableAsync(ct);
        var allIps = alivePings.Keys.Union(arpMap.Keys).Distinct()
            .Where(ip => subnetPrefix is null || ip.StartsWith(subnetPrefix + ".", StringComparison.Ordinal))
            .OrderBy(ip => LastOctet(ip))
            .Take(64)
            .ToList();

        var results = new List<LanDeviceItem>();
        using var inspectSem = new SemaphoreSlim(16);
        var inspectTasks = allIps.Select(async ip =>
        {
            await inspectSem.WaitAsync(ct);
            try
            {
                string mac = arpMap.TryGetValue(ip, out var m) ? m : "—";
                string vendor = LookupMacVendor(mac);
                string host = await ResolveHostNameAsync(ip);
                long ms = alivePings.TryGetValue(ip, out var rtt) ? rtt : -1;

                var openPorts = new List<string>();
                int penalty = 0;
                foreach (var (port, label, pen) in RiskyPorts)
                {
                    if (await IsPortOpenAsync(ip, port, 160, ct))
                    {
                        openPorts.Add(label);
                        penalty += pen;
                    }
                }

                int devScore = Math.Clamp(100 - penalty, 10, 100);
                var (grade, color) = ScoreToGrade(devScore);
                string note = openPorts.Count == 0
                    ? "No exposed risky ports detected"
                    : penalty >= 25 ? $"Exposed risky service(s): {string.Join(", ", openPorts)}"
                    : $"Open service(s): {string.Join(", ", openPorts)}";

                lock (results)
                {
                    results.Add(new LanDeviceItem(
                        ip, host, mac, vendor, ms,
                        openPorts.Count == 0 ? "Clean" : string.Join(", ", openPorts),
                        devScore, grade, color, note));
                }
            }
            finally { inspectSem.Release(); }
        });

        await Task.WhenAll(inspectTasks);
        return results.OrderBy(r => LastOctet(r.IpAddress)).ToList();
    }

    public async Task<IReadOnlyList<WifiNetworkItem>> ScanWifiNetworksAsync(CancellationToken ct = default)
    {
        var (exit, stdout, _) = await RunProcessAsync("netsh.exe", "wlan show networks mode=bssid", ct);
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout))
            return Array.Empty<WifiNetworkItem>();

        return ParseNetshWifiOutput(stdout);
    }

    public static IReadOnlyList<WifiNetworkItem> ParseNetshWifiOutput(string output)
    {
        var list = new List<WifiNetworkItem>();
        string ssid = "", auth = "Unknown", enc = "Unknown", bssid = "—", channel = "—";
        int signal = 0;

        void FlushCurrent()
        {
            if (string.IsNullOrWhiteSpace(ssid) && bssid == "—") return;
            var (score, grade, color, advice) = RateWifiSecurity(auth, enc);
            list.Add(new WifiNetworkItem(
                string.IsNullOrWhiteSpace(ssid) ? "(Hidden SSID)" : ssid,
                bssid, signal, auth, enc, channel, score, grade, color, advice));
            bssid = "—";
            signal = 0;
            channel = "—";
        }

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (Regex.IsMatch(line, @"^SSID\s+\d+\s*:"))
            {
                if (bssid != "—") FlushCurrent();
                ssid = AfterColon(line);
                auth = "Unknown";
                enc = "Unknown";
            }
            else if (line.StartsWith("Authentication", StringComparison.OrdinalIgnoreCase))
                auth = AfterColon(line);
            else if (line.StartsWith("Encryption", StringComparison.OrdinalIgnoreCase))
                enc = AfterColon(line);
            else if (Regex.IsMatch(line, @"^BSSID\s+\d+\s*:"))
            {
                if (bssid != "—") FlushCurrent();
                bssid = AfterColon(line);
            }
            else if (line.StartsWith("Signal", StringComparison.OrdinalIgnoreCase))
            {
                var pct = AfterColon(line).Replace("%", "").Trim();
                int.TryParse(pct, out signal);
            }
            else if (line.StartsWith("Channel", StringComparison.OrdinalIgnoreCase))
                channel = AfterColon(line);
        }
        if (bssid != "—") FlushCurrent();

        return list
            .GroupBy(w => w.Ssid, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.SignalPercent).First())
            .OrderByDescending(w => w.SignalPercent)
            .ToList();
    }

    public async Task<IReadOnlyList<BluetoothDeviceItem>> ScanBluetoothDevicesAsync(CancellationToken ct = default)
    {
        const string ps = """
            $bt = Get-PnpDevice -Class Bluetooth -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -notmatch 'Enumerator|Protocol|RFCOMM|Service' } | Select-Object -First 25
            $res = foreach ($d in $bt) {
                [PSCustomObject]@{
                    Name = [string]$d.FriendlyName
                    Status = [string]$d.Status
                    Present = [bool]$d.Present
                }
            }
            @($res) | ConvertTo-Json -Compress
            """;

        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct);
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout))
            return Array.Empty<BluetoothDeviceItem>();

        var list = new List<BluetoothDeviceItem>();
        try
        {
            using var doc = JsonDocument.Parse(stdout.Trim());
            var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : doc.RootElement.ValueKind == JsonValueKind.Object ? new List<JsonElement> { doc.RootElement } : new List<JsonElement>();

            foreach (var el in arr)
            {
                string name = el.TryGetProperty("Name", out var n) ? n.GetString() ?? "Bluetooth Device" : "Bluetooth Device";
                string status = el.TryGetProperty("Status", out var s) ? s.GetString() ?? "Unknown" : "Unknown";
                bool present = el.TryGetProperty("Present", out var p) && p.GetBoolean();

                bool isAdapter = name.Contains("Adapter", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Radio", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Intel", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Realtek", StringComparison.OrdinalIgnoreCase);

                int score = !present ? 90 : isAdapter ? 88 : 82;
                var (grade, color) = ScoreToGrade(score);
                string advice = !present
                    ? "Paired (currently offline) — low passive exposure"
                    : isAdapter
                        ? "Host Bluetooth radio active — turn off Bluetooth discoverability when unused"
                        : "Active paired peripheral — remove unrecognized Bluetooth pairings";

                list.Add(new BluetoothDeviceItem(
                    name,
                    present ? $"Active ({status})" : "Paired (Offline)",
                    isAdapter ? "Host Radio" : "Peripheral",
                    score, grade, color, advice));
            }
        }
        catch { }

        return list;
    }

    // ── Security Rating Engine ───────────────────────────────────────────────

    public static (int Score, string Grade, string Color, string Advice) RateWifiSecurity(string authentication, string encryption)
    {
        var a = (authentication ?? "").ToUpperInvariant();
        var e = (encryption ?? "").ToUpperInvariant();

        if (a.Contains("OPEN") || e.Contains("NONE"))
            return (20, "F UNSECURED", "#F87171", "Open unencrypted Wi-Fi! Avoid banking/logins or use VPN.");
        if (a.Contains("WEP") || e.Contains("WEP"))
            return (25, "F BROKEN (WEP)", "#F87171", "WEP is trivially crackable — upgrade router to WPA2/WPA3.");
        if (a.Contains("WPA3"))
            return (98, "A+ WPA3", "#34D399", "Modern WPA3-SAE encryption — strongest wireless protection.");
        if (a.Contains("WPA2") && (e.Contains("CCMP") || e.Contains("AES") || e.Contains("GCMP")))
            return (90, "A WPA2-AES", "#34D399", "Strong WPA2-AES security.");
        if (a.Contains("WPA") || e.Contains("TKIP"))
            return (55, "D LEGACY TKIP", "#FBBF24", "Legacy WPA/TKIP is weak — switch router to WPA2-AES or WPA3.");
        return (75, "B STANDARD", "#38BDF8", "Standard wireless security detected.");
    }

    public static (int Score, string Grade, string Color, string Advice) ComputeOverallSecurityRating(
        IReadOnlyList<LanDeviceItem> lan,
        IReadOnlyList<WifiNetworkItem> wifi,
        IReadOnlyList<BluetoothDeviceItem> bt)
    {
        int score = 95;
        var findings = new List<string>();

        int riskyLan = lan.Count(d => d.SecurityScore < 70);
        if (riskyLan > 0)
        {
            score -= Math.Min(30, riskyLan * 12);
            findings.Add($"{riskyLan} LAN device(s) expose high-risk ports (RDP/SMB/Telnet/VNC)");
        }

        int weakWifi = wifi.Count(w => w.SecurityScore < 50);
        if (weakWifi > 0)
        {
            score -= Math.Min(15, weakWifi * 5);
            findings.Add($"{weakWifi} nearby Open/WEP Wi-Fi network(s) detected");
        }

        int activeBt = bt.Count(b => b.Status.StartsWith("Active", StringComparison.OrdinalIgnoreCase));
        if (activeBt > 5)
        {
            score -= 5;
            findings.Add($"{activeBt} active Bluetooth devices");
        }

        score = Math.Clamp(score, 15, 100);
        var (grade, color) = ScoreToGrade(score);
        string advice = findings.Count == 0
            ? "Network posture looks strong — no critical exposed LAN ports or insecure active links detected."
            : string.Join(" · ", findings);
        return (score, grade, color, advice);
    }

    public static (string Grade, string Color) ScoreToGrade(int score) => score switch
    {
        >= 92 => ("A+", "#34D399"),
        >= 82 => ("A", "#34D399"),
        >= 72 => ("B", "#38BDF8"),
        >= 55 => ("C", "#FBBF24"),
        >= 40 => ("D", "#FB923C"),
        _ => ("F", "#F87171")
    };

    public static bool IsValidIpv4(string? ip)
        => !string.IsNullOrWhiteSpace(ip)
           && IPAddress.TryParse(ip.Trim(), out var parsed)
           && parsed.AddressFamily == AddressFamily.InterNetwork;

    public static string LookupMacVendor(string mac)
    {
        if (string.IsNullOrWhiteSpace(mac) || mac.Length < 8) return "Unknown Vendor";
        var prefix = mac.Replace(':', '-').ToUpperInvariant()[..8];
        return OuiVendors.TryGetValue(prefix, out var vendor) ? vendor : "Local Device";
    }

    private static async Task<Dictionary<string, string>> ReadArpTableAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var (exit, stdout, _) = await RunProcessAsync("arp.exe", "-a", ct);
        if (exit != 0) return map;

        var rx = new Regex(@"(\d+\.\d+\.\d+\.\d+)\s+([0-9a-fA-F]{2}(?:-[0-9a-fA-F]{2}){5})\s+dynamic", RegexOptions.IgnoreCase);
        foreach (Match m in rx.Matches(stdout))
            map[m.Groups[1].Value] = m.Groups[2].Value.ToUpperInvariant();
        return map;
    }

    private static async Task<string> ResolveHostNameAsync(string ip)
    {
        try
        {
            using var cts = new CancellationTokenSource(300);
            var entry = await Dns.GetHostEntryAsync(ip, cts.Token);
            return string.IsNullOrWhiteSpace(entry.HostName) ? ip : entry.HostName;
        }
        catch { return ip; }
    }

    private static async Task<bool> IsPortOpenAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await client.ConnectAsync(ip, port, cts.Token);
            return client.Connected;
        }
        catch { return false; }
    }

    private static string? GetClassCPrefix(string ip)
    {
        var parts = ip.Split('.');
        return parts.Length == 4 ? $"{parts[0]}.{parts[1]}.{parts[2]}" : null;
    }

    private static int LastOctet(string ip)
    {
        var parts = ip.Split('.');
        return parts.Length == 4 && int.TryParse(parts[3], out int n) ? n : 999;
    }

    private static string AfterColon(string line)
    {
        int i = line.IndexOf(':');
        return i >= 0 && i + 1 < line.Length ? line[(i + 1)..].Trim() : "";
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
