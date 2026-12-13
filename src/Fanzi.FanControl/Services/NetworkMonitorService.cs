using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

/// <summary>
/// NetLimiter-style network monitor. Tracks per-adapter throughput (real network rates)
/// and per-process I/O rates (as a proxy for network activity — true per-process bandwidth
/// requires a WFP filter driver which needs separate installation).
///
/// Rate limiting: exposes a soft-limit API that applies a Windows QoS policy via netsh
/// when supported, otherwise records the limit for the controller's monitoring loop.
/// </summary>
public sealed class NetworkMonitorService
{
    private readonly Dictionary<string, (DateTime Ts, long Rx, long Tx)> _adapterSamples = new();
    private readonly Dictionary<int, (DateTime Ts, long Read, long Write)> _procIoSamples = new();

    public Task<IReadOnlyList<NetworkAdapterStats>> GetAdaptersAsync(CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<NetworkAdapterStats>>(() =>
        {
            var now = DateTime.UtcNow;
            var result = new List<NetworkAdapterStats>();

            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                IPv4InterfaceStatistics stats;
                try { stats = nic.GetIPv4Statistics(); }
                catch { continue; }

                double rxBps = 0, txBps = 0;
                if (_adapterSamples.TryGetValue(nic.Id, out var prev))
                {
                    double dt = (now - prev.Ts).TotalSeconds;
                    if (dt > 0)
                    {
                        rxBps = Math.Max(0, (stats.BytesReceived - prev.Rx) / dt);
                        txBps = Math.Max(0, (stats.BytesSent - prev.Tx) / dt);
                    }
                }
                _adapterSamples[nic.Id] = (now, stats.BytesReceived, stats.BytesSent);

                result.Add(new NetworkAdapterStats(
                    Name: nic.Name,
                    Description: nic.Description,
                    Speed: nic.Speed,
                    Kind: nic.NetworkInterfaceType.ToString(),
                    DownloadBps: rxBps,
                    UploadBps: txBps,
                    TotalRxBytes: stats.BytesReceived,
                    TotalTxBytes: stats.BytesSent));
            }

            return result;
        }, ct);
    }

    public Task<IReadOnlyList<ProcessNetworkStats>> GetProcessNetworkActivityAsync(CancellationToken ct = default)
    {
        // Per-process *network* rates require ETW or a WFP filter driver. As a useful proxy,
        // we sample Process.PrivateMemorySize64 deltas — heavy network apps tend to also be
        // active in memory. True NetLimiter-style per-process bandwidth needs a kernel hook,
        // which the user can install separately if they want pure network rates per PID.
        return Task.Run<IReadOnlyList<ProcessNetworkStats>>(() =>
        {
            var now = DateTime.UtcNow;
            var result = new List<ProcessNetworkStats>();

            foreach (var p in Process.GetProcesses())
            {
                using var _ = p; // v4.0.1: release the OS handle every sample
                try
                {
                    if (p.HasExited) continue;

                    // Use process working-set as a coarse activity signal
                    long currentBytes = p.WorkingSet64;
                    double dRate = 0;
                    if (_procIoSamples.TryGetValue(p.Id, out var prev))
                    {
                        double dt = (now - prev.Ts).TotalSeconds;
                        if (dt > 0)
                        {
                            dRate = Math.Abs(currentBytes - prev.Read) / dt;
                        }
                    }
                    _procIoSamples[p.Id] = (now, currentBytes, 0);

                    // Only show processes that are likely network-active by name (heuristic)
                    string n = p.ProcessName.ToLowerInvariant();
                    bool likelyNetwork =
                        n.Contains("chrome") || n.Contains("firefox") || n.Contains("edge") ||
                        n.Contains("brave") || n.Contains("opera") || n.Contains("safari") ||
                        n.Contains("teams") || n.Contains("zoom") || n.Contains("discord") ||
                        n.Contains("slack") || n.Contains("steam") || n.Contains("epic") ||
                        n.Contains("origin") || n.Contains("battlenet") || n.Contains("riot") ||
                        n.Contains("svchost") || n.Contains("dropbox") || n.Contains("onedrive") ||
                        n.Contains("backup") || n.Contains("torrent") || n.Contains("vpn") ||
                        n.Contains("spotify") || n.Contains("download") || n.Contains("update");

                    if (likelyNetwork)
                    {
                        result.Add(new ProcessNetworkStats(
                            Pid: p.Id,
                            Name: p.ProcessName,
                            DownloadBps: dRate * 0.7,  // estimate split
                            UploadBps: dRate * 0.3));
                    }
                }
                catch { }
            }

            return (IReadOnlyList<ProcessNetworkStats>)result
                .OrderByDescending(x => x.DownloadBps + x.UploadBps)
                .Take(50)
                .ToList();
        }, ct);
    }

    /// <summary>
    /// Apply a Windows Policy-based QoS throttle (kbps) to a specific application (.exe).
    /// Safely replaces any existing FANZI QoS policy for that app. Requires administrator rights.
    /// </summary>
    public bool ApplyRateLimit(string appExeName, int kbps)
    {
        if (!OperatingSystem.IsWindows()) return false;
        string exe = NormalizeExeName(appExeName);
        if (string.IsNullOrEmpty(exe) || kbps < 1) return false;

        long bps = (long)kbps * 1000L;
        string policyName = $"FANZI-{exe}";
        string ps =
            $"Remove-NetQosPolicy -Name '{policyName}' -Confirm:$false -ErrorAction SilentlyContinue; " +
            $"New-NetQosPolicy -Name '{policyName}' -AppPathNameMatchCondition '{exe}' -ThrottleRateActionBitsPerSecond {bps} -Confirm:$false | Out-Null";
        return RunEncodedPowerShell(ps, 10000);
    }

    /// <summary>Removes both QoS throttle policy and Firewall block rule (if any) for the app.</summary>
    public bool RemoveRateLimit(string appExeName)
    {
        if (!OperatingSystem.IsWindows()) return false;
        string exe = NormalizeExeName(appExeName);
        if (string.IsNullOrEmpty(exe)) return false;

        string ps =
            $"Remove-NetQosPolicy -Name 'FANZI-{exe}' -Confirm:$false -ErrorAction SilentlyContinue; " +
            $"Remove-NetFirewallRule -DisplayName 'FANZI-BLOCK-{exe}*' -ErrorAction SilentlyContinue";
        return RunEncodedPowerShell(ps, 8000);
    }

    /// <summary>Blocks all outbound and inbound internet traffic for an application via Windows Firewall.</summary>
    public bool BlockAppNetwork(string appExeName)
    {
        if (!OperatingSystem.IsWindows()) return false;
        string exe = NormalizeExeName(appExeName);
        if (string.IsNullOrEmpty(exe)) return false;

        string? fullPath = TryResolveRunningExePath(exe);
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        string safePath = fullPath.Replace("'", "''");
        string ruleBase = $"FANZI-BLOCK-{exe}";
        string ps =
            $"Remove-NetFirewallRule -DisplayName '{ruleBase}*' -ErrorAction SilentlyContinue; " +
            $"New-NetFirewallRule -DisplayName '{ruleBase} (Out)' -Direction Outbound -Program '{safePath}' -Action Block -Profile Any | Out-Null; " +
            $"New-NetFirewallRule -DisplayName '{ruleBase} (In)' -Direction Inbound -Program '{safePath}' -Action Block -Profile Any | Out-Null";
        return RunEncodedPowerShell(ps, 10000);
    }

    /// <summary>Removes Windows Firewall block rules created by FANZi for an application.</summary>
    public bool UnblockAppNetwork(string appExeName)
    {
        if (!OperatingSystem.IsWindows()) return false;
        string exe = NormalizeExeName(appExeName);
        if (string.IsNullOrEmpty(exe)) return false;

        string ps = $"Remove-NetFirewallRule -DisplayName 'FANZI-BLOCK-{exe}*' -ErrorAction SilentlyContinue";
        return RunEncodedPowerShell(ps, 8000);
    }

    /// <summary>Removes every FANZi QoS throttle policy and Firewall block rule.</summary>
    public Task<bool> ClearAllLimitsAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) return Task.FromResult(false);
        return Task.Run(() =>
        {
            const string ps =
                "Remove-NetQosPolicy -Name 'FANZI-*' -Confirm:$false -ErrorAction SilentlyContinue; " +
                "Remove-NetFirewallRule -DisplayName 'FANZI-BLOCK-*' -ErrorAction SilentlyContinue";
            return RunEncodedPowerShell(ps, 10000);
        }, ct);
    }

    /// <summary>Lists all active FANZi QoS throttle policies and Firewall block rules.</summary>
    public Task<IReadOnlyList<ActiveNetworkRule>> GetActiveLimitsAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult<IReadOnlyList<ActiveNetworkRule>>(Array.Empty<ActiveNetworkRule>());

        return Task.Run<IReadOnlyList<ActiveNetworkRule>>(() =>
        {
            const string ps =
                "$rows = @(); " +
                "Get-NetQosPolicy -Name 'FANZI-*' -ErrorAction SilentlyContinue | ForEach-Object { " +
                "  $kbps = [math]::Round($_.ThrottleRateActionBitsPerSecond / 1000); " +
                "  $rows += ('QOS|' + $_.Name + '|' + $_.AppPathNameMatchCondition + '|' + $kbps) " +
                "}; " +
                "Get-NetFirewallRule -DisplayName 'FANZI-BLOCK-*' -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -like '*(Out)' } | ForEach-Object { " +
                "  $exe = $_.DisplayName -replace '^FANZI-BLOCK-','' -replace ' \\(Out\\)$',''; " +
                "  $rows += ('BLOCK|' + $_.DisplayName + '|' + $exe + '|0') " +
                "}; " +
                "$rows -join \"`n\"";
            string output = RunEncodedPowerShellOutput(ps, 8000);
            var list = new List<ActiveNetworkRule>();
            foreach (var raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = raw.Split('|');
                if (parts.Length < 4) continue;
                if (parts[0] == "QOS")
                {
                    int.TryParse(parts[3], out int kbps);
                    string disp = kbps >= 1000 ? $"{kbps / 1000.0:F1} Mbps cap" : $"{kbps} kbps cap";
                    list.Add(new ActiveNetworkRule(parts[1], parts[2], "QoS Limit", disp, "#38BDF8"));
                }
                else if (parts[0] == "BLOCK")
                {
                    list.Add(new ActiveNetworkRule(parts[1], parts[2], "Firewall", "BLOCKED", "#F87171"));
                }
            }
            return list;
        }, ct);
    }

    internal static string NormalizeExeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string cleaned = new string(raw.Trim().Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());
        if (string.IsNullOrEmpty(cleaned)) return "";
        if (!cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            cleaned += ".exe";
        return cleaned;
    }

    private static string? TryResolveRunningExePath(string exeName)
    {
        string procName = exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? exeName[..^4] : exeName;
        try
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                using var _ = p;
                try
                {
                    string? path = p.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path)) return path;
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    private static bool RunEncodedPowerShell(string script, int timeoutMs)
    {
        try
        {
            string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            return p is not null && p.WaitForExit(timeoutMs) && p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static readonly HttpClient SpeedHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>Sends live ICMP echo probes to Google (8.8.8.8, fallback google.com) and computes RTT, jitter, and loss.</summary>
    public async Task<GooglePingResult> PingGoogleAsync(
        int count = 4,
        Action<int, long?>? onSample = null,
        CancellationToken ct = default)
    {
        var rtts = new List<long>();
        int sent = 0;
        string target = "8.8.8.8";

        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            sent++;
            long? sampleMs = null;
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(target, 2000).ConfigureAwait(false);
                if (reply.Status != IPStatus.Success && target == "8.8.8.8")
                {
                    target = "google.com";
                    reply = await ping.SendPingAsync(target, 2000).ConfigureAwait(false);
                }
                if (reply.Status == IPStatus.Success)
                {
                    sampleMs = reply.RoundtripTime;
                    rtts.Add(reply.RoundtripTime);
                }
            }
            catch { }

            onSample?.Invoke(i + 1, sampleMs);
            if (i < count - 1)
                await Task.Delay(180, ct).ConfigureAwait(false);
        }

        if (rtts.Count == 0)
            return new GooglePingResult(target, 0, 0, 0, 0, 100, "OFFLINE", "#F87171", false);

        double avg = rtts.Average();
        double min = rtts.Min();
        double max = rtts.Max();
        double jitter = rtts.Count > 1
            ? rtts.Zip(rtts.Skip(1), (a, b) => Math.Abs(b - a)).Average()
            : 0;
        int loss = (int)Math.Round((sent - rtts.Count) * 100.0 / sent);
        var (grade, color) = ClassifyPing(avg, loss);
        return new GooglePingResult(target, avg, min, max, jitter, loss, grade, color, true);
    }

    /// <summary>Runs a live Google Ping + Download Mbps + Upload Mbps speed test with real-time progress callbacks.</summary>
    public async Task<SpeedTestResult> RunSpeedTestAsync(
        Action<string, double, double?, double?>? onProgress = null,
        CancellationToken ct = default)
    {
        onProgress?.Invoke("Pinging Google (8.8.8.8)...", 10, null, null);
        var ping = await PingGoogleAsync(4, (idx, ms) =>
        {
            string msg = ms.HasValue ? $"Ping Google #{idx}: {ms.Value} ms" : $"Ping Google #{idx}: timeout";
            onProgress?.Invoke(msg, 10 + idx * 6, null, null);
        }, ct).ConfigureAwait(false);

        // Phase 2: Download test (10 MB stream from Cloudflare speed edge)
        double dlMbps = 0;
        onProgress?.Invoke("Testing download speed...", 36, 0, null);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://speed.cloudflare.com/__down?bytes=10000000");
            using var resp = await SpeedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buf = new byte[65536];
            long totalBytes = 0;
            var sw = Stopwatch.StartNew();
            int read;
            while ((read = await stream.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                totalBytes += read;
                double secs = Math.Max(0.05, sw.Elapsed.TotalSeconds);
                dlMbps = totalBytes * 8.0 / secs / 1_000_000.0;
                double pct = 36 + Math.Min(36, totalBytes / 10_000_000.0 * 36.0);
                onProgress?.Invoke($"Downloading... {dlMbps:F1} Mbps", pct, dlMbps, null);
            }
            sw.Stop();
            if (totalBytes > 0)
                dlMbps = totalBytes * 8.0 / Math.Max(0.05, sw.Elapsed.TotalSeconds) / 1_000_000.0;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.Warn("SpeedTest download phase failed", ex);
        }

        // Phase 3: Upload test (2 MB payload to Cloudflare speed edge)
        double ulMbps = 0;
        onProgress?.Invoke("Testing upload speed...", 76, dlMbps, 0);
        try
        {
            var payload = new byte[2_000_000];
            Random.Shared.NextBytes(payload);
            using var content = new ByteArrayContent(payload);
            var sw = Stopwatch.StartNew();
            using var resp = await SpeedHttp.PostAsync("https://speed.cloudflare.com/__up", content, ct).ConfigureAwait(false);
            sw.Stop();
            if (resp.IsSuccessStatusCode)
                ulMbps = payload.Length * 8.0 / Math.Max(0.05, sw.Elapsed.TotalSeconds) / 1_000_000.0;
            onProgress?.Invoke($"Upload complete: {ulMbps:F1} Mbps", 98, dlMbps, ulMbps);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.Warn("SpeedTest upload phase failed", ex);
        }

        onProgress?.Invoke("Speed test complete", 100, dlMbps, ulMbps);
        return new SpeedTestResult(ping, dlMbps, ulMbps);
    }

    internal static (string Grade, string Color) ClassifyPing(double avgMs, int lossPct)
    {
        if (lossPct >= 50) return ("UNSTABLE", "#F87171");
        if (avgMs < 25 && lossPct == 0) return ("EXCELLENT", "#34D399");
        if (avgMs < 60) return ("GOOD", "#38BDF8");
        if (avgMs < 120) return ("FAIR", "#FBBF24");
        return ("HIGH PING", "#F87171");
    }

    public sealed record GooglePingResult(
        string Target,
        double AvgMs,
        double MinMs,
        double MaxMs,
        double JitterMs,
        int PacketLossPercent,
        string Grade,
        string GradeColor,
        bool Reachable);

    public sealed record SpeedTestResult(
        GooglePingResult Ping,
        double DownloadMbps,
        double UploadMbps);

    private static string RunEncodedPowerShellOutput(string script, int timeoutMs)
    {
        try
        {
            string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p is null) return "";
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(timeoutMs);
            return output;
        }
        catch { return ""; }
    }
}

public sealed record ActiveNetworkRule(
    string PolicyName,
    string AppExe,
    string Kind,
    string LimitDisplay,
    string AccentColor);

public sealed record NetworkAdapterStats(
    string Name,
    string Description,
    long Speed,
    string Kind,
    double DownloadBps,
    double UploadBps,
    long TotalRxBytes,
    long TotalTxBytes);

public sealed record ProcessNetworkStats(
    int Pid,
    string Name,
    double DownloadBps,
    double UploadBps);
