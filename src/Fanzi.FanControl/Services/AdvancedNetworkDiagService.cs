using Microsoft.Win32;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Fanzi.FanControl.Services;

public sealed record WifiSignalReport(
    bool Connected,
    string Ssid,
    string Bssid,
    string RadioType,
    int Channel,
    string Band,
    int SignalPercent,
    double SignalDbm,
    string ZoneRating,
    int OverlappingNeighbors,
    string CongestionGrade,
    string RouterAdvice,
    IReadOnlyList<WifiNeighborEntry> Neighbors);

public sealed record WifiNeighborEntry(
    string Ssid,
    string Bssid,
    int SignalPercent,
    double SignalDbm,
    int Channel,
    string RadioType,
    string Auth);

public sealed record TracerouteHop(
    int Hop,
    string Address,
    string Hostname,
    long RoundtripMs,
    string Status);

public sealed record DnsRecordResult(
    string Domain,
    string RecordType,
    string Value,
    int TtlSeconds);

public sealed record WhoisResult(
    string Target,
    string ServerUsed,
    string Registrar,
    string Organization,
    string CreatedDate,
    string ExpiryDate,
    string RawExcerpt);

public sealed record PortScanEntry(
    int Port,
    string Protocol,
    string State,
    string ServiceName,
    long LatencyMs);

public sealed record OutboundConnectionEntry(
    int Pid,
    string ProcessName,
    string Protocol,
    string LocalEndpoint,
    string RemoteIp,
    int RemotePort,
    string RemoteDomain,
    string State,
    string PayloadSummary);

public sealed record RssThreatItem(
    string Title,
    string Link,
    string Published,
    string Severity,
    string SourceFeed);

public sealed record ProxyDnsStatus(
    bool ProxyEnabled,
    string ProxyServer,
    bool SuspiciousProxyDetected,
    string CurrentDnsServers,
    string SecuritySummary);

/// <summary>
/// v6.0.0 Advanced Network Diagnostics, Wi-Fi Signal/dBm &amp; Dead-Zone Analyzer,
/// Multi-Hop Traceroute, Pure-C# RFC 1035 DNS Lookup, TCP/43 WHOIS, TCP+UDP Port Scanner,
/// Live Outbound App Connection Inspector + Wireshark .pcap Exporter, RSS Threat Scanner, and Proxy/DNS Security.
/// </summary>
public sealed class AdvancedNetworkDiagService
{
    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private static readonly ConcurrentDictionary<string, string> ReverseDnsCache = new();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FANZi-IO-nity/6.0.0 (Ionity Global)");
        return client;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 1. WI-FI SIGNAL (dBm), CHANNEL CONGESTION & DEAD-ZONE ANALYZER
    // ══════════════════════════════════════════════════════════════════════════

    public static double SignalPercentToDbm(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        return Math.Round((clamped / 2.0) - 100.0, 1);
    }

    public static (string ZoneRating, string CongestionGrade, string Advice) EvaluateSignalZone(double dbm, int overlappingChannels)
    {
        string zone = dbm >= -55 ? "Optimal Studio Signal"
            : dbm >= -65 ? "Strong Signal"
            : dbm >= -74 ? "Moderate / Fringe Zone"
            : "Dead-Zone Risk (Weak)";

        string congestion = overlappingChannels <= 2 ? "Low"
            : overlappingChannels <= 5 ? "Moderate"
            : "High";

        var sb = new StringBuilder();
        if (dbm < -72)
            sb.Append("Dead-zone detected: elevate router above obstacles, switch to 2.4 GHz for range or add a wired AP/mesh node. ");
        else if (dbm < -62)
            sb.Append("Acceptable signal, though walls/appliances attenuate throughput; angle router antennas vertically. ");
        else
            sb.Append("Excellent RF placement with minimal attenuation. ");

        if (overlappingChannels >= 5)
            sb.Append($"High channel congestion ({overlappingChannels} overlapping BSSIDs): move router to a cleaner 5 GHz/6 GHz DFS channel or non-overlapping 2.4 GHz ch 1/6/11.");
        else if (overlappingChannels >= 3)
            sb.Append($"Moderate neighbor overlap ({overlappingChannels} BSSIDs): prefer 5 GHz 80 MHz channel for lower jitter.");
        else
            sb.Append("Channel spectrum is clean.");

        return (zone, congestion, sb.ToString());
    }

    public async Task<WifiSignalReport> AnalyzeWifiSignalAsync(CancellationToken ct = default)
    {
        string ifaceText = await RunCommandCaptureAsync("netsh", "wlan show interfaces", 4500, ct);
        string bssidText = await RunCommandCaptureAsync("netsh", "wlan show networks mode=bssid", 4500, ct);

        string ssid = ExtractField(ifaceText, @"^\s*SSID\s*:\s*(.+)$");
        string bssid = ExtractField(ifaceText, @"^\s*(?:AP\s+)?BSSID\s*:\s*(.+)$");
        string radio = ExtractField(ifaceText, @"^\s*Radio type\s*:\s*(.+)$");
        string band = ExtractField(ifaceText, @"^\s*Band\s*:\s*(.+)$");
        int channel = int.TryParse(ExtractField(ifaceText, @"^\s*Channel\s*:\s*(\d+)"), out int ch) ? ch : 0;
        int signalPct = int.TryParse(ExtractField(ifaceText, @"^\s*Signal\s*:\s*(\d+)%"), out int pct) ? pct : 0;
        bool connected = !string.IsNullOrWhiteSpace(ssid) && signalPct > 0;

        if (string.IsNullOrWhiteSpace(band))
            band = channel == 0 ? "Ethernet / N/A" : channel <= 14 ? "2.4 GHz" : channel <= 177 ? "5 GHz" : "6 GHz";

        var neighbors = ParseWifiNeighbors(bssidText);
        int overlapping = channel == 0
            ? neighbors.Count
            : neighbors.Count(n => n.Channel == channel || (channel <= 14 && n.Channel <= 14 && Math.Abs(n.Channel - channel) <= 2));

        double dbm = connected ? SignalPercentToDbm(signalPct) : -100.0;
        var (zone, congestion, advice) = connected
            ? EvaluateSignalZone(dbm, Math.Max(0, overlapping - 1))
            : ("Wired LAN / No Wi-Fi Link", neighbors.Count > 4 ? "Moderate" : "Low",
               "Active adapter is Wired Ethernet or Wi-Fi radio is off. Nearby Wi-Fi spectrum still scanned below.");

        return new WifiSignalReport(
            Connected: connected,
            Ssid: connected ? ssid : "(Not connected to Wi-Fi)",
            Bssid: string.IsNullOrWhiteSpace(bssid) ? "—" : bssid,
            RadioType: string.IsNullOrWhiteSpace(radio) ? "—" : radio,
            Channel: channel,
            Band: band,
            SignalPercent: signalPct,
            SignalDbm: dbm,
            ZoneRating: zone,
            OverlappingNeighbors: Math.Max(0, connected ? overlapping - 1 : overlapping),
            CongestionGrade: congestion,
            RouterAdvice: advice,
            Neighbors: neighbors);
    }

    internal static List<WifiNeighborEntry> ParseWifiNeighbors(string raw)
    {
        var list = new List<WifiNeighborEntry>();
        if (string.IsNullOrWhiteSpace(raw)) return list;

        string currentSsid = "(Hidden)";
        string currentAuth = "Unknown";
        string currentBssid = "";
        int currentSignal = 0;
        int currentChannel = 0;
        string currentRadio = "";

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(currentBssid))
            {
                list.Add(new WifiNeighborEntry(
                    currentSsid, currentBssid, currentSignal, SignalPercentToDbm(currentSignal),
                    currentChannel, string.IsNullOrWhiteSpace(currentRadio) ? "802.11" : currentRadio, currentAuth));
                currentBssid = "";
                currentSignal = 0;
                currentChannel = 0;
                currentRadio = "";
            }
        }

        foreach (var rawLine in raw.Split('\n'))
        {
            string line = rawLine.Trim();
            if (Regex.IsMatch(line, @"^SSID\s+\d+\s*:"))
            {
                Flush();
                string s = line[(line.IndexOf(':') + 1)..].Trim();
                currentSsid = string.IsNullOrWhiteSpace(s) ? "(Hidden SSID)" : s;
            }
            else if (line.StartsWith("Authentication", StringComparison.OrdinalIgnoreCase))
            {
                currentAuth = AfterColon(line);
            }
            else if (Regex.IsMatch(line, @"^BSSID\s+\d+\s*:"))
            {
                Flush();
                currentBssid = AfterColon(line);
            }
            else if (line.StartsWith("Signal", StringComparison.OrdinalIgnoreCase))
            {
                var m = Regex.Match(line, @"(\d+)%");
                if (m.Success) int.TryParse(m.Groups[1].Value, out currentSignal);
            }
            else if (line.StartsWith("Channel", StringComparison.OrdinalIgnoreCase))
            {
                var m = Regex.Match(line, @"(\d+)");
                if (m.Success) int.TryParse(m.Groups[1].Value, out currentChannel);
            }
            else if (line.StartsWith("Radio type", StringComparison.OrdinalIgnoreCase))
            {
                currentRadio = AfterColon(line);
            }
        }
        Flush();
        return list.OrderByDescending(x => x.SignalPercent).Take(32).ToList();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 2. MULTI-HOP TRACEROUTE
    // ══════════════════════════════════════════════════════════════════════════

    public async Task<IReadOnlyList<TracerouteHop>> RunTracerouteAsync(string host, int maxHops = 18, CancellationToken ct = default)
    {
        var hops = new List<TracerouteHop>();
        string target = string.IsNullOrWhiteSpace(host) ? "8.8.8.8" : host.Trim();
        byte[] payload = Encoding.ASCII.GetBytes("FANZI-IONITY-TRACE-60");
        using var ping = new Ping();

        for (int ttl = 1; ttl <= Math.Clamp(maxHops, 1, 30); ttl++)
        {
            ct.ThrowIfCancellationRequested();
            var opts = new PingOptions(ttl, true);
            var sw = Stopwatch.StartNew();
            try
            {
                var reply = await ping.SendPingAsync(target, 750, payload, opts);
                sw.Stop();
                string addr = reply.Address?.ToString() ?? "*";
                string rdns = addr == "*" ? "Request timed out" : await ResolveHostFastAsync(addr);
                long ms = reply.Status is IPStatus.Success or IPStatus.TtlExpired
                    ? Math.Max(1, reply.RoundtripTime > 0 ? reply.RoundtripTime : sw.ElapsedMilliseconds)
                    : 0;
                hops.Add(new TracerouteHop(ttl, addr, rdns, ms, reply.Status.ToString()));
                if (reply.Status == IPStatus.Success)
                    break;
            }
            catch (Exception ex)
            {
                hops.Add(new TracerouteHop(ttl, "*", ex.Message, 0, "Error"));
                break;
            }
        }
        return hops;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 3. RFC 1035 PURE-C# DNS RECORDS (A, AAAA, MX, TXT, NS, CNAME)
    // ══════════════════════════════════════════════════════════════════════════

    internal static byte[] BuildDnsQueryPacket(string domain, ushort qtype, ushort txId = 0x465A)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        // Header: 12 bytes
        WriteU16BE(bw, txId);
        WriteU16BE(bw, 0x0100); // Standard query, RD=1
        WriteU16BE(bw, 1);      // QDCOUNT = 1
        WriteU16BE(bw, 0);      // ANCOUNT
        WriteU16BE(bw, 0);      // NSCOUNT
        WriteU16BE(bw, 0);      // ARCOUNT

        foreach (string label in domain.Trim().TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            byte[] bytes = Encoding.ASCII.GetBytes(label);
            bw.Write((byte)Math.Min(63, bytes.Length));
            bw.Write(bytes, 0, Math.Min(63, bytes.Length));
        }
        bw.Write((byte)0);
        WriteU16BE(bw, qtype);
        WriteU16BE(bw, 1); // IN class
        return ms.ToArray();
    }

    public async Task<IReadOnlyList<DnsRecordResult>> QueryDnsRecordsAsync(string domain, string recordType = "ALL", CancellationToken ct = default)
    {
        string cleanDomain = (domain ?? "").Trim().Replace("https://", "").Replace("http://", "").Split('/')[0];
        if (string.IsNullOrWhiteSpace(cleanDomain)) cleanDomain = "ionity.co.za";

        var types = recordType.ToUpperInvariant() switch
        {
            "A" => new (string, ushort)[] { ("A", 1) },
            "AAAA" => new (string, ushort)[] { ("AAAA", 28) },
            "MX" => new (string, ushort)[] { ("MX", 15) },
            "TXT" => new (string, ushort)[] { ("TXT", 16) },
            "NS" => new (string, ushort)[] { ("NS", 2) },
            "CNAME" => new (string, ushort)[] { ("CNAME", 5) },
            _ => new (string, ushort)[] { ("A", 1), ("AAAA", 28), ("MX", 15), ("NS", 2), ("TXT", 16), ("CNAME", 5) }
        };

        var results = new List<DnsRecordResult>();
        foreach (var (name, code) in types)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var found = await SendSingleDnsQueryAsync(cleanDomain, code, name, "1.1.1.1", ct);
                results.AddRange(found);
            }
            catch
            {
                try
                {
                    var fallback = await SendSingleDnsQueryAsync(cleanDomain, code, name, "8.8.8.8", ct);
                    results.AddRange(fallback);
                }
                catch { }
            }
        }

        if (results.Count == 0)
        {
            // Fallback to OS resolver for A/AAAA
            try
            {
                var addrs = await Dns.GetHostAddressesAsync(cleanDomain, ct);
                foreach (var ip in addrs)
                    results.Add(new DnsRecordResult(cleanDomain, ip.AddressFamily == AddressFamily.InterNetworkV6 ? "AAAA" : "A", ip.ToString(), 300));
            }
            catch { }
        }
        return results;
    }

    private static async Task<List<DnsRecordResult>> SendSingleDnsQueryAsync(string domain, ushort qtype, string typeLabel, string resolverIp, CancellationToken ct)
    {
        var list = new List<DnsRecordResult>();
        ushort txId = (ushort)Random.Shared.Next(1, 65535);
        byte[] packet = BuildDnsQueryPacket(domain, qtype, txId);

        using var udp = new UdpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(2000);

        await udp.SendAsync(packet, packet.Length, resolverIp, 53);
        var resp = await udp.ReceiveAsync(timeoutCts.Token);
        byte[] buf = resp.Buffer;
        if (buf.Length < 12) return list;

        int qdCount = ReadU16BE(buf, 4);
        int anCount = ReadU16BE(buf, 6);
        int offset = 12;

        // Skip questions
        for (int i = 0; i < qdCount && offset < buf.Length; i++)
        {
            SkipDnsName(buf, ref offset);
            offset += 4;
        }

        // Parse answers
        for (int i = 0; i < anCount && offset + 10 <= buf.Length; i++)
        {
            string rrName = ReadDnsName(buf, ref offset);
            if (offset + 10 > buf.Length) break;
            ushort rrType = ReadU16BE(buf, offset);
            int ttl = (int)ReadU32BE(buf, offset + 4);
            ushort rdLen = ReadU16BE(buf, offset + 8);
            offset += 10;
            if (offset + rdLen > buf.Length) break;

            int rdStart = offset;
            string? val = rrType switch
            {
                1 when rdLen == 4 => new IPAddress(buf.AsSpan(rdStart, 4)).ToString(),
                28 when rdLen == 16 => new IPAddress(buf.AsSpan(rdStart, 16)).ToString(),
                2 or 5 => ReadDnsNameAt(buf, rdStart),
                15 when rdLen > 2 => $"prio={ReadU16BE(buf, rdStart)} {ReadDnsNameAt(buf, rdStart + 2)}",
                16 => ReadDnsTxt(buf, rdStart, rdLen),
                _ => null
            };
            offset += rdLen;

            if (!string.IsNullOrWhiteSpace(val))
            {
                string lbl = rrType switch
                {
                    1 => "A", 2 => "NS", 5 => "CNAME", 15 => "MX", 16 => "TXT", 28 => "AAAA", _ => typeLabel
                };
                list.Add(new DnsRecordResult(string.IsNullOrWhiteSpace(rrName) ? domain : rrName, lbl, val, ttl));
            }
        }
        return list;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 4. WHOIS LOOKUP (TCP PORT 43) & TCP/UDP PORT SCANNER
    // ══════════════════════════════════════════════════════════════════════════

    public async Task<WhoisResult> QueryWhoisAsync(string target, CancellationToken ct = default)
    {
        string clean = (target ?? "").Trim().Replace("https://", "").Replace("http://", "").Split('/')[0];
        if (string.IsNullOrWhiteSpace(clean)) clean = "ionity.co.za";

        string server = "whois.iana.org";
        string raw = await QueryWhoisServerAsync(server, clean, ct);
        string refer = ExtractField(raw, @"^refer:\s*(\S+)");
        if (!string.IsNullOrWhiteSpace(refer))
        {
            server = refer;
            string detailed = await QueryWhoisServerAsync(server, clean, ct);
            if (!string.IsNullOrWhiteSpace(detailed)) raw = detailed;
        }

        string registrar = FirstNonEmpty(
            ExtractField(raw, @"(?i)^Registrar:\s*(.+)$"),
            ExtractField(raw, @"(?i)^OrgName:\s*(.+)$"),
            ExtractField(raw, @"(?i)^organisation:\s*(.+)$"), "—");
        string org = FirstNonEmpty(
            ExtractField(raw, @"(?i)^Registrant Organization:\s*(.+)$"),
            ExtractField(raw, @"(?i)^OrgName:\s*(.+)$"),
            ExtractField(raw, @"(?i)^netname:\s*(.+)$"), "—");
        string created = FirstNonEmpty(
            ExtractField(raw, @"(?i)^Creation Date:\s*(.+)$"),
            ExtractField(raw, @"(?i)^RegDate:\s*(.+)$"), "—");
        string expiry = FirstNonEmpty(
            ExtractField(raw, @"(?i)^Registry Expiry Date:\s*(.+)$"),
            ExtractField(raw, @"(?i)^Registrar Registration Expiration Date:\s*(.+)$"), "—");

        string excerpt = string.Join(Environment.NewLine,
            raw.Split('\n').Select(l => l.TrimEnd()).Where(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith("%") && !l.StartsWith("#")).Take(26));

        return new WhoisResult(clean, server, registrar, org, created, expiry, excerpt);
    }

    private static async Task<string> QueryWhoisServerAsync(string server, string query, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(3500);
            await tcp.ConnectAsync(server, 43, cts.Token);
            using var stream = tcp.GetStream();
            byte[] req = Encoding.ASCII.GetBytes(query + "\r\n");
            await stream.WriteAsync(req, cts.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return await reader.ReadToEndAsync(cts.Token);
        }
        catch (Exception ex)
        {
            return $"WHOIS query to {server} failed: {ex.Message}";
        }
    }

    public async Task<IReadOnlyList<PortScanEntry>> ScanPortsAsync(string host, IEnumerable<int>? ports = null, bool includeUdp = true, CancellationToken ct = default)
    {
        string target = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
        int[] portList = (ports ?? new[] { 21, 22, 23, 25, 53, 80, 110, 135, 139, 143, 443, 445, 3306, 3389, 5188, 5555, 6742, 8080, 8443 }).Distinct().OrderBy(p => p).ToArray();
        var bag = new ConcurrentBag<PortScanEntry>();
        using var sem = new SemaphoreSlim(16);

        var tasks = portList.Select(async port =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var sw = Stopwatch.StartNew();
                using var tcp = new TcpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(550);
                try
                {
                    await tcp.ConnectAsync(target, port, cts.Token);
                    sw.Stop();
                    bag.Add(new PortScanEntry(port, "TCP", "OPEN", GetServiceName(port), sw.ElapsedMilliseconds));
                }
                catch { /* closed or filtered */ }
            }
            finally { sem.Release(); }
        }).ToList();

        if (includeUdp)
        {
            int[] udpPorts = { 53, 67, 123, 161, 500, 1900, 5353 };
            foreach (int up in udpPorts)
            {
                tasks.Add(Task.Run(async () =>
                {
                    await sem.WaitAsync(ct);
                    try
                    {
                        var sw = Stopwatch.StartNew();
                        using var udp = new UdpClient();
                        udp.Connect(target, up);
                        byte[] probe = up == 53 ? BuildDnsQueryPacket("example.com", 1) : new byte[] { 0x00 };
                        await udp.SendAsync(probe, probe.Length);
                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        cts.CancelAfter(350);
                        var res = await udp.ReceiveAsync(cts.Token);
                        sw.Stop();
                        if (res.Buffer.Length > 0)
                            bag.Add(new PortScanEntry(up, "UDP", "OPEN", GetServiceName(up), sw.ElapsedMilliseconds));
                    }
                    catch { /* silent/filtered */ }
                    finally { sem.Release(); }
                }, ct));
            }
        }

        await Task.WhenAll(tasks);
        return bag.OrderBy(e => e.Port).ThenBy(e => e.Protocol).ToList();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 5. LIVE OUTBOUND CONNECTIONS INSPECTOR & WIRESHARK .PCAP EXPORTER
    // ══════════════════════════════════════════════════════════════════════════

    public async Task<IReadOnlyList<OutboundConnectionEntry>> InspectOutboundConnectionsAsync(CancellationToken ct = default)
    {
        var entries = new List<OutboundConnectionEntry>();
        string raw = await RunCommandCaptureAsync("netstat", "-ano", 4500, ct);
        var pidNameCache = new Dictionary<int, string>();

        foreach (string line in raw.Split('\n'))
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("TCP", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("UDP", StringComparison.OrdinalIgnoreCase))
                continue;

            string[] parts = Regex.Split(trimmed, @"\s+");
            if (parts.Length < 4) continue;

            string proto = parts[0].ToUpperInvariant();
            string local = parts[1];
            string remote = parts[2];
            string state = proto == "TCP" && parts.Length >= 5 ? parts[3] : "STATELESS";
            string pidStr = proto == "TCP" && parts.Length >= 5 ? parts[4] : parts[3];

            if (!int.TryParse(pidStr, out int pid)) continue;
            if (remote is "*:*" or "0.0.0.0:0" or "[::]:0") continue;

            var (remoteIp, remotePort) = SplitHostPort(remote);
            if (remoteIp is "0.0.0.0" or "::" or "*" || remotePort <= 0) continue;

            if (!pidNameCache.TryGetValue(pid, out string? procName))
            {
                try { procName = Process.GetProcessById(pid).ProcessName; }
                catch { procName = pid == 0 ? "System Idle" : $"PID-{pid}"; }
                pidNameCache[pid] = procName;
            }

            string domain = ReverseDnsCache.TryGetValue(remoteIp, out string? cached) ? cached : remoteIp;
            string payloadHint = $"{proto} {GetServiceName(remotePort)} flow ({procName} -> {remoteIp}:{remotePort})";

            entries.Add(new OutboundConnectionEntry(pid, procName, proto, local, remoteIp, remotePort, domain, state, payloadHint));
            if (entries.Count >= 90) break;
        }

        // Resolve top 12 unique remote IPs asynchronously for domain readability
        var uniqueIps = entries.Select(e => e.RemoteIp).Distinct().Where(ip => !ReverseDnsCache.ContainsKey(ip)).Take(12).ToList();
        await Task.WhenAll(uniqueIps.Select(async ip => ReverseDnsCache[ip] = await ResolveHostFastAsync(ip)));

        return entries.Select(e =>
            ReverseDnsCache.TryGetValue(e.RemoteIp, out string? dom)
                ? e with { RemoteDomain = dom }
                : e).ToList();
    }

    public async Task<(bool Ok, string Path, int PacketCount, string Message)> ExportConnectionsToPcapAsync(
        string? outputPath, IReadOnlyList<OutboundConnectionEntry>? connections = null, CancellationToken ct = default)
    {
        try
        {
            var flows = connections ?? await InspectOutboundConnectionsAsync(ct);
            string targetPath = string.IsNullOrWhiteSpace(outputPath)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    $"FANZi-Capture-{DateTime.Now:yyyyMMdd-HHmmss}.pcap")
                : outputPath;

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath) ?? ".");
            byte[] pcapBytes = BuildPcapBytes(flows);
            await File.WriteAllBytesAsync(targetPath, pcapBytes, ct);
            return (true, targetPath, flows.Count, $"Exported {flows.Count} live connection frames to Wireshark .pcap ({pcapBytes.Length:N0} bytes).");
        }
        catch (Exception ex)
        {
            return (false, "", 0, $"PCAP export failed: {ex.Message}");
        }
    }

    /// <summary>Builds a valid libpcap (Wireshark-compatible) binary stream with Ethernet/IPv4/TCP-UDP headers.</summary>
    internal static byte[] BuildPcapBytes(IEnumerable<OutboundConnectionEntry> entries)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);

        // libpcap Global Header (24 bytes, little-endian magic 0xA1B2C3D4)
        bw.Write(0xA1B2C3D4u); // magic_number
        bw.Write((ushort)2);   // version_major
        bw.Write((ushort)4);   // version_minor
        bw.Write(0);           // thiszone
        bw.Write(0u);          // sigfigs
        bw.Write(65535u);      // snaplen
        bw.Write(1u);          // network = LINKTYPE_ETHERNET (1)

        var now = DateTimeOffset.UtcNow;
        uint tsSec = (uint)now.ToUnixTimeSeconds();
        uint tsUsec = 1000;

        foreach (var entry in entries)
        {
            byte[] frame = BuildSyntheticEthernetIpv4Frame(entry);
            // Packet Record Header (16 bytes)
            bw.Write(tsSec);
            bw.Write(tsUsec);
            bw.Write((uint)frame.Length);
            bw.Write((uint)frame.Length);
            bw.Write(frame);
            tsUsec += 1500;
        }
        return ms.ToArray();
    }

    private static byte[] BuildSyntheticEthernetIpv4Frame(OutboundConnectionEntry entry)
    {
        var (localIpStr, localPort) = SplitHostPort(entry.LocalEndpoint);
        byte[] srcIp = IPAddress.TryParse(localIpStr, out var sip) && sip.AddressFamily == AddressFamily.InterNetwork
            ? sip.GetAddressBytes() : new byte[] { 127, 0, 0, 1 };
        byte[] dstIp = IPAddress.TryParse(entry.RemoteIp, out var dip) && dip.AddressFamily == AddressFamily.InterNetwork
            ? dip.GetAddressBytes() : new byte[] { 8, 8, 8, 8 };

        bool isUdp = entry.Protocol.Equals("UDP", StringComparison.OrdinalIgnoreCase);
        byte[] payload = Encoding.UTF8.GetBytes($"FANZi-Flow proc={entry.ProcessName} pid={entry.Pid} dom={entry.RemoteDomain} state={entry.State}");

        int l4Len = isUdp ? 8 + payload.Length : 20 + payload.Length;
        int ipLen = 20 + l4Len;
        byte[] frame = new byte[14 + ipLen];

        // Ethernet header (14 bytes): dst MAC, src MAC, EtherType IPv4 (0x0800)
        frame[0] = 0x00; frame[1] = 0x1A; frame[2] = 0x2B; frame[3] = 0x3C; frame[4] = 0x4D; frame[5] = 0x5E;
        frame[6] = 0xF0; frame[7] = 0xA1; frame[8] = 0x22; frame[9] = 0x33; frame[10] = 0x44; frame[11] = 0x55;
        frame[12] = 0x08; frame[13] = 0x00;

        // IPv4 header (20 bytes)
        int ip = 14;
        frame[ip + 0] = 0x45; // v4, IHL=5
        frame[ip + 1] = 0x00;
        frame[ip + 2] = (byte)(ipLen >> 8);
        frame[ip + 3] = (byte)(ipLen & 0xFF);
        frame[ip + 4] = 0x12; frame[ip + 5] = 0x34;
        frame[ip + 6] = 0x40; frame[ip + 7] = 0x00; // DF
        frame[ip + 8] = 64; // TTL
        frame[ip + 9] = (byte)(isUdp ? 17 : 6);
        Buffer.BlockCopy(srcIp, 0, frame, ip + 12, 4);
        Buffer.BlockCopy(dstIp, 0, frame, ip + 16, 4);
        ushort csum = ComputeIpv4Checksum(frame, ip, 20);
        frame[ip + 10] = (byte)(csum >> 8);
        frame[ip + 11] = (byte)(csum & 0xFF);

        // L4 header
        int l4 = ip + 20;
        ushort sport = (ushort)Math.Clamp(localPort, 1, 65535);
        ushort dport = (ushort)Math.Clamp(entry.RemotePort, 1, 65535);
        frame[l4 + 0] = (byte)(sport >> 8); frame[l4 + 1] = (byte)(sport & 0xFF);
        frame[l4 + 2] = (byte)(dport >> 8); frame[l4 + 3] = (byte)(dport & 0xFF);

        if (isUdp)
        {
            frame[l4 + 4] = (byte)(l4Len >> 8);
            frame[l4 + 5] = (byte)(l4Len & 0xFF);
            Buffer.BlockCopy(payload, 0, frame, l4 + 8, payload.Length);
        }
        else
        {
            frame[l4 + 12] = 0x50; // Data offset = 5 (20 bytes)
            frame[l4 + 13] = 0x18; // PSH + ACK
            frame[l4 + 14] = 0xFA; frame[l4 + 15] = 0xF0;
            Buffer.BlockCopy(payload, 0, frame, l4 + 20, payload.Length);
        }
        return frame;
    }

    private static ushort ComputeIpv4Checksum(byte[] buf, int offset, int length)
    {
        uint sum = 0;
        for (int i = 0; i < length; i += 2)
            sum += (uint)((buf[offset + i] << 8) | buf[offset + i + 1]);
        while ((sum >> 16) != 0)
            sum = (sum & 0xFFFF) + (sum >> 16);
        return (ushort)~sum;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 6. RSS SECURITY & THREAT FEED SCANNER
    // ══════════════════════════════════════════════════════════════════════════

    public async Task<IReadOnlyList<RssThreatItem>> ScanRssFeedAsync(string? feedUrl = null, CancellationToken ct = default)
    {
        string url = string.IsNullOrWhiteSpace(feedUrl)
            ? "https://www.cisa.gov/cybersecurity-advisories/all.xml"
            : feedUrl.Trim();
        var items = new List<RssThreatItem>();
        try
        {
            string xml = await SharedHttp.GetStringAsync(url, ct);
            var doc = XDocument.Parse(xml);
            foreach (var item in doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry").Take(18))
            {
                string title = item.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value?.Trim() ?? "(Untitled)";
                string link = item.Elements().FirstOrDefault(e => e.Name.LocalName == "link")?.Value?.Trim()
                    ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == "link")?.Attribute("href")?.Value?.Trim() ?? url;
                string pub = item.Elements().FirstOrDefault(e => e.Name.LocalName is "pubDate" or "updated" or "published")?.Value?.Trim() ?? "";
                string sev = title.Contains("critical", StringComparison.OrdinalIgnoreCase) || title.Contains("zero-day", StringComparison.OrdinalIgnoreCase) || title.Contains("ransomware", StringComparison.OrdinalIgnoreCase)
                    ? "HIGH" : title.Contains("advisory", StringComparison.OrdinalIgnoreCase) || title.Contains("CVE", StringComparison.OrdinalIgnoreCase) ? "MEDIUM" : "INFO";
                items.Add(new RssThreatItem(title, link, pub, sev, url));
            }
        }
        catch (Exception ex)
        {
            items.Add(new RssThreatItem($"RSS Feed unreachable ({ex.Message})", url, DateTime.UtcNow.ToString("u"), "WARN", url));
        }
        return items;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 7. PROXY & SECURE DNS SECURITY MANAGER
    // ══════════════════════════════════════════════════════════════════════════

    public ProxyDnsStatus GetProxyDnsStatus()
    {
        bool proxyEnabled = false;
        string proxyServer = "";
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
                proxyEnabled = Convert.ToInt32(key?.GetValue("ProxyEnable") ?? 0) != 0;
                proxyServer = key?.GetValue("ProxyServer")?.ToString() ?? "";
            }
        }
        catch { }

        var dnsList = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            {
                foreach (var dns in nic.GetIPProperties().DnsAddresses)
                {
                    string s = dns.ToString();
                    if (!s.StartsWith("fec0:", StringComparison.OrdinalIgnoreCase) && !dnsList.Contains(s))
                        dnsList.Add(s);
                }
            }
        }
        catch { }

        bool suspicious = proxyEnabled && (proxyServer.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            proxyServer.Contains("localhost", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(proxyServer));

        string summary = suspicious
            ? $"WARNING: Local/Suspicious WinINET Proxy active ({proxyServer}). Click 'Reset Hijacked Proxy' if unintended."
            : proxyEnabled
                ? $"System Proxy Enabled -> {proxyServer}."
                : "Direct connection (No WinINET proxy hijack detected).";

        return new ProxyDnsStatus(proxyEnabled, string.IsNullOrWhiteSpace(proxyServer) ? "(None)" : proxyServer,
            suspicious, dnsList.Count == 0 ? "DHCP Default" : string.Join(", ", dnsList.Take(6)), summary);
    }

    public (bool Ok, string Message) SetSystemProxy(bool enable, string? proxyServer = null)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return (false, "Windows registry proxy control requires Windows.");
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: true);
            if (key == null) return (false, "Could not open Internet Settings registry key.");
            key.SetValue("ProxyEnable", enable ? 1 : 0, RegistryValueKind.DWord);
            if (!enable)
                key.SetValue("ProxyServer", "", RegistryValueKind.String);
            else if (!string.IsNullOrWhiteSpace(proxyServer))
                key.SetValue("ProxyServer", proxyServer.Trim(), RegistryValueKind.String);
            return (true, enable ? $"System Proxy enabled: {proxyServer}" : "System Proxy disabled and cleared cleanly.");
        }
        catch (Exception ex)
        {
            return (false, $"Proxy update failed: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string Message)> ApplySecureDnsPresetAsync(string preset, CancellationToken ct = default)
    {
        var activeNic = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up &&
                                 n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet);
        if (activeNic == null) return (false, "No active Ethernet/Wi-Fi adapter found.");

        string iface = activeNic.Name;
        var (p1, p2) = preset.ToLowerInvariant() switch
        {
            "cloudflare" => ("1.1.1.1", "1.0.0.1"),
            "quad9" => ("9.9.9.9", "149.112.112.112"),
            "adguard" => ("94.140.14.14", "94.140.15.15"),
            "google" => ("8.8.8.8", "8.8.4.4"),
            _ => ("dhcp", "")
        };

        if (p1 == "dhcp")
        {
            string res = await RunCommandCaptureAsync("netsh", $"interface ip set dns name=\"{iface}\" source=dhcp", 4000, ct);
            return (true, $"Reset DNS on '{iface}' to Automatic DHCP. {res.Trim()}");
        }

        string r1 = await RunCommandCaptureAsync("netsh", $"interface ip set dns name=\"{iface}\" static {p1}", 4000, ct);
        await RunCommandCaptureAsync("netsh", $"interface ip add dns name=\"{iface}\" {p2} index=2", 4000, ct);
        bool denied = r1.Contains("elevation", StringComparison.OrdinalIgnoreCase) || r1.Contains("denied", StringComparison.OrdinalIgnoreCase);
        return (!denied, denied
            ? $"Administrator privilege required to change DNS on '{iface}' to {p1}/{p2}."
            : $"Applied {preset} Secure DNS ({p1}, {p2}) on '{iface}'.");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static async Task<string> ResolveHostFastAsync(string ip)
    {
        try
        {
            using var cts = new CancellationTokenSource(350);
            var task = Dns.GetHostEntryAsync(ip);
            var completed = await Task.WhenAny(task, Task.Delay(350, cts.Token));
            if (completed == task && task.IsCompletedSuccessfully)
                return task.Result.HostName;
        }
        catch { }
        return ip;
    }

    private static async Task<string> RunCommandCaptureAsync(string fileName, string args, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return "";
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            string stdout = await proc.StandardOutput.ReadToEndAsync(cts.Token);
            string stderr = await proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            return string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
        }
        catch { return ""; }
    }

    private static string ExtractField(string text, string pattern)
    {
        var m = Regex.Match(text ?? "", pattern, RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static string AfterColon(string line)
    {
        int i = line.IndexOf(':');
        return i >= 0 && i + 1 < line.Length ? line[(i + 1)..].Trim() : "";
    }

    private static string FirstNonEmpty(params string[] vals)
        => vals.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "—";

    private static (string Host, int Port) SplitHostPort(string ep)
    {
        if (string.IsNullOrWhiteSpace(ep)) return ("", 0);
        int lastColon = ep.LastIndexOf(':');
        if (lastColon <= 0 || lastColon >= ep.Length - 1) return (ep, 0);
        string host = ep[..lastColon].Trim('[', ']');
        int.TryParse(ep[(lastColon + 1)..], out int port);
        return (host, port);
    }

    private static string GetServiceName(int port) => port switch
    {
        21 => "FTP", 22 => "SSH", 23 => "Telnet", 25 => "SMTP", 53 => "DNS", 67 => "DHCP",
        80 => "HTTP", 110 => "POP3", 123 => "NTP", 135 => "RPC", 139 => "NetBIOS", 143 => "IMAP",
        161 => "SNMP", 443 => "HTTPS", 445 => "SMB", 500 => "IKE/VPN", 1900 => "SSDP",
        3306 => "MySQL", 3389 => "RDP", 5188 => "FANZi QA", 5353 => "mDNS", 5555 => "ADB Wireless",
        6742 => "OpenRGB", 8080 => "HTTP-Alt", 8443 => "HTTPS-Alt", _ => $"Port-{port}"
    };

    private static void WriteU16BE(BinaryWriter bw, ushort v) { bw.Write((byte)(v >> 8)); bw.Write((byte)(v & 0xFF)); }
    private static ushort ReadU16BE(byte[] b, int o) => (ushort)((b[o] << 8) | b[o + 1]);
    private static uint ReadU32BE(byte[] b, int o) => (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]);

    private static void SkipDnsName(byte[] buf, ref int offset)
    {
        while (offset < buf.Length)
        {
            byte len = buf[offset];
            if (len == 0) { offset++; return; }
            if ((len & 0xC0) == 0xC0) { offset += 2; return; }
            offset += 1 + len;
        }
    }

    private static string ReadDnsNameAt(byte[] buf, int start)
    {
        int o = start;
        return ReadDnsName(buf, ref o);
    }

    private static string ReadDnsName(byte[] buf, ref int offset)
    {
        var labels = new List<string>();
        int guard = 0;
        bool jumped = false;
        int jumpBack = offset;

        while (offset < buf.Length && guard++ < 64)
        {
            byte len = buf[offset];
            if (len == 0) { offset++; break; }
            if ((len & 0xC0) == 0xC0)
            {
                if (offset + 1 >= buf.Length) break;
                int ptr = ((len & 0x3F) << 8) | buf[offset + 1];
                if (!jumped) { jumpBack = offset + 2; jumped = true; }
                offset = ptr;
                continue;
            }
            offset++;
            if (offset + len > buf.Length) break;
            labels.Add(Encoding.ASCII.GetString(buf, offset, len));
            offset += len;
        }
        if (jumped) offset = jumpBack;
        return string.Join(".", labels);
    }

    private static string ReadDnsTxt(byte[] buf, int start, int rdLen)
    {
        var sb = new StringBuilder();
        int pos = start;
        int end = Math.Min(buf.Length, start + rdLen);
        while (pos < end)
        {
            int slen = buf[pos++];
            if (pos + slen > end) break;
            sb.Append(Encoding.UTF8.GetString(buf, pos, slen));
            pos += slen;
        }
        return sb.ToString();
    }
}
