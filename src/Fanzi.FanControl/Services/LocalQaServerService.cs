using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

/// <summary>
/// v6.0.0 Embedded Localhost QA Server (http://127.0.0.1:5188/).
/// Uses TcpListener on Loopback so it requires ZERO Windows HTTP URLACL admin rights,
/// works both standalone (--qa-server) and embedded in the desktop app, and exposes a live
/// 3D Physical Stepping-Forward Folder Tab Web QA Console backed by all real C# v6.0 services.
/// </summary>
public sealed class LocalQaServerService : IDisposable
{
    private readonly AdvancedNetworkDiagService _net = new();
    private readonly PhoneCompanionService _phone = new();
    private readonly VaultFileShareService _vault = new();
    private readonly BleGattDebuggerService _ble = new();
    private readonly FocusLockoutAntivirusService _sec = new();
    private readonly SystemControlHubService _sysHub = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    public int Port { get; private set; }
    public bool IsRunning => _listener != null;
    public string BaseUrl => $"http://127.0.0.1:{Port}/";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public bool Start(int port = 5188)
    {
        if (_listener != null) return true;
        try
        {
            _cts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(_listener, _cts.Token));
            AppLog.Info($"FANZi Localhost QA Server listening at {BaseUrl}");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"LocalQaServerService could not bind port {port}: {ex.Message}");
            _listener = null;
            return false;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    public void Dispose()
    {
        Stop();
        _sysHub.Dispose();
        _vault.Dispose();
    }

    public static void RunBlockingConsole(int port = 5188)
    {
        using var server = new LocalQaServerService();
        if (!server.Start(port))
        {
            if (!server.Start(port + 2))
            {
                Console.Error.WriteLine($"Failed to start FANZi QA Server on ports {port} or {port + 2}.");
                return;
            }
        }
        Console.WriteLine($"FANZi IO-nity v{AppVersion.Display} Localhost QA Server LIVE at {server.BaseUrl}");
        using var wait = new ManualResetEventSlim(false);
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; wait.Set(); };
        wait.Wait();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch { if (ct.IsCancellationRequested) break; }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 10000;
                using var stream = client.GetStream();
                var (method, path, body) = await ReadHttpRequestAsync(stream, ct);
                if (string.IsNullOrEmpty(method)) return;

                string cleanPath = path.Split('?')[0].TrimEnd('/');
                if (string.IsNullOrEmpty(cleanPath)) cleanPath = "/";

                if (method == "OPTIONS")
                {
                    await WriteResponseAsync(stream, 204, "text/plain", Array.Empty<byte>(), ct);
                    return;
                }

                if (method == "GET" && cleanPath == "/")
                {
                    byte[] html = Encoding.UTF8.GetBytes(BuildQaHtml(Port));
                    await WriteResponseAsync(stream, 200, "text/html; charset=utf-8", html, ct);
                    return;
                }

                object payload = await RouteApiAsync(method, cleanPath, body, ct);
                byte[] jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
                await WriteResponseAsync(stream, 200, "application/json; charset=utf-8", jsonBytes, ct);
            }
            catch (Exception ex)
            {
                try
                {
                    byte[] err = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOpts));
                    await WriteResponseAsync(client.GetStream(), 500, "application/json; charset=utf-8", err, ct);
                }
                catch { }
            }
        }
    }

    private async Task<object> RouteApiAsync(string method, string path, string body, CancellationToken ct)
    {
        var req = ParseJsonBody(body);
        string Str(string k, string def = "") => req.TryGetProperty(k, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? def : def;
        int Int(string k, int def = 0) => req.TryGetProperty(k, out var el) && el.TryGetInt32(out int v) ? v : def;
        double Dbl(string k, double def = 1.0) => req.TryGetProperty(k, out var el) && el.TryGetDouble(out double v) ? v : def;
        bool Bool(string k, bool def = false) => req.TryGetProperty(k, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False ? el.GetBoolean() : def;

        switch (path.ToLowerInvariant())
        {
            case "/api/status":
                var proc = Process.GetCurrentProcess();
                return new
                {
                    ok = true,
                    product = AppVersion.ProductTitle,
                    version = AppVersion.Display,
                    owner = "Ionity Global (Pty) Ltd — Proprietary (NOT Open Source)",
                    machine = Environment.MachineName,
                    os = Environment.OSVersion.VersionString,
                    uptimeSeconds = (int)(DateTime.UtcNow - proc.StartTime.ToUniversalTime()).TotalSeconds,
                    adbPath = _phone.AdbPath,
                    adbAvailable = _phone.IsAdbAvailable,
                    vaultUnlocked = _vault.IsVaultUnlocked,
                    lockoutActive = _sec.IsLockoutActive,
                    threatDefinitions = _sec.DefinitionsCount,
                    qaUrl = BaseUrl
                };

            // ── NETWORK, WI-FI, DNS, WHOIS, PORTS, PCAP, RSS, PROXY ──
            case "/api/network/wifi":
                return new { ok = true, report = await _net.AnalyzeWifiSignalAsync(ct) };
            case "/api/network/traceroute":
                return new { ok = true, hops = await _net.RunTracerouteAsync(Str("host", "8.8.8.8"), Math.Clamp(Int("maxHops", 12), 1, 24), ct) };
            case "/api/network/dns":
                return new { ok = true, records = await _net.QueryDnsRecordsAsync(Str("domain", "ionity.co.za"), Str("type", "ALL"), ct) };
            case "/api/network/whois":
                return new { ok = true, whois = await _net.QueryWhoisAsync(Str("target", "ionity.co.za"), ct) };
            case "/api/network/ports":
                return new { ok = true, ports = await _net.ScanPortsAsync(Str("host", "127.0.0.1"), null, Bool("udp", true), ct) };
            case "/api/network/connections":
                return new { ok = true, connections = await _net.InspectOutboundConnectionsAsync(ct) };
            case "/api/network/pcap":
                var pcap = await _net.ExportConnectionsToPcapAsync(null, null, ct);
                return new { ok = pcap.Ok, path = pcap.Path, packetCount = pcap.PacketCount, message = pcap.Message };
            case "/api/network/rss":
                return new { ok = true, items = await _net.ScanRssFeedAsync(Str("url", ""), ct) };
            case "/api/network/proxy":
                if (method == "POST")
                {
                    string action = Str("action", "status");
                    if (action == "reset-proxy")
                    {
                        var r = _net.SetSystemProxy(false);
                        return new { ok = r.Ok, message = r.Message, status = _net.GetProxyDnsStatus() };
                    }
                    if (action == "set-dns")
                    {
                        var d = await _net.ApplySecureDnsPresetAsync(Str("preset", "cloudflare"), ct);
                        return new { ok = d.Ok, message = d.Message, status = _net.GetProxyDnsStatus() };
                    }
                }
                return new { ok = true, status = _net.GetProxyDnsStatus() };

            // ── PHONE, BATTERY LAB, SHIZUKU, SPECS ──
            case "/api/phone/status":
                return new
                {
                    ok = true,
                    adbPath = _phone.AdbPath,
                    devices = await _phone.GetConnectedDevicesAsync(ct),
                    specs = await _phone.GetFullPhoneSpecsAndThermalAsync(null, ct),
                    folders = _phone.SavedTerminalFolders
                };
            case "/api/phone/battery":
                return new { ok = true, battery = await _phone.ReadBatteryLabAsync(null, Int("designMah", 5000), Int("alarmLimit", 80), ct) };
            case "/api/phone/tweak":
                string kind = Str("kind", "");
                if (kind == "statusbar")
                {
                    var icons = Str("icons", "").Split(',', StringSplitOptions.RemoveEmptyEntries);
                    var r = await _phone.ApplyStatusBarHiddenIconsAsync(icons, null, ct);
                    return new { ok = r.Ok, message = r.Message };
                }
                if (kind == "immersive")
                {
                    var r = await _phone.ApplyImmersiveModeAsync(Str("mode", "full"), Str("pkg", "*"), null, ct);
                    return new { ok = r.Ok, message = r.Message };
                }
                if (kind == "airplane")
                {
                    var r = await _phone.ApplyAirplaneModeBehaviorAsync(Bool("bt", true), Bool("wifi", true), null, ct);
                    return new { ok = r.Ok, message = r.Message };
                }
                if (kind == "animation")
                {
                    var r = await _phone.ApplyAnimationScaleAsync(Dbl("scale", 0.75), null, ct);
                    return new { ok = r.Ok, message = r.Message };
                }
                if (kind == "update")
                {
                    var r = await _phone.OpenPhoneSystemUpdateAsync(null, ct);
                    return new { ok = r.Ok, message = r.Message };
                }
                var sys = await _phone.ApplySystemPowerDisplayTweakAsync(Str("key", "dark_mode"), Bool("enable", true), null, ct);
                return new { ok = sys.Ok, message = sys.Message };
            case "/api/phone/shizuku":
                string shAction = Str("action", "start");
                if (shAction == "grant")
                {
                    var g = await _phone.GrantSpecialPermissionsAsync(Str("package", "com.aistra.hail"), null, ct);
                    return new { ok = g.Ok, message = g.Message };
                }
                var st = await _phone.StartShizukuAsync(null, ct);
                return new { ok = st.Ok, message = st.Message };

            // ── PHONE TERMINAL ──
            case "/api/terminal/mkdir":
                var mk = await _phone.CreateTerminalFolderAsync(Str("path", "/sdcard/FANZi-Work"), Bool("local", false), null, ct);
                return new { ok = mk.Ok, folder = mk.FolderPath, message = mk.Message, folders = _phone.SavedTerminalFolders };
            case "/api/terminal/exec":
                var tr = await _phone.ExecuteTerminalCommandAsync(Str("cwd", "/sdcard"), Str("cmd", "pwd"), Bool("local", false), null, ct);
                return new { ok = tr.ExitCode == 0, result = tr };

            // ── VAULT, SMART CLEANUP, FILE MANAGER, QUICK SHARE ──
            case "/api/vault/cleanup-scan":
                return new { ok = true, cards = await _vault.ScanSmartCleanupCardsAsync(Str("root", ""), ct) };
            case "/api/vault/unused-apps":
                return new { ok = true, apps = await _vault.FindUnusedAppsAsync(ct) };
            case "/api/vault/files":
                return new { ok = true, folder = _vault.ResolveQuickFolder(Str("folder", "downloads")), entries = _vault.ListDirectory(Str("folder", "downloads"), Str("search", "")) };
            case "/api/vault/unlock":
                string vAction = Str("action", "unlock");
                if (vAction == "lock")
                {
                    _vault.LockVault();
                    return new { ok = true, unlocked = false, message = "Safe Folder locked — AES-256 key zeroed from RAM.", items = Array.Empty<SafeVaultItem>() };
                }
                var ul = _vault.InitializeOrUnlockVault(Str("pin", ""));
                return new { ok = ul.Ok, unlocked = _vault.IsVaultUnlocked, message = ul.Message, items = _vault.ListVaultItems() };
            case "/api/vault/encrypt":
                var imp = await _vault.ImportFileToVaultAsync(Str("path", ""), Bool("removeOriginal", false), ct);
                return new { ok = imp.Ok, item = imp.Item, message = imp.Message, items = _vault.ListVaultItems() };
            case "/api/vault/quickshare":
                string qsAct = Str("action", "status");
                if (qsAct == "start") return new { ok = true, status = _vault.StartQuickShareServer() };
                if (qsAct == "stop") { _vault.StopQuickShareServer(); return new { ok = true, status = _vault.GetQuickShareStatus() }; }
                return new { ok = true, status = _vault.GetQuickShareStatus() };

            // ── BLE & IOT GATT ──
            case "/api/ble/scan":
                return new { ok = true, devices = await _ble.ScanBleDevicesAsync(ct) };
            case "/api/ble/gatt":
                return new { ok = true, characteristics = await _ble.InspectGattServicesAsync(Str("address", "00:00:00:00:00:00"), ct) };
            case "/api/ble/write":
                var gw = await _ble.WriteOrReadCharacteristicAsync(Str("address", "ESP32"), Str("uuid", "6e400002-b5a3-f393-e0a9-e50e24dcca9e"), Str("payload", "AA 55 01"), Bool("hex", true), Bool("write", true));
                return new { ok = gw.Ok, result = gw };

            // ── STRICT FOCUS LOCKOUT ──
            case "/api/lockout/status":
                return new { ok = true, state = _sec.GetLockoutState() };
            case "/api/lockout/start":
                var pcApps = Str("pcApps", "steam,discord").Split(',', StringSplitOptions.RemoveEmptyEntries);
                var phonePkgs = Str("phoneApps", "com.zhiliaoapp.musically").Split(',', StringSplitOptions.RemoveEmptyEntries);
                var lo = _sec.StartStrictLockout(pcApps, phonePkgs, Int("minutes", 25), Str("zone", "Strict Focus Session"));
                return new { ok = lo.Ok, state = lo.State, message = lo.Message };
            case "/api/lockout/emergency-unlock":
                var eu = _sec.AttemptEmergencyUnlock(Str("phrase", ""));
                return new { ok = eu.Ok, message = eu.Message, state = _sec.GetLockoutState() };

            // ── ANTIVIRUS / SPYWARE / INSTANT FIX ──
            case "/api/antivirus/update":
                var upd = await _sec.UpdateThreatDefinitionsAsync(ct);
                return new { ok = upd.Ok, added = upd.AddedCount, total = upd.TotalCount, message = upd.Message };
            case "/api/antivirus/scan":
                return new { ok = true, summary = await _sec.RunSecurityScanAsync(Str("folder", ""), true, ct) };
            case "/api/antivirus/fix":
                var scanNow = await _sec.RunSecurityScanAsync(Str("folder", ""), true, ct);
                var fx = _sec.QuarantineAndFixAll(scanNow.Findings);
                return new { ok = true, fixedCount = fx.FixedCount, message = fx.Message };

            // ── v6.3.0 SLEEP / HIBERNATE / STAY-AWAKE DETECTOR ──
            case "/api/sys/power-awake":
                return new
                {
                    ok = true,
                    scheduled = _sysHub.GetScheduledPowerStatus(),
                    hibernation = PowerMonitorService.GetHibernationState(),
                    blockers = await _sysHub.DetectStayAwakeProcessesAsync(ct)
                };
            case "/api/sys/power-action":
                string pAct = Str("action", "");
                if (pAct == "set-timers")
                {
                    var r = _sysHub.SetPowerTimers(Int("displayAc", 10), Int("sleepAc", 30), Int("hibAc", 60),
                                                   Int("displayDc", 5), Int("sleepDc", 15), Int("hibDc", 30));
                    return new { ok = r.Ok, message = r.Message };
                }
                if (pAct == "disable-timers")
                {
                    var r = _sysHub.DisableAllSleepAndHibernateTimers();
                    return new { ok = r.Ok, message = r.Message };
                }
                if (pAct == "stay-awake")
                {
                    var r = _sysHub.SetFanziStayAwake(Bool("system", true), Bool("display", true));
                    return new { ok = r.Ok, message = r.Message, scheduled = _sysHub.GetScheduledPowerStatus() };
                }
                if (pAct == "countdown")
                {
                    var r = _sysHub.SchedulePowerAction(Str("mode", "Sleep"), Int("minutes", 30));
                    return new { ok = r.Ok, message = r.Message, scheduled = r.Status };
                }
                if (pAct == "cancel-countdown")
                {
                    var r = _sysHub.CancelScheduledPowerAction();
                    return new { ok = r.Ok, message = r.Message, scheduled = _sysHub.GetScheduledPowerStatus() };
                }
                if (pAct == "override")
                {
                    var r = _sysHub.AddPowerRequestOverride(Str("process", ""));
                    return new { ok = r.Ok, message = r.Message };
                }
                return new { ok = false, message = "Unknown power action." };

            // ── v6.3.0 NATIVE FANZi CLIPBOARD & LIVE VIEWER ──
            case "/api/sys/clipboard":
                if (method == "POST")
                {
                    string cAct = Str("action", "poll");
                    if (cAct == "copy" || cAct == "pin")
                        return new { ok = true, clipboard = _sysHub.AddCustomClip(Str("text", ""), true, cAct == "pin") };
                    if (cAct == "restore")
                    {
                        var r = _sysHub.RestoreClipToWindows(Str("id", ""));
                        return new { ok = r.Ok, message = r.Message, clipboard = _sysHub.PollClipboardSnapshot() };
                    }
                    if (cAct == "clear")
                    {
                        var r = _sysHub.ClearSystemAndHistoryClipboard(true);
                        return new { ok = r.Ok, message = r.Message, clipboard = _sysHub.PollClipboardSnapshot() };
                    }
                }
                return new { ok = true, clipboard = _sysHub.PollClipboardSnapshot() };

            // ── v6.3.0 WI-FI / BLUETOOTH / ALL CONNECTIONS ──
            case "/api/sys/radios":
                if (method == "POST")
                {
                    string rKind = Str("kind", "");
                    bool enable = Bool("enable", true);
                    if (rKind == "wifi")
                    {
                        var r = await _sysHub.SetRadioKindStateAsync("WiFi", enable, ct);
                        return new { ok = r.Ok, message = r.Message, connections = await _sysHub.GetConnectionStatesAsync(ct) };
                    }
                    if (rKind == "bluetooth")
                    {
                        var r = await _sysHub.SetRadioKindStateAsync("Bluetooth", enable, ct);
                        return new { ok = r.Ok, message = r.Message, connections = await _sysHub.GetConnectionStatesAsync(ct) };
                    }
                    if (rKind == "all")
                    {
                        var r = await _sysHub.SetAllConnectionsStateAsync(enable, ct);
                        return new { ok = r.Ok, message = r.Message, connections = await _sysHub.GetConnectionStatesAsync(ct) };
                    }
                    if (rKind == "adapter")
                    {
                        var r = await _sysHub.SetAdapterStateAsync(Str("name", ""), enable);
                        return new { ok = r.Ok, message = r.Message, connections = await _sysHub.GetConnectionStatesAsync(ct) };
                    }
                }
                return new { ok = true, connections = await _sysHub.GetConnectionStatesAsync(ct) };

            // ── v6.3.0 SCREEN RESOLUTION & WINDOWS VIEWPORT SCALING ──
            case "/api/sys/display":
                if (method == "POST")
                {
                    string dAct = Str("action", "");
                    if (dAct == "resolution")
                    {
                        var r = _sysHub.SetScreenResolution(Int("width", 1920), Int("height", 1080), Int("hz", 60));
                        return new { ok = r.Ok, message = r.Message, display = _sysHub.GetDisplayOverview() };
                    }
                    if (dAct == "dpi")
                    {
                        var r = _sysHub.SetWindowsDpiScalePercent(Int("percent", 100));
                        return new { ok = r.Ok, message = r.Message, display = _sysHub.GetDisplayOverview() };
                    }
                }
                return new { ok = true, display = _sysHub.GetDisplayOverview() };

            default:
                return new { ok = false, error = $"Unknown endpoint: {path}" };
        }
    }

    private static async Task<(string Method, string Path, string Body)> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        int headerEnd = -1;
        int contentLength = 0;

        while (true)
        {
            int n = await stream.ReadAsync(buffer, ct);
            if (n <= 0) break;
            ms.Write(buffer, 0, n);
            byte[] arr = ms.ToArray();
            string soFar = Encoding.UTF8.GetString(arr);
            if (headerEnd < 0)
            {
                headerEnd = soFar.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (headerEnd >= 0)
                {
                    foreach (string line in soFar[..headerEnd].Split("\r\n"))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                            int.TryParse(line["Content-Length:".Length..].Trim(), out int cl))
                            contentLength = cl;
                    }
                }
            }
            if (headerEnd >= 0 && arr.Length >= headerEnd + 4 + contentLength)
                break;
            if (ms.Length > 256 * 1024) break;
        }

        if (ms.Length == 0) return ("", "", "");
        string full = Encoding.UTF8.GetString(ms.ToArray());
        int split = full.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        string head = split >= 0 ? full[..split] : full;
        string body = split >= 0 && split + 4 < full.Length ? full[(split + 4)..] : "";
        string[] first = head.Split("\r\n")[0].Split(' ');
        if (first.Length < 2) return ("", "", "");
        return (first[0].ToUpperInvariant(), first[1], body);
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int statusCode, string contentType, byte[] body, CancellationToken ct)
    {
        string reason = statusCode switch { 200 => "OK", 204 => "No Content", 404 => "Not Found", _ => "Error" };
        string header = $"HTTP/1.1 {statusCode} {reason}\r\n" +
                        $"Content-Type: {contentType}\r\n" +
                        $"Content-Length: {body.Length}\r\n" +
                        $"Access-Control-Allow-Origin: *\r\n" +
                        $"Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                        $"Access-Control-Allow-Headers: Content-Type\r\n" +
                        $"Cache-Control: no-store\r\n" +
                        $"Connection: close\r\n\r\n";
        byte[] hBytes = Encoding.UTF8.GetBytes(header);
        await stream.WriteAsync(hBytes, ct);
        if (body.Length > 0) await stream.WriteAsync(body, ct);
    }

    private static JsonElement ParseJsonBody(string body)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            try { return JsonDocument.Parse(body).RootElement.Clone(); } catch { }
        }
        return JsonDocument.Parse("{}").RootElement.Clone();
    }

    private static string BuildQaHtml(int port) => QaHtmlTemplate.Replace("__QA_PORT__", port.ToString());

    private const string QaHtmlTemplate = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8"/>
<meta name="viewport" content="width=device-width,initial-scale=1"/>
<title>FANZi IO-nity v6.3.0 — Ionity Global (www.ionity.co.za) Native-AI Studio</title>
<style>
@property --rgb-angle{
  syntax:'<angle>';
  initial-value:0deg;
  inherits:false;
}
@keyframes rgbPerimeterSpin{
  0%{--rgb-angle:0deg}
  100%{--rgb-angle:360deg}
}
:root{
  --bg:#07080D; --bg2:#0A0B12; --surface:#0E1018; --surface2:#12141F;
  --line:rgba(255,255,255,.08); --line-strong:rgba(120,170,255,.28);
  --blue:#0079E3; --cyan:#00D2FF; --ice:#9FD8FF; --amber:#FFB23E; --mint:#2BE5A0;
  --text:#EEF2FB; --muted:#9BB2CE; --rgb-duration:4s;
}
*{box-sizing:border-box}
body{
  margin:0; font-family:'Segoe UI',Inter,system-ui,sans-serif; color:var(--text);
  background:
    linear-gradient(rgba(0,210,255,.025) 1px, transparent 1px) 0 0 / 64px 64px,
    linear-gradient(90deg, rgba(0,210,255,.025) 1px, transparent 1px) 0 0 / 64px 64px,
    radial-gradient(circle at 12% 8%,rgba(0,210,255,.11),transparent 38%),
    radial-gradient(circle at 88% 12%,rgba(0,121,227,.14),transparent 42%),
    var(--bg);
  min-height:100vh; padding:10px;
}
/* Continuously moving / chasing neon RGB perimeter edge frame (sharp 6px corners) */
.app-shell{
  position:relative; z-index:1; border-radius:6px; padding:2px;
  background:conic-gradient(from var(--rgb-angle) at 50% 50%,
    #00D2FF 0deg, #0079E3 72deg, #7A5CFF 144deg, #FF9500 216deg, #2BE5A0 288deg, #00D2FF 360deg);
  animation:rgbPerimeterSpin var(--rgb-duration) linear infinite;
}
.app-shell::before{
  content:''; position:absolute; inset:-2px; z-index:-1; border-radius:7px;
  background:conic-gradient(from var(--rgb-angle) at 50% 50%,
    #00D2FF 0deg, #0079E3 72deg, #7A5CFF 144deg, #FF9500 216deg, #2BE5A0 288deg, #00D2FF 360deg);
  filter:blur(10px); opacity:.52; pointer-events:none;
  animation:rgbPerimeterSpin var(--rgb-duration) linear infinite;
}
.app-shell.rgb-paused, .app-shell.rgb-paused::before{
  animation-play-state:paused;
}
@media (prefers-reduced-motion:reduce){
  .app-shell, .app-shell::before{animation:none}
}
.app-inner{
  background:linear-gradient(180deg,rgba(10,11,18,.97),rgba(7,8,13,.99));
  border-radius:5px; padding:12px 14px 16px; min-height:calc(100vh - 24px);
  display:flex; flex-direction:column; gap:10px;
}
.ico{width:14px; height:14px; stroke:currentColor; fill:none; stroke-width:1.9; stroke-linecap:square; stroke-linejoin:miter; flex:0 0 auto}
.topbar{
  display:flex; align-items:center; justify-content:space-between; flex-wrap:wrap; gap:10px;
  padding-bottom:10px; border-bottom:1px solid var(--line-strong);
}
.brand{display:flex; align-items:center; gap:10px}
.logo-box{
  width:38px; height:38px; border-radius:4px; display:grid; place-items:center;
  background:linear-gradient(120deg,rgba(0,121,227,.35),rgba(0,210,255,.22)); border:1px solid var(--cyan);
  color:#EEF2FB; box-shadow:0 0 14px rgba(0,210,255,.28);
}
.brand h1{
  margin:0; font-size:17px; letter-spacing:.8px; font-weight:900;
  background:linear-gradient(90deg,#EEF2FB,#00D2FF 62%,#2BE5A0); -webkit-background-clip:text; -webkit-text-fill-color:transparent;
}
.brand small{color:var(--ice); font-size:10px; letter-spacing:1.2px; text-transform:uppercase; font-family:'Cascadia Code',Consolas,monospace}
.badges{display:flex; gap:6px; flex-wrap:wrap; align-items:center}
.pill{
  padding:4px 9px; border-radius:4px; font-size:10.5px; font-weight:700;
  background:var(--surface); border:1px solid var(--line-strong); color:var(--ice);
  display:inline-flex; align-items:center; gap:6px; text-decoration:none;
  font-family:'Cascadia Code',Consolas,monospace;
}
.pill.live{border-color:var(--mint); color:var(--mint)}
.pill.portal{background:linear-gradient(120deg,#0079E3,#00D2FF); color:#040812; border-color:transparent; font-weight:900}
.pill.portal:hover{filter:brightness(1.12)}
.eyebrow{font-family:'Cascadia Code',Consolas,monospace; font-size:9.5px; font-weight:800; letter-spacing:1.4px; color:var(--amber); text-transform:uppercase}

/* Automated Studio Relations Strip */
.auto-bar{
  display:flex; align-items:center; justify-content:space-between; gap:10px; flex-wrap:wrap;
  background:#071022; border:1px solid #1e355e; border-radius:4px; padding:6px 10px;
}
.auto-left{display:flex; align-items:center; gap:10px; flex-wrap:wrap}
.auto-right{display:flex; align-items:center; gap:10px; font-size:11px; color:var(--plat)}
.rel-tag{
  font-size:10px; font-weight:800; letter-spacing:.9px; color:#9bb8dc;
  background:#0c1a33; border:1px solid #223c69; border-radius:4px; padding:3px 8px;
}

/* Workspace Layout: Left Pullout Sidebar + Right 3D Folder Deck */
.workspace{display:flex; gap:10px; align-items:stretch; flex:1}
.pullout-sidebar{
  width:274px; flex:0 0 274px; background:#060e1d; border:1px solid #233e6e; border-radius:4px;
  padding:9px; display:flex; flex-direction:column; gap:8px; transition:width .18s ease, flex-basis .18s ease;
  box-shadow:6px 0 22px rgba(0,0,0,.45);
}
.pullout-sidebar.collapsed{width:40px; flex:0 0 40px; padding:6px 4px; align-items:center}
.pullout-sidebar.collapsed .sb-hide{display:none !important}
.sb-head{display:flex; align-items:center; justify-content:space-between; gap:6px; border-bottom:1px solid #1a3057; padding-bottom:7px}
.sb-title{font-size:10.5px; font-weight:900; letter-spacing:1.2px; color:#dcebff; display:flex; align-items:center; gap:6px}
.sb-filter-box{background:#091429; border:1px solid #1b3158; border-radius:4px; padding:7px; display:flex; flex-direction:column; gap:6px}
.sb-row{display:flex; align-items:center; gap:6px; font-size:10px; font-weight:800; color:var(--muted)}
.sb-group{display:flex; flex-direction:column; gap:3px}
.sb-group-hdr{
  width:100%; cursor:pointer; display:flex; align-items:center; justify-content:space-between; gap:6px;
  background:#0d1b34; border:1px solid #213a66; border-radius:4px; padding:6px 8px;
  color:#9bb8dc; font-size:10px; font-weight:900; letter-spacing:.9px; text-transform:uppercase;
}
.sb-group-hdr:hover{border-color:#38bdf8; color:#fff}
.sb-items{display:flex; flex-direction:column; gap:3px; padding-left:4px}
.sb-items.hidden{display:none}
.sb-item{
  width:100%; cursor:pointer; display:flex; align-items:center; justify-content:space-between; gap:7px;
  background:#081224; border:1px solid #162947; border-left:2px solid #223c69; border-radius:4px;
  padding:6px 8px; color:#c4d8f2; font-size:11.5px; font-weight:600; text-align:left;
}
.sb-item:hover{background:#112342; border-color:#38bdf8; color:#fff}
.sb-item.active{background:#162f5c; border-color:#2c5aa0; border-left:2.5px solid #00f5ff; color:#fff; font-weight:700}
.sb-item .lbl{display:flex; align-items:center; gap:7px}
.sb-badge{font-size:9px; font-weight:800; color:#7ea0c9; border:1px solid #20375e; border-radius:3px; padding:1px 4px}
.sb-ctrl{background:#091429; border:1px solid #192e52; border-radius:4px; padding:6px 7px; display:flex; flex-direction:column; gap:5px}

/* Main Content + Sharp 3D Stepping-Forward Architectural Folder Tabs */
.main-col{flex:1; min-width:0; display:flex; flex-direction:column}
.folder-deck{display:flex; align-items:flex-end; flex-wrap:wrap; gap:3px; padding:4px 4px 0}
.folder-tab{
  position:relative; cursor:pointer; user-select:none; border:none; outline:none;
  display:inline-flex; align-items:center; gap:5px;
  padding:7px 8px 6px 8px; font-weight:700; font-size:10.5px; color:#88aed6;
  background:linear-gradient(180deg,#11203d 0%,#0a1429 100%);
  border-top:1.5px solid #254070; border-left:1px solid #203761; border-right:1px solid #1b3056;
  border-radius:4px 7px 0 0;
  transform:translateY(4px); transition:all .16s ease; white-space:nowrap; z-index:1;
}
.folder-tab:hover{color:#e8f2ff; transform:translateY(1px); border-top-color:#38bdf8}
.folder-tab.active{
  color:#ffffff; z-index:20; padding:9px 10px 8px 9px; transform:translateY(0);
  background:linear-gradient(180deg,#1d3d73 0%,#0f2245 55%,#0b1730 100%);
  border-top:2.5px solid var(--cyan); border-left:1px solid #38bdf8; border-right:1px solid #a855f7;
  box-shadow:0 -5px 16px rgba(0,245,255,.24), inset 0 1px 0 rgba(255,255,255,.35);
  margin-bottom:-1px;
}
.folder-body{
  position:relative; z-index:10; flex:1;
  background:linear-gradient(180deg,#0b1730 0%,#071022 100%);
  border:1px solid #2c4f87; border-top:1.5px solid #38bdf8;
  border-radius:0 5px 5px 5px; padding:14px;
}
.pane{display:none}
.pane.active{display:block}
.rel-strip{
  display:flex; align-items:center; justify-content:space-between; flex-wrap:wrap; gap:8px;
  background:#081224; border:1px solid #1c335a; border-radius:4px; padding:7px 10px; margin-bottom:12px;
}
.rel-strip span{font-size:10.5px; font-weight:800; color:#9bb8dc; letter-spacing:.6px}
.rel-chips{display:flex; gap:5px; flex-wrap:wrap}
.grid{display:grid; grid-template-columns:repeat(auto-fit,minmax(310px,1fr)); gap:12px}
.card{
  position:relative; background:#0b162b; border:1px solid #223b68; border-radius:5px; padding:12px;
  box-shadow:0 8px 20px rgba(0,0,0,.35), inset 0 1px 0 rgba(255,255,255,.08);
}
.card::before{content:''; position:absolute; top:0; left:0; right:0; height:2px; background:linear-gradient(90deg,#38bdf8,#818cf8,#a855f7)}
.card h3{margin:0 0 8px; font-size:12.5px; letter-spacing:.7px; text-transform:uppercase; color:#dcebff; display:flex; justify-content:space-between; align-items:center; gap:8px}
.row{display:flex; gap:6px; flex-wrap:wrap; align-items:center; margin-bottom:8px}
input[type=text],input[type=password],select{
  background:#050c1b; color:#e8f2ff; border:1px solid #254170; border-radius:4px;
  padding:6px 8px; font-size:12px; outline:none;
}
input[type=range]{accent-color:#38bdf8; cursor:pointer; height:4px}
input:focus,select:focus{border-color:#38bdf8}
button.btn{
  cursor:pointer; border:1px solid #355d9c; border-radius:4px; padding:6px 11px; font-weight:700; font-size:11.5px;
  color:#fff; background:linear-gradient(180deg,#1d4ed8,#1e40af); display:inline-flex; align-items:center; gap:6px;
}
button.btn:hover{filter:brightness(1.16); border-color:#60a5fa}
button.btn.ghost{background:#0e1c36; border-color:#264272; color:#c8dcf4}
button.btn.danger{background:#5c1622; border-color:#b91c1c; color:#fecaca}
pre.out{
  background:#040914; border:1px solid #1a2f55; border-radius:4px; padding:10px;
  font-family:'Cascadia Code',Consolas,monospace; font-size:11.2px; color:#b8d7f5;
  max-height:240px; overflow:auto; white-space:pre-wrap; margin:6px 0 0;
}
.kpi-row{display:grid; grid-template-columns:repeat(auto-fit,minmax(150px,1fr)); gap:8px; margin-bottom:12px}
.kpi{background:#081224; border:1px solid #1e355e; border-radius:5px; padding:10px 12px}
.kpi .lbl{font-size:9.5px; font-weight:800; letter-spacing:1.1px; color:var(--muted); text-transform:uppercase}
.kpi .val{font-size:18px; font-weight:900; margin-top:3px; color:#fff}
.kpi .sub{font-size:10.5px; color:#8eaed4}
</style>
</head>
<body>
<div class="app-shell" id="appShell">
  <div class="app-inner">
    <!-- TOP BAR -->
    <div class="topbar">
      <div class="brand">
        <div class="logo-box">
          <svg class="ico" style="width:20px;height:20px" viewBox="0 0 24 24"><path d="M12 2L4 7v10l8 5 8-5V7z"/><path d="M12 22V12"/><path d="M20 7l-8 5-8-5"/></svg>
        </div>
        <div>
          <h1>FANZi IO-nity v6.3.0 — IONITY GLOBAL NATIVE-AI STUDIO</h1>
          <small>AUTOMATED ECOSYSTEMS DESIGNS INTELLIGENCE ◆ AI-NATIVE, NOT AI-ATTACHED ◆ CENTURION, SOUTH AFRICA</small>
        </div>
      </div>
      <div class="badges">
        <a class="pill portal" href="https://www.ionity.co.za" target="_blank" rel="noopener">WWW.IONITY.CO.ZA ↗</a>
        <span class="pill live" id="liveBadge">● LIVE 127.0.0.1:__QA_PORT__</span>
        <span class="pill" id="adbBadge">ADB: Checking...</span>
        <span class="pill" id="avBadge">AV Defs: ...</span>
        <span class="pill" id="lockBadge">Lockout: ...</span>
      </div>
    </div>

    <!-- AUTOMATED RELATIONS & PULLOUT CONTROL STRIP -->
    <div class="auto-bar">
      <div class="auto-left">
        <button class="btn" id="toggleSidebarBtn" onclick="toggleSidebar()">
          <svg class="ico" viewBox="0 0 24 24"><rect x="3" y="3" width="18" height="18"/><line x1="9" y1="3" x2="9" y2="21"/></svg>
          STUDIOS PULLOUT
        </button>
        <span class="rel-tag" id="activeRelTag">RELATION: CORE DASHBOARD &lt;-&gt; AUTOMATED TELEMETRY</span>
        <span style="font-size:11px;color:#8eaed4" id="autoStatusLine">AUTO-SYNC ON (20s) · Synchronizing RF, Flows, ADB &amp; Security Guard...</span>
      </div>
      <div class="auto-right">
        <label style="display:flex;align-items:center;gap:5px;cursor:pointer">
          <input type="checkbox" id="autoSyncToggle" checked onchange="resetAutoTimer()"/> AUTO-SYNC
        </label>
        <span>CADENCE</span>
        <input type="range" id="autoCadenceSlider" min="5" max="120" value="20" style="width:74px" oninput="updateCadenceLabel()"/>
        <strong id="autoCadenceLbl" style="width:30px;color:#e8f2ff">20s</strong>
        <span style="margin-left:4px">EDGE RGB</span>
        <input type="range" id="rgbSpeedSlider" min="0" max="10" step="1" value="6" style="width:66px" oninput="updateRgbSpeed(this.value)"/>
        <strong id="rgbSpeedLbl" style="width:32px;color:#e8f2ff">4.0s</strong>
        <span style="margin-left:4px">SCALE</span>
        <input type="range" id="zoomSlider" min="80" max="135" step="5" value="100" style="width:66px" oninput="updateViewportScale(this.value)"/>
        <strong id="zoomLbl" style="width:36px;color:#e8f2ff">100%</strong>
      </div>
    </div>

    <!-- WORKSPACE: LEFT PULLOUT SIDEBAR + RIGHT 3D FOLDER DECK -->
    <div class="workspace">
      <aside class="pullout-sidebar" id="pulloutSidebar">
        <div class="sb-head">
          <span class="sb-title sb-hide">
            <svg class="ico" viewBox="0 0 24 24"><rect x="3" y="4" width="18" height="4"/><rect x="3" y="10" width="18" height="4"/><rect x="3" y="16" width="18" height="4"/></svg>
            STUDIO PULLOUT
          </span>
          <button class="btn ghost" style="padding:3px 7px;font-size:11px" onclick="toggleSidebar()" id="sbCollapseBtn" title="Collapse or Pull Out Sidebar">◂</button>
        </div>

        <div class="sb-filter-box sb-hide">
          <div class="sb-row">
            <span>SECTION</span>
            <select id="sbFilter" style="flex:1;padding:4px 6px;font-size:11px" onchange="applySidebarFilter()">
              <option value="all">All Sections</option>
              <option value="net">Network &amp; RF</option>
              <option value="mobile">Mobile &amp; Hardware</option>
              <option value="storage">Storage &amp; Vault</option>
              <option value="sec">Security &amp; OS</option>
              <option value="sys">System, Clipboard &amp; Display</option>
            </select>
          </div>
        </div>

        <!-- GROUP 1: NETWORK & RF -->
        <div class="sb-group sb-hide" data-group="net">
          <button class="sb-group-hdr" onclick="toggleGroup('grp-net', this)">
            <span style="display:flex;align-items:center;gap:6px;color:#FFB23E"><svg class="ico" viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><line x1="3" y1="12" x2="21" y2="12"/><path d="M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18"/></svg> — 01 · NETWORK &amp; RF</span>
            <span>▾</span>
          </button>
          <div class="sb-items" id="grp-net">
            <button class="sb-item" data-tab="net" onclick="openTab('net')"><span class="lbl"><svg class="ico" viewBox="0 0 24 24"><path d="M5 12.55a11 11 0 0 1 14 0"/><path d="M8.5 16a6 6 0 0 1 7 0"/><circle cx="12" cy="19" r="1"/></svg>Wi-Fi dBm · DNS · PCAP</span><span class="sb-badge">NET</span></button>
            <div class="sb-ctrl">
              <div class="sb-row">
                <span>DNS</span>
                <select id="sbDnsPreset" style="flex:1;padding:3px 5px;font-size:10.5px">
                  <option value="cloudflare">Cloudflare 1.1.1.1</option>
                  <option value="quad9">Quad9 9.9.9.9</option>
                  <option value="adguard">AdGuard DNS</option>
                  <option value="google">Google 8.8.8.8</option>
                  <option value="dhcp">Automatic DHCP</option>
                </select>
                <button class="btn ghost" style="padding:3px 7px;font-size:10px" onclick="apiCall('/api/network/proxy','POST',{action:'set-dns',preset:val('sbDnsPreset')},'rssOut');openTab('net')">Set</button>
              </div>
            </div>
          </div>
        </div>

        <!-- GROUP 2: MOBILE & HARDWARE -->
        <div class="sb-group sb-hide" data-group="mobile">
          <button class="sb-group-hdr" onclick="toggleGroup('grp-mobile', this)">
            <span style="display:flex;align-items:center;gap:6px;color:#FFB23E"><svg class="ico" viewBox="0 0 24 24"><rect x="6" y="2" width="12" height="20"/><line x1="11" y1="18" x2="13" y2="18"/></svg> — 02 · MOBILE &amp; EDGE</span>
            <span>▾</span>
          </button>
          <div class="sb-items" id="grp-mobile">
            <button class="sb-item" data-tab="phone" onclick="openTab('phone')"><span class="lbl"><svg class="ico" viewBox="0 0 24 24"><rect x="2" y="7" width="18" height="10"/><line x1="22" y1="10" x2="22" y2="14"/></svg>Phone Battery &amp; Shizuku</span><span class="sb-badge">ADB</span></button>
            <button class="sb-item" data-tab="term" onclick="openTab('term')"><span class="lbl"><svg class="ico" viewBox="0 0 24 24"><polyline points="4 17 10 11 4 5"/><line x1="12" y1="19" x2="20" y2="19"/></svg>Phone Terminal &amp; Folders</span><span class="sb-badge">SH</span></button>
            <button class="sb-item" data-tab="ble" onclick="openTab('ble')"><span class="lbl"><svg class="ico" viewBox="0 0 24 24"><polyline points="6.5 6.5 17.5 17.5 12 22 12 2 17.5 6.5 6.5 17.5"/></svg>BLE &amp; IoT GATT Debugger</span><span class="sb-badge">BLE</span></button>
            <div class="sb-ctrl">
              <div class="sb-row">
                <span>ALARM</span>
                <input type="range" id="sbAlarmSlider" min="50" max="100" value="80" style="flex:1" oninput="syncAlarm(this.value)"/>
                <strong id="sbAlarmLbl" style="color:#e8f2ff">80%</strong>
              </div>
            </div>
          </div>
        </div>

        <!-- GROUP 3: STORAGE & VAULT -->
        <div class="sb-group sb-hide" data-group="storage">
          <button class="sb-group-hdr" onclick="toggleGroup('grp-storage', this)">
            <span style="display:flex;align-items:center;gap:6px;color:#FFB23E"><svg class="ico" viewBox="0 0 24 24"><path d="M3 6h6l2 2h10v11H3z"/></svg> — 03 · STORAGE &amp; VAULT</span>
            <span>▾</span>
          </button>
          <div class="sb-items" id="grp-storage">
            <button class="sb-item" data-tab="vault" onclick="openTab('vault')"><span class="lbl"><svg class="ico" viewBox="0 0 24 24"><rect x="4" y="11" width="16" height="10"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/></svg>Files · Safe Vault · Share</span><span class="sb-badge">AES</span></button>
          </div>
        </div>

        <!-- GROUP 4: SECURITY & OS -->
        <div class="sb-group sb-hide" data-group="sec">
          <button class="sb-group-hdr" onclick="toggleGroup('grp-sec', this)">
            <span style="display:flex;align-items:center;gap:6px;color:#FFB23E"><svg class="ico" viewBox="0 0 24 24"><path d="M12 2l8 4v6c0 5-3.5 9-8 10-4.5-1-8-5-8-10V6z"/></svg> — 04 · SECURITY &amp; OS</span>
            <span>▾</span>
          </button>
          <div class="sb-items" id="grp-sec">
            <button class="sb-item" data-tab="av" onclick="openTab('av')"><span class="lbl"><svg class="ico" viewBox="0 0 24 24"><path d="M12 2l8 4v6c0 5-3.5 9-8 10-4.5-1-8-5-8-10V6z"/></svg>Antivirus · Spyware · Proxy</span><span class="sb-badge">AV</span></button>
            <button class="sb-item" data-tab="lock" onclick="openTab('lock')"><span class="lbl"><svg class="ico" viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><polyline points="12 7 12 12 15 15"/></svg>Strict Focus Lockout</span><span class="sb-badge">LOCK</span></button>
            <div class="sb-ctrl">
              <div class="sb-row">
                <span>LOCK</span>
                <input type="range" id="sbLockSlider" min="5" max="240" value="30" style="flex:1" oninput="syncLockMins(this.value)"/>
                <strong id="sbLockLbl" style="color:#e8f2ff">30m</strong>
              </div>
            </div>
          </div>
        </div>

        <!-- GROUP 5: SYSTEM, CLIPBOARD, RADIOS & DISPLAY (v6.3.0) -->
        <div class="sb-group sb-hide" data-group="sys">
          <button class="sb-group-hdr" onclick="toggleGroup('grp-sys', this)">
            <span style="display:flex;align-items:center;gap:6px;color:#FFB23E"><svg class="ico" viewBox="0 0 24 24"><rect x="2" y="4" width="20" height="14"/><line x1="8" y1="20" x2="16" y2="20"/></svg> — 05 · SYSTEM &amp; DISPLAY</span>
            <span>▾</span>
          </button>
          <div class="sb-items" id="grp-sys">
            <button class="sb-item" data-tab="clip" onclick="openTab('clip')"><span class="lbl"><svg class="ico" viewBox="0 0 24 24"><rect x="5" y="3" width="14" height="18"/><line x1="9" y1="8" x2="15" y2="8"/><line x1="9" y1="12" x2="15" y2="12"/></svg>Sleep · Awake · Clipboard</span><span class="sb-badge">CLIP</span></button>
            <button class="sb-item" data-tab="disp" onclick="openTab('disp')"><span class="lbl"><svg class="ico" viewBox="0 0 24 24"><rect x="2" y="4" width="20" height="14"/><line x1="8" y1="20" x2="16" y2="20"/></svg>Wi-Fi · BT · Res · Scale</span><span class="sb-badge">DISP</span></button>
          </div>
        </div>
      </aside>

      <!-- MAIN FOLDER WORKSPACE -->
      <main class="main-col">
        <div class="folder-deck" id="folderDeck">
          <button class="folder-tab active" data-tab="dash" onclick="openTab('dash')"><svg class="ico" viewBox="0 0 24 24"><rect x="3" y="3" width="8" height="8"/><rect x="13" y="3" width="8" height="8"/><rect x="3" y="13" width="8" height="8"/><rect x="13" y="13" width="8" height="8"/></svg>Dashboard</button>
          <button class="folder-tab" data-tab="net" onclick="openTab('net')"><svg class="ico" viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><line x1="3" y1="12" x2="21" y2="12"/></svg>Network · PCAP</button>
          <button class="folder-tab" data-tab="phone" onclick="openTab('phone')"><svg class="ico" viewBox="0 0 24 24"><rect x="6" y="2" width="12" height="20"/><line x1="11" y1="18" x2="13" y2="18"/></svg>Phone · Shizuku</button>
          <button class="folder-tab" data-tab="term" onclick="openTab('term')"><svg class="ico" viewBox="0 0 24 24"><polyline points="4 17 10 11 4 5"/><line x1="12" y1="19" x2="20" y2="19"/></svg>Phone Terminal</button>
          <button class="folder-tab" data-tab="vault" onclick="openTab('vault')"><svg class="ico" viewBox="0 0 24 24"><path d="M3 6h6l2 2h10v11H3z"/></svg>Files · Vault</button>
          <button class="folder-tab" data-tab="ble" onclick="openTab('ble')"><svg class="ico" viewBox="0 0 24 24"><polyline points="6.5 6.5 17.5 17.5 12 22 12 2 17.5 6.5 6.5 17.5"/></svg>BLE · GATT</button>
          <button class="folder-tab" data-tab="lock" onclick="openTab('lock')"><svg class="ico" viewBox="0 0 24 24"><rect x="4" y="11" width="16" height="10"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/></svg>Focus Lockout</button>
          <button class="folder-tab" data-tab="av" onclick="openTab('av')"><svg class="ico" viewBox="0 0 24 24"><path d="M12 2l8 4v6c0 5-3.5 9-8 10-4.5-1-8-5-8-10V6z"/></svg>Antivirus</button>
          <button class="folder-tab" data-tab="clip" onclick="openTab('clip')"><svg class="ico" viewBox="0 0 24 24"><rect x="5" y="3" width="14" height="18"/><line x1="9" y1="8" x2="15" y2="8"/></svg>Sleep · Clip</button>
          <button class="folder-tab" data-tab="disp" onclick="openTab('disp')"><svg class="ico" viewBox="0 0 24 24"><rect x="2" y="4" width="20" height="14"/><line x1="8" y1="20" x2="16" y2="20"/></svg>Radios · Res</button>
        </div>

        <div class="folder-body">
          <!-- 1. DASHBOARD -->
          <section class="pane active" id="pane-dash">
            <div class="rel-strip">
              <span>SYSTEM RELATIONS MAP: DASHBOARD &lt;-&gt; NETWORK &lt;-&gt; PHONE ADB &lt;-&gt; VAULT &lt;-&gt; SECURITY</span>
              <div class="rel-chips">
                <button class="btn ghost" onclick="openTab('net')">Go: Network/PCAP</button>
                <button class="btn ghost" onclick="openTab('phone')">Go: Phone Lab</button>
                <button class="btn ghost" onclick="openTab('av')">Go: Antivirus</button>
              </div>
            </div>
            <div class="kpi-row">
              <div class="kpi"><div class="lbl">BUILD VERSION</div><div class="val">v6.3.0</div><div class="sub">Aligned to ionity.co.za</div></div>
              <div class="kpi"><div class="lbl">ECOSYSTEM PORTAL</div><div class="val">ionity.co.za</div><div class="sub">Native-AI ◆ AIoT ◆ AEDi</div></div>
              <div class="kpi"><div class="lbl">ANDROID BRIDGE</div><div class="val" id="kpiAdb">Checking...</div><div class="sub">Zero-Root / No Jailbreak</div></div>
              <div class="kpi"><div class="lbl">THREAT ENGINE</div><div class="val" id="kpiDefs">...</div><div class="sub">Malware + Spyware + Proxy</div></div>
            </div>
            <div class="grid">
              <div class="card">
                <div class="eyebrow">— 01 · LIVE EDGE TELEMETRY</div>
                <h3>Automated System Status <button class="btn" onclick="loadStatus()">Refresh</button></h3>
                <pre class="out" id="statusOut">Loading live telemetry...</pre>
              </div>
              <div class="card">
                <div class="eyebrow">— 02 · IONITY GLOBAL ECOSYSTEM</div>
                <h3>Building Tomorrow, Today (www.ionity.co.za)</h3>
                <p style="font-size:12px;color:#9FD8FF;line-height:1.6;margin:4px 0 10px">
                  <strong>FANZi IO-nity v6.2.0</strong> is engineered to match <strong>Ionity Global (Pty) Ltd</strong> (<code>www.ionity.co.za</code>, grown from Antwerp Designs 2018 · Centurion, South Africa): <code>#07080D</code> / <code>#0E1018</code> obsidian surfaces, <code>#0079E3 → #00D2FF</code> Native-AI gradient, <code>#FFB23E</code> numbered pillar eyebrows, <code>#2BE5A0</code> live telemetry mint, sharp architectural corners, monochrome platinum icons, stacked Pullout Sidebar, and moving perimeter RGB edge.
                </p>
                <div class="row">
                  <a class="pill portal" href="https://www.ionity.co.za" target="_blank" rel="noopener">Open www.ionity.co.za ↗</a>
                  <a class="pill" href="https://www.ionity.co.za/software.html#fanzi" target="_blank" rel="noopener">Software Stack (FANZi &amp; ProGramerly) ↗</a>
                  <a class="pill" href="https://www.ionity.co.za/#node" target="_blank" rel="noopener">AEDi Edge Node ↗</a>
                </div>
              </div>
            </div>
          </section>

          <!-- 2. NETWORK, WI-FI, DNS, PCAP, RSS -->
          <section class="pane" id="pane-net">
            <div class="rel-strip">
              <span>RELATIONS: NETWORK &amp; NETLIMITER &lt;-&gt; WI-FI RF &lt;-&gt; WIRESHARK .PCAP &lt;-&gt; ANTIVIRUS PROXY GUARD</span>
              <div class="rel-chips"><button class="btn ghost" onclick="openTab('av')">Related: Antivirus &amp; Proxy</button></div>
            </div>
            <div class="grid">
              <div class="card">
                <h3>Wi-Fi Signal (dBm), Congestion &amp; Dead-Zone <button class="btn" onclick="apiCall('/api/network/wifi','GET',null,'wifiOut')">Scan Wi-Fi</button></h3>
                <pre class="out" id="wifiOut">Automated Wi-Fi RF telemetry ready. Click "Scan Wi-Fi" to inspect live dBm &amp; router advice.</pre>
              </div>
              <div class="card">
                <h3>Traceroute · DNS Records · WHOIS · TCP/UDP Ports</h3>
                <div class="row">
                  <input type="text" id="netTarget" value="ionity.co.za" style="flex:1" placeholder="domain or IP"/>
                  <select id="dnsType">
                    <option value="ALL">ALL</option><option value="A">A</option><option value="AAAA">AAAA</option>
                    <option value="MX">MX</option><option value="TXT">TXT</option><option value="NS">NS</option>
                  </select>
                  <button class="btn" onclick="apiCall('/api/network/dns','POST',{domain:val('netTarget'),type:val('dnsType')},'dnsOut')">DNS</button>
                  <button class="btn ghost" onclick="apiCall('/api/network/whois','POST',{target:val('netTarget')},'dnsOut')">WHOIS</button>
                  <button class="btn ghost" onclick="apiCall('/api/network/traceroute','POST',{host:'8.8.8.8',maxHops:+val('hopsSlider')},'dnsOut')">Trace</button>
                  <button class="btn ghost" onclick="apiCall('/api/network/ports','POST',{host:'127.0.0.1',udp:true},'dnsOut')">Ports</button>
                </div>
                <div class="row" style="font-size:11px;color:#9bb8dc">
                  <span>MAX HOPS</span>
                  <input type="range" id="hopsSlider" min="4" max="24" value="12" style="flex:1" oninput="document.getElementById('hopsLbl').textContent=this.value+' hops'"/>
                  <strong id="hopsLbl">12 hops</strong>
                </div>
                <pre class="out" id="dnsOut">Run DNS, WHOIS, Traceroute, or TCP/UDP Port Scan...</pre>
              </div>
              <div class="card">
                <h3>Outbound App Traffic &amp; Wireshark .pcap Export</h3>
                <div class="row">
                  <button class="btn ghost" onclick="apiCall('/api/network/connections','GET',null,'pcapOut')">Inspect App Flows</button>
                  <button class="btn" onclick="apiCall('/api/network/pcap','POST',{},'pcapOut')">Export Wireshark .pcap</button>
                </div>
                <pre class="out" id="pcapOut">Inspect real-time outbound process flows or export libpcap .pcap for Wireshark.</pre>
              </div>
              <div class="card">
                <h3>RSS Threat Scanner · Proxy &amp; Secure DNS</h3>
                <div class="row">
                  <select id="rssSelect" style="flex:1">
                    <option value="https://www.cisa.gov/cybersecurity-advisories/all.xml">CISA Advisories RSS</option>
                    <option value="https://www.bleepingcomputer.com/feed/">BleepingComputer Security RSS</option>
                  </select>
                  <button class="btn" onclick="apiCall('/api/network/rss','POST',{url:val('rssSelect')},'rssOut')">Scan RSS</button>
                  <button class="btn ghost" onclick="apiCall('/api/network/proxy','GET',null,'rssOut')">Audit Proxy</button>
                  <button class="btn danger" onclick="apiCall('/api/network/proxy','POST',{action:'reset-proxy'},'rssOut')">Reset Proxy</button>
                </div>
                <pre class="out" id="rssOut">Scan live threat RSS feeds or audit Windows Proxy &amp; DNS settings.</pre>
              </div>
            </div>
          </section>

          <!-- 3. PHONE, BATTERY LAB & SHIZUKU -->
          <section class="pane" id="pane-phone">
            <div class="rel-strip">
              <span>RELATIONS: POWER MONITOR &lt;-&gt; ZERO-ROOT ADB BRIDGE &lt;-&gt; PHONE TERMINAL &lt;-&gt; SHIZUKU</span>
              <div class="rel-chips"><button class="btn ghost" onclick="openTab('term')">Related: Phone Terminal</button></div>
            </div>
            <div class="grid">
              <div class="card">
                <h3>Phone Battery Lab (Real mAh Health · Drain · Deep Sleep · Alarm)</h3>
                <div class="row" style="font-size:11px;color:#9bb8dc">
                  <span>FACTORY mAh</span>
                  <input type="range" id="designMah" min="2500" max="7000" step="100" value="5000" style="flex:1" oninput="document.getElementById('mahLbl').textContent=this.value+' mAh'"/>
                  <strong id="mahLbl">5000 mAh</strong>
                </div>
                <div class="row" style="font-size:11px;color:#9bb8dc">
                  <span>CHARGE ALARM</span>
                  <input type="range" id="alarmLim" min="50" max="100" value="80" style="flex:1" oninput="syncAlarm(this.value)"/>
                  <strong id="alarmLbl">80%</strong>
                </div>
                <div class="row">
                  <button class="btn" onclick="apiCall('/api/phone/battery','POST',{designMah:+val('designMah'),alarmLimit:+val('alarmLim')},'phoneBatOut')">Read Battery Lab</button>
                  <button class="btn ghost" onclick="apiCall('/api/phone/status','GET',null,'phoneBatOut')">Full Specs &amp; Thermal</button>
                </div>
                <pre class="out" id="phoneBatOut">Connect Android via USB or Wireless ADB (Zero-Root / No Jailbreak) to read Real Battery Health, Charging mA/V/W, Deep Sleep &amp; App Power Drain.</pre>
              </div>
              <div class="card">
                <h3>Zero-Root UI Tweaks, Animation Slidebar &amp; Shizuku</h3>
                <div class="row" style="font-size:11px;color:#9bb8dc">
                  <span>ANIMATION SCALE</span>
                  <input type="range" id="animSlider" min="0" max="1.5" step="0.25" value="0.75" style="flex:1" oninput="document.getElementById('animLbl').textContent=this.value+'x'"/>
                  <strong id="animLbl">0.75x</strong>
                  <button class="btn" onclick="apiCall('/api/phone/tweak','POST',{kind:'animation',scale:+val('animSlider')},'phoneTweakOut')">Apply Scale</button>
                </div>
                <div class="row">
                  <select id="immMode"><option value="full">Immersive: Full</option><option value="status">Immersive: Status</option><option value="off">Immersive: Off</option></select>
                  <button class="btn ghost" onclick="apiCall('/api/phone/tweak','POST',{kind:'immersive',mode:val('immMode'),pkg:'*'},'phoneTweakOut')">Apply Immersive</button>
                  <button class="btn ghost" onclick="apiCall('/api/phone/tweak','POST',{kind:'statusbar',icons:'bluetooth,alarm_clock,nfc'},'phoneTweakOut')">Clean Status Bar</button>
                  <button class="btn ghost" onclick="apiCall('/api/phone/tweak','POST',{kind:'airplane',bt:true,wifi:true},'phoneTweakOut')">Airplane: Keep BT+WiFi</button>
                </div>
                <div class="row">
                  <select id="shizukuPkg" style="flex:1">
                    <option value="com.aistra.hail">Hail (Freeze Bloatware)</option>
                    <option value="eu.darken.sdmse">SD Maid 2/SE (Deep Clean)</option>
                    <option value="com.quinny898.app.ambientdarkmode">DarQ (Per-App Dark Mode)</option>
                  </select>
                  <button class="btn" onclick="apiCall('/api/phone/shizuku','POST',{action:'start'},'phoneTweakOut')">Start Shizuku</button>
                  <button class="btn ghost" onclick="apiCall('/api/phone/shizuku','POST',{action:'grant',package:val('shizukuPkg')},'phoneTweakOut')">Grant Perms</button>
                </div>
                <pre class="out" id="phoneTweakOut">Zero-Root / No-Jailbreak special permission engine ready.</pre>
              </div>
            </div>
          </section>

          <!-- 4. DEDICATED PHONE TERMINAL -->
          <section class="pane" id="pane-term">
            <div class="rel-strip">
              <span>RELATIONS: PHONE COMPANION &lt;-&gt; ADB SHELL &lt;-&gt; WORKSPACE FOLDERS</span>
              <div class="rel-chips"><button class="btn ghost" onclick="openTab('phone')">Related: Phone Lab</button></div>
            </div>
            <div class="card">
              <h3>Dedicated Phone Terminal &amp; Folder Manager</h3>
              <div class="row">
                <input type="text" id="termFolder" value="/sdcard/FANZi-Work" style="width:220px" placeholder="Folder path"/>
                <button class="btn ghost" onclick="apiCall('/api/terminal/mkdir','POST',{path:val('termFolder'),local:false},'termOut')">Create Folder (mkdir)</button>
                <input type="text" id="termCmd" value="echo FANZi-Uniform-Terminal-Ready && dir" style="flex:1" placeholder="Shell command..."/>
                <button class="btn" onclick="apiCall('/api/terminal/exec','POST',{cwd:val('termFolder'),cmd:val('termCmd'),local:false},'termOut')">Run Command</button>
              </div>
              <pre class="out" id="termOut">Ready — runs directly on connected Android phone via ADB (with automatic Local Workspace fallback when unplugged).</pre>
            </div>
          </section>

          <!-- 5. FILES, SMART CLEANUP, SAFE VAULT & QUICK SHARE -->
          <section class="pane" id="pane-vault">
            <div class="rel-strip">
              <span>RELATIONS: SYSTEM CLEANER &lt;-&gt; FILE MANAGER &lt;-&gt; AES-256 VAULT &lt;-&gt; OFFLINE QUICK SHARE</span>
              <div class="rel-chips"><button class="btn ghost" onclick="openTab('net')">Related: Local LAN</button></div>
            </div>
            <div class="grid">
              <div class="card">
                <h3>Smart Cleanup Cards, Unused Apps &amp; File Manager</h3>
                <div class="row">
                  <select id="fmFolder" onchange="apiCall('/api/vault/files','POST',{folder:this.value},'cleanOut')">
                    <option value="downloads">Downloads</option><option value="images">Images</option>
                    <option value="audio">Audio</option><option value="documents">Documents</option>
                  </select>
                  <button class="btn" onclick="apiCall('/api/vault/cleanup-scan','POST',{},'cleanOut')">Scan Duplicates &amp; Junk</button>
                  <button class="btn ghost" onclick="apiCall('/api/vault/unused-apps','GET',null,'cleanOut')">Unused Apps</button>
                  <button class="btn ghost" onclick="apiCall('/api/vault/files','POST',{folder:val('fmFolder')},'cleanOut')">Browse Folder</button>
                </div>
                <pre class="out" id="cleanOut">Scan storage for SHA-256 duplicates, blurry images, old screenshots, memes, and large videos.</pre>
              </div>
              <div class="card">
                <h3>AES-256-GCM Encrypted Safe Folder &amp; Offline Quick Share</h3>
                <div class="row">
                  <input type="password" id="vaultPin" value="2580" style="width:120px" placeholder="Vault PIN"/>
                  <button class="btn" onclick="apiCall('/api/vault/unlock','POST',{action:'unlock',pin:val('vaultPin')},'vaultOut')">Unlock / Init Vault</button>
                  <button class="btn ghost" onclick="apiCall('/api/vault/unlock','POST',{action:'lock'},'vaultOut')">Lock Vault</button>
                </div>
                <div class="row">
                  <button class="btn" onclick="apiCall('/api/vault/quickshare','POST',{action:'start'},'vaultOut')">Start Offline Quick Share</button>
                  <button class="btn danger" onclick="apiCall('/api/vault/quickshare','POST',{action:'stop'},'vaultOut')">Stop Quick Share</button>
                </div>
                <pre class="out" id="vaultOut">PBKDF2-SHA256 + AES-256-GCM Safe Folder &amp; Zero-Internet Peer-to-Peer Quick Share ready.</pre>
              </div>
            </div>
          </section>

          <!-- 6. BLE & IOT GATT -->
          <section class="pane" id="pane-ble">
            <div class="rel-strip">
              <span>RELATIONS: HARDWARE SENSORS &lt;-&gt; BLE 5.x GATT SERVER &lt;-&gt; ESP32 / RASPBERRY PI</span>
            </div>
            <div class="card">
              <h3>Bluetooth Low Energy (BLE) &amp; IoT GATT Debugger</h3>
              <div class="row">
                <button class="btn" onclick="apiCall('/api/ble/scan','GET',null,'bleOut')">Scan BLE Devices</button>
                <button class="btn ghost" onclick="apiCall('/api/ble/gatt','POST',{address:'ESP32-IoT'},'bleOut')">Inspect GATT</button>
                <input type="text" id="bleHex" value="AA 55 01 0F" style="width:150px" placeholder="Hex payload"/>
                <button class="btn" onclick="apiCall('/api/ble/write','POST',{address:'ESP32-IoT',payload:val('bleHex'),hex:true,write:true},'bleOut')">Write GATT Hex</button>
              </div>
              <pre class="out" id="bleOut">Scan nearby BLE peripherals, inspect raw advertising hex packets, and read/write GATT characteristics.</pre>
            </div>
          </section>

          <!-- 7. STRICT FOCUS LOCKOUT -->
          <section class="pane" id="pane-lock">
            <div class="rel-strip">
              <span>RELATIONS: TASK MANAGER PROCESS GUARD &lt;-&gt; ADB APP SUSPEND &lt;-&gt; SETTINGS LOCK</span>
            </div>
            <div class="card">
              <h3>Strict Unbypassable Focus Lockout</h3>
              <div class="row">
                <input type="text" id="lockApps" value="steam,discord" style="width:180px" placeholder="PC apps"/>
                <span style="font-size:11px;color:#9bb8dc">DURATION</span>
                <input type="range" id="lockMins" min="5" max="240" value="30" style="width:150px" oninput="syncLockMins(this.value)"/>
                <strong id="lockMinsLbl" style="width:46px;font-size:11.5px">30m</strong>
                <button class="btn danger" onclick="apiCall('/api/lockout/start','POST',{pcApps:val('lockApps'),minutes:+val('lockMins')},'lockOut')">Engage Lockout</button>
                <button class="btn ghost" onclick="apiCall('/api/lockout/status','GET',null,'lockOut')">Status</button>
              </div>
              <div class="row">
                <input type="text" id="lockPhrase" style="flex:1" placeholder="Emergency override phrase (IONITY-EMERGENCY-OVERRIDE-CONFIRM-EXIT-NOW)"/>
                <button class="btn ghost" onclick="apiCall('/api/lockout/emergency-unlock','POST',{phrase:val('lockPhrase')},'lockOut')">Emergency Unlock</button>
              </div>
              <pre class="out" id="lockOut">Tamper-sealed strict timer &amp; app blocker. Settings lock automatically while active.</pre>
            </div>
          </section>

          <!-- 8. ANTIVIRUS & SPYWARE -->
          <section class="pane" id="pane-av">
            <div class="rel-strip">
              <span>RELATIONS: SYSTEM ALERTS &lt;-&gt; THREAT INTEL REPO &lt;-&gt; PROXY &amp; HOSTS GUARD</span>
              <div class="rel-chips"><button class="btn ghost" onclick="openTab('net')">Related: Proxy &amp; DNS</button></div>
            </div>
            <div class="card">
              <h3>Antivirus · Malware · Spyware Scanner &amp; Instant Fix</h3>
              <div class="row">
                <button class="btn ghost" onclick="apiCall('/api/antivirus/update','POST',{},'avOut')">Update Threat Repo Defs</button>
                <button class="btn" onclick="apiCall('/api/antivirus/scan','POST',{},'avOut')">Run Full System + File Scan</button>
                <button class="btn danger" onclick="apiCall('/api/antivirus/fix','POST',{},'avOut')">Quarantine &amp; Instant Fix</button>
              </div>
              <pre class="out" id="avOut">Scans SHA-256 malware signatures, spyware heuristics, startup persistence, hosts file &amp; proxy hijacks.</pre>
            </div>
          </section>

          <!-- 9. SLEEP / HIBERNATE / STAY-AWAKE DETECTOR & NATIVE CLIPBOARD VIEWER -->
          <section class="pane" id="pane-clip">
            <div class="rel-strip">
              <span>RELATIONS: POWER TIMERS &lt;-&gt; STAY-AWAKE DETECTOR &lt;-&gt; NATIVE FANZi CLIPBOARD VIEWER</span>
              <div class="rel-chips"><button class="btn ghost" onclick="openTab('disp')">Related: Radios &amp; Display</button></div>
            </div>
            <div class="grid">
              <div class="card">
                <div class="eyebrow">— 01 · SLEEP, HIBERNATE &amp; STAY-AWAKE DETECTOR</div>
                <h3>AC/DC Timers, Countdown &amp; Awake Process Scan</h3>
                <div class="row">
                  <button class="btn" onclick="apiCall('/api/sys/power-awake','GET',null,'sleepOut')">Detect Stay-Awake Processes</button>
                  <button class="btn ghost" onclick="apiCall('/api/sys/power-action','POST',{action:'stay-awake',system:true,display:true},'sleepOut')">Engage Stay-Awake</button>
                  <button class="btn ghost" onclick="apiCall('/api/sys/power-action','POST',{action:'stay-awake',system:false,display:false},'sleepOut')">Release Awake</button>
                  <button class="btn ghost" onclick="apiCall('/api/sys/power-action','POST',{action:'disable-timers'},'sleepOut')">Timers Off (Never)</button>
                </div>
                <div class="row">
                  <select id="cdMode"><option value="Sleep">Sleep</option><option value="Hibernate">Hibernate</option><option value="DisplayOff">Display Off</option></select>
                  <input type="text" id="cdMins" value="30" style="width:64px"/>
                  <button class="btn" onclick="apiCall('/api/sys/power-action','POST',{action:'countdown',mode:val('cdMode'),minutes:+val('cdMins')},'sleepOut')">Start Countdown</button>
                  <button class="btn danger" onclick="apiCall('/api/sys/power-action','POST',{action:'cancel-countdown'},'sleepOut')">Cancel</button>
                </div>
                <pre class="out" id="sleepOut">Scan powercfg /requests &amp; running stay-awake processes (OBS, VLC, PowerToys Awake, Teams, Steam) or schedule Sleep/Hibernate.</pre>
              </div>
              <div class="card">
                <div class="eyebrow">— 02 · NATIVE FANZi CLIPBOARD &amp; VIEWER</div>
                <h3>Live Clipboard Viewer, History &amp; Pinned Snippets</h3>
                <div class="row">
                  <input type="text" id="clipInput" style="flex:1" placeholder="Enter snippet to save to FANZi Clipboard &amp; Windows..."/>
                  <button class="btn" onclick="apiCall('/api/sys/clipboard','POST',{action:'copy',text:val('clipInput')},'clipOut')">Copy</button>
                  <button class="btn ghost" onclick="apiCall('/api/sys/clipboard','POST',{action:'pin',text:val('clipInput')},'clipOut')">Pin</button>
                </div>
                <div class="row">
                  <button class="btn" onclick="apiCall('/api/sys/clipboard','GET',null,'clipOut')">Refresh Live Clipboard</button>
                  <button class="btn danger" onclick="apiCall('/api/sys/clipboard','POST',{action:'clear'},'clipOut')">Wipe Clipboard &amp; History</button>
                </div>
                <pre class="out" id="clipOut">Click "Refresh Live Clipboard" to view live Windows clipboard content &amp; FANZi history.</pre>
              </div>
            </div>
          </section>

          <!-- 10. WI-FI / BLUETOOTH / ALL CONNECTIONS + DISPLAY RESOLUTION & VIEWPORT SCALING -->
          <section class="pane" id="pane-disp">
            <div class="rel-strip">
              <span>RELATIONS: WIRELESS RADIOS (WI-FI / BLUETOOTH / ALL) &lt;-&gt; SCREEN RESOLUTION &lt;-&gt; WINDOWS VIEWPORT SCALE</span>
              <div class="rel-chips"><button class="btn ghost" onclick="openTab('net')">Related: Network &amp; PCAP</button></div>
            </div>
            <div class="grid">
              <div class="card">
                <div class="eyebrow">— 01 · MASTER CONNECTION SWITCHBOARD</div>
                <h3>Wi-Fi, Bluetooth, Ethernet &amp; All Connections</h3>
                <div class="row">
                  <button class="btn" onclick="apiCall('/api/sys/radios','GET',null,'radioOut')">Scan All Connections</button>
                  <button class="btn ghost" onclick="apiCall('/api/sys/radios','POST',{kind:'wifi',enable:true},'radioOut')">Wi-Fi ON</button>
                  <button class="btn ghost" onclick="apiCall('/api/sys/radios','POST',{kind:'wifi',enable:false},'radioOut')">Wi-Fi OFF</button>
                  <button class="btn ghost" onclick="apiCall('/api/sys/radios','POST',{kind:'bluetooth',enable:true},'radioOut')">BT ON</button>
                  <button class="btn ghost" onclick="apiCall('/api/sys/radios','POST',{kind:'bluetooth',enable:false},'radioOut')">BT OFF</button>
                </div>
                <div class="row">
                  <button class="btn danger" onclick="apiCall('/api/sys/radios','POST',{kind:'all',enable:false},'radioOut')">ALL Connections OFF</button>
                  <button class="btn" onclick="apiCall('/api/sys/radios','POST',{kind:'all',enable:true},'radioOut')">Restore ALL ON</button>
                </div>
                <pre class="out" id="radioOut">Click "Scan All Connections" to inspect Wi-Fi, Bluetooth, and Ethernet adapters.</pre>
              </div>
              <div class="card">
                <div class="eyebrow">— 02 · DISPLAY RESOLUTION &amp; VIEWPORT SCALING</div>
                <h3>Native Resolutions, Refresh Rates &amp; Windows DPI %</h3>
                <div class="row">
                  <button class="btn" onclick="loadDisplayModes()">Load Supported Resolutions</button>
                  <select id="resSelect" style="flex:1"><option value="">Click Load Supported Resolutions...</option></select>
                  <button class="btn ghost" onclick="applySelectedRes()">Apply Res</button>
                </div>
                <div class="row">
                  <select id="dpiSelect"><option value="100">Windows DPI: 100%</option><option value="125">125%</option><option value="150">150%</option><option value="175">175%</option><option value="200">200%</option></select>
                  <button class="btn ghost" onclick="apiCall('/api/sys/display','POST',{action:'dpi',percent:+val('dpiSelect')},'dispOut')">Set Windows DPI %</button>
                </div>
                <pre class="out" id="dispOut">Click "Load Supported Resolutions" to view hardware display modes &amp; DPI scaling, or adjust the SCALE slider in the top bar.</pre>
              </div>
            </div>
          </section>
        </div>
      </main>
    </div>
  </div>
</div>

<script>
const val = id => document.getElementById(id).value;
const relMap = {
  dash: 'RELATION: CORE DASHBOARD <-> AUTOMATED TELEMETRY',
  net: 'RELATION: NETWORK & NETLIMITER <-> WI-FI RF <-> WIRESHARK .PCAP <-> PROXY GUARD',
  phone: 'RELATION: POWER & SENSORS <-> ZERO-ROOT ADB <-> SHIZUKU BRIDGE',
  term: 'RELATION: PHONE COMPANION <-> ADB SHELL <-> WORKSPACE FOLDERS',
  vault: 'RELATION: SYSTEM CLEANER <-> AES-256 SAFE VAULT <-> OFFLINE QUICK SHARE',
  ble: 'RELATION: HARDWARE SENSORS <-> BLE 5.x GATT <-> ESP32 / RASPBERRY PI',
  lock: 'RELATION: TASK MANAGER <-> STRICT FOCUS LOCKOUT <-> SETTINGS GUARD',
  av: 'RELATION: ALERTS <-> MALWARE/SPYWARE SCANNER <-> PROXY & HOSTS FIX',
  clip: 'RELATION: POWER TIMERS <-> STAY-AWAKE DETECTOR <-> NATIVE CLIPBOARD VIEWER',
  disp: 'RELATION: WI-FI / BLUETOOTH / ALL RADIOS <-> DISPLAY RESOLUTION & SCALE'
};

function openTab(tabKey) {
  document.querySelectorAll('.folder-tab').forEach(b => b.classList.toggle('active', b.dataset.tab === tabKey));
  document.querySelectorAll('.sb-item').forEach(b => b.classList.toggle('active', b.dataset.tab === tabKey));
  document.querySelectorAll('.pane').forEach(p => p.classList.toggle('active', p.id === 'pane-' + tabKey));
  document.getElementById('activeRelTag').textContent = relMap[tabKey] || relMap.dash;
}

function toggleSidebar() {
  const sb = document.getElementById('pulloutSidebar');
  const collapsed = sb.classList.toggle('collapsed');
  document.getElementById('sbCollapseBtn').textContent = collapsed ? '▸' : '◂';
}

function toggleGroup(id, hdr) {
  const el = document.getElementById(id);
  const hidden = el.classList.toggle('hidden');
  hdr.lastElementChild.textContent = hidden ? '▸' : '▾';
}

function applySidebarFilter() {
  const f = val('sbFilter');
  document.querySelectorAll('.sb-group').forEach(g => {
    g.style.display = (f === 'all' || g.dataset.group === f) ? 'flex' : 'none';
  });
}

function syncAlarm(v) {
  document.getElementById('sbAlarmSlider').value = v;
  document.getElementById('alarmLim').value = v;
  document.getElementById('sbAlarmLbl').textContent = v + '%';
  document.getElementById('alarmLbl').textContent = v + '%';
}

function syncLockMins(v) {
  document.getElementById('sbLockSlider').value = v;
  document.getElementById('lockMins').value = v;
  document.getElementById('sbLockLbl').textContent = v + 'm';
  document.getElementById('lockMinsLbl').textContent = v + 'm';
}

let autoTimer = null;
function updateCadenceLabel() {
  document.getElementById('autoCadenceLbl').textContent = val('autoCadenceSlider') + 's';
  resetAutoTimer();
}

function updateRgbSpeed(v) {
  const n = +v;
  const shell = document.getElementById('appShell');
  const lbl = document.getElementById('rgbSpeedLbl');
  if (n <= 0) {
    shell.classList.add('rgb-paused');
    lbl.textContent = 'OFF';
    return;
  }
  shell.classList.remove('rgb-paused');
  const secs = (11.5 - n * 1.0).toFixed(1);
  document.documentElement.style.setProperty('--rgb-duration', secs + 's');
  lbl.textContent = secs + 's';
}

function updateViewportScale(pct) {
  document.getElementById('zoomLbl').textContent = pct + '%';
  document.getElementById('appShell').style.zoom = (pct / 100).toFixed(2);
}

async function loadDisplayModes() {
  const out = document.getElementById('dispOut');
  out.textContent = 'Querying Win32 hardware display modes...';
  try {
    const r = await fetch('/api/sys/display');
    const d = await r.json();
    out.textContent = JSON.stringify(d, null, 2);
    const sel = document.getElementById('resSelect');
    sel.innerHTML = '';
    (d.display?.supportedModes || []).forEach(m => {
      const opt = document.createElement('option');
      opt.value = m.width + 'x' + m.height + '@' + m.refreshHz;
      opt.textContent = m.label;
      if (m.isCurrent) opt.selected = true;
      sel.appendChild(opt);
    });
  } catch (e) { out.textContent = 'Error: ' + e.message; }
}

async function applySelectedRes() {
  const v = val('resSelect');
  if (!v) return;
  const [wh, hz] = v.split('@');
  const [w, h] = wh.split('x');
  await apiCall('/api/sys/display', 'POST', { action: 'resolution', width: +w, height: +h, hz: +hz }, 'dispOut');
}

function resetAutoTimer() {
  if (autoTimer) clearInterval(autoTimer);
  const on = document.getElementById('autoSyncToggle').checked;
  const sec = +val('autoCadenceSlider');
  if (!on) {
    document.getElementById('autoStatusLine').textContent = 'AUTO-SYNC PAUSED · Manual mode';
    return;
  }
  document.getElementById('autoStatusLine').textContent = 'AUTO-SYNC ON (' + sec + 's) · Live Telemetry Active';
  autoTimer = setInterval(loadStatus, sec * 1000);
}

async function apiCall(url, method, payload, outId) {
  const el = document.getElementById(outId);
  el.textContent = 'Running live C# backend action (' + url + ')...';
  try {
    const opts = { method, headers: { 'Content-Type': 'application/json' } };
    if (method === 'POST' && payload) opts.body = JSON.stringify(payload);
    const r = await fetch(url, opts);
    const data = await r.json();
    el.textContent = JSON.stringify(data, null, 2);
  } catch (e) {
    el.textContent = 'Error: ' + e.message;
  }
}

async function loadStatus() {
  try {
    const r = await fetch('/api/status');
    const d = await r.json();
    document.getElementById('statusOut').textContent = JSON.stringify(d, null, 2);
    document.getElementById('adbBadge').textContent = d.adbAvailable ? 'ADB: Ready' : 'ADB: Standby';
    document.getElementById('kpiAdb').textContent = d.adbAvailable ? 'ADB Ready' : 'Standby';
    document.getElementById('avBadge').textContent = 'AV Defs: ' + d.threatDefinitions;
    document.getElementById('kpiDefs').textContent = d.threatDefinitions + ' sigs';
    document.getElementById('lockBadge').textContent = d.lockoutActive ? 'LOCKED' : 'Unlocked';
    const sec = val('autoCadenceSlider');
    if (document.getElementById('autoSyncToggle').checked) {
      document.getElementById('autoStatusLine').textContent = 'AUTO-SYNC (' + sec + 's) · ' + (d.adbAvailable ? 'ADB Ready' : 'ADB Standby') + ' · ' + (d.lockoutActive ? 'LOCKED' : 'Unlocked') + ' · ' + new Date().toLocaleTimeString();
    }
  } catch (e) {
    document.getElementById('statusOut').textContent = 'Error loading status: ' + e.message;
  }
}
loadStatus();
resetAutoTimer();
</script>
</body>
</html>
""";
}
