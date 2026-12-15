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
                return new { ok = true, records = await _net.QueryDnsRecordsAsync(Str("domain", "ionity.today"), Str("type", "ALL"), ct) };
            case "/api/network/whois":
                return new { ok = true, whois = await _net.QueryWhoisAsync(Str("target", "ionity.today"), ct) };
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
<title>FANZi IO-nity v6.0.0 — Live Localhost QA Studio</title>
<style>
:root{
  --bg:#040812; --panel:#091225; --card:#0d1931; --cyan:#00f5ff; --violet:#a855f7;
  --pink:#ff2e93; --emerald:#00ffa3; --amber:#fbbf24; --text:#e8f2ff; --muted:#7ea0c9;
}
*{box-sizing:border-box}
body{
  margin:0; font-family:'Segoe UI',Inter,system-ui,sans-serif; color:var(--text);
  background:radial-gradient(circle at 12% 8%,rgba(0,245,255,.14),transparent 36%),
             radial-gradient(circle at 86% 12%,rgba(168,85,247,.16),transparent 40%),
             radial-gradient(circle at 50% 90%,rgba(255,46,147,.10),transparent 42%),
             #040812;
  min-height:100vh; padding:12px;
}
/* Neon RGB glowing application outer frame */
.app-shell{
  position:relative; border-radius:18px; padding:2px;
  background:linear-gradient(125deg,#00f5ff,#3b82f6,#a855f7,#ff2e93,#00ffa3);
  box-shadow:0 0 28px rgba(0,245,255,.32), 0 0 54px rgba(168,85,247,.22);
}
.app-inner{
  background:linear-gradient(180deg,rgba(7,14,29,.96),rgba(4,9,20,.98));
  border-radius:16px; padding:16px 20px 22px; min-height:calc(100vh - 28px);
}
.topbar{
  display:flex; align-items:center; justify-content:space-between; flex-wrap:wrap; gap:12px;
  padding-bottom:14px; border-bottom:1px solid rgba(56,189,248,.22);
}
.brand{display:flex; align-items:center; gap:12px}
.logo-orb{
  width:46px; height:46px; border-radius:14px; display:grid; place-items:center;
  font-weight:900; font-size:20px; color:#fff;
  background:linear-gradient(135deg,#00f5ff,#3b82f6 52%,#a855f7);
  box-shadow:0 0 20px rgba(0,245,255,.55);
}
.brand h1{margin:0; font-size:20px; letter-spacing:.6px; background:linear-gradient(90deg,#fff,#67e8f9,#c084fc); -webkit-background-clip:text; -webkit-text-fill-color:transparent}
.brand small{color:var(--muted); font-size:11px; letter-spacing:1.1px; text-transform:uppercase}
.badges{display:flex; gap:8px; flex-wrap:wrap}
.pill{
  padding:5px 11px; border-radius:999px; font-size:11px; font-weight:700;
  background:rgba(15,31,59,.9); border:1px solid rgba(56,189,248,.35); color:#a5f3fc;
}
.pill.live{border-color:var(--emerald); color:var(--emerald); box-shadow:0 0 12px rgba(0,255,163,.25)}

/* ═══ 3D PHYSICAL STEPPING-FORWARD FOLDER TABS ═══ */
.folder-deck{
  display:flex; align-items:flex-end; flex-wrap:wrap; gap:4px; margin-top:14px; padding:8px 8px 0;
  overflow:visible; perspective:900px;
}
.folder-tab{
  position:relative; cursor:pointer; user-select:none; border:none; outline:none;
  padding:9px 12px 9px 11px; font-weight:800; font-size:11.6px; color:#8eb0da;
  background:linear-gradient(180deg,#11203d 0%,#0a1429 100%);
  border-top:2px solid #264272; border-left:1px solid #223b68; border-right:1px solid #1b3157;
  border-radius:11px 19px 0 0;
  transform:translateY(5px) scale(.97);
  box-shadow:inset 0 1px 0 rgba(255,255,255,.12), 0 -2px 8px rgba(0,0,0,.45);
  transition:all .2s cubic-bezier(.22,1,.36,1);
  white-space:nowrap;
  z-index:1;
}
.folder-tab::before{
  content:''; position:absolute; top:0; left:8px; right:16px; height:3px; border-radius:0 0 4px 4px;
  background:rgba(96,165,250,.35); transition:all .2s;
}
.folder-tab:hover{
  color:#e2f1ff; transform:translateY(1px) scale(.99);
  background:linear-gradient(180deg,#19315c 0%,#0f1f3d 100%);
  border-top-color:#38bdf8;
}
.folder-tab.active{
  color:#ffffff; z-index:20;
  padding:11px 14px 11px 13px;
  transform:translateY(0px) scale(1.03);
  background:linear-gradient(180deg,#1d3d73 0%,#0f2245 55%,#0b1730 100%);
  border-top:3px solid var(--cyan);
  border-left:1.5px solid rgba(0,245,255,.65);
  border-right:1.5px solid rgba(168,85,247,.65);
  box-shadow:0 -8px 24px rgba(0,245,255,.32), 0 -2px 14px rgba(168,85,247,.32), inset 0 1px 0 rgba(255,255,255,.45);
  margin-bottom:-2px;
}
.folder-tab.active::before{
  height:4px; left:6px; right:14px;
  background:linear-gradient(90deg,#00f5ff,#a855f7,#ff2e93);
  box-shadow:0 0 12px #00f5ff;
}

/* Folder Body Container fused directly under active 3D folder tab */
.folder-body{
  position:relative; z-index:10;
  background:linear-gradient(180deg,#0b1730 0%,#071022 100%);
  border:1.5px solid rgba(0,245,255,.38);
  border-radius:0 16px 16px 16px;
  padding:18px;
  box-shadow:0 16px 40px rgba(0,0,0,.55), inset 0 1px 0 rgba(0,245,255,.25);
}
.pane{display:none}
.pane.active{display:block; animation:fadeStep .2s ease}
@keyframes fadeStep{from{opacity:.4;transform:translateY(6px)}to{opacity:1;transform:none}}

.grid{display:grid; grid-template-columns:repeat(auto-fit,minmax(320px,1fr)); gap:14px}
.card{
  position:relative; overflow:hidden;
  background:linear-gradient(180deg,rgba(17,32,62,.88),rgba(9,19,38,.94));
  border:1px solid rgba(74,132,226,.32); border-radius:14px; padding:15px;
  box-shadow:0 10px 26px rgba(0,0,0,.38), inset 0 1px 0 rgba(255,255,255,.12);
}
.card::before{
  content:''; position:absolute; top:0; left:0; right:0; height:2.5px;
  background:linear-gradient(90deg,var(--cyan),var(--violet),var(--pink));
}
.card h3{margin:0 0 8px; font-size:14px; letter-spacing:.5px; color:#e0f2fe; display:flex; justify-content:space-between; align-items:center}
.row{display:flex; gap:8px; flex-wrap:wrap; align-items:center; margin-bottom:10px}
input,select{
  background:#060e1f; color:#e8f2ff; border:1px solid #264373; border-radius:9px;
  padding:7px 10px; font-size:12.5px; outline:none;
}
input:focus,select:focus{border-color:var(--cyan); box-shadow:0 0 0 2px rgba(0,245,255,.18)}
button.btn{
  cursor:pointer; border:none; border-radius:9px; padding:8px 13px; font-weight:700; font-size:12px;
  color:#fff; background:linear-gradient(135deg,#2563eb,#7c3aed);
  box-shadow:0 4px 14px rgba(37,99,235,.35); transition:transform .12s,filter .15s;
}
button.btn:hover{filter:brightness(1.16); transform:translateY(-1px)}
button.btn.cyan{background:linear-gradient(135deg,#0891b2,#2563eb)}
button.btn.emerald{background:linear-gradient(135deg,#059669,#0d9488)}
button.btn.danger{background:linear-gradient(135deg,#dc2626,#be123c)}
button.btn.ghost{background:#112242; border:1px solid #2d4d82; box-shadow:none}
pre.out{
  background:#040a16; border:1px solid #1b3159; border-radius:10px; padding:11px;
  font-family:'Cascadia Code',Consolas,monospace; font-size:11.5px; color:#a5f3fc;
  max-height:260px; overflow:auto; white-space:pre-wrap; margin:8px 0 0;
}
.kpi-row{display:grid; grid-template-columns:repeat(auto-fit,minmax(150px,1fr)); gap:10px; margin-bottom:14px}
.kpi{
  background:rgba(7,16,34,.92); border:1px solid rgba(56,189,248,.28); border-radius:12px; padding:11px 13px;
}
.kpi .lbl{font-size:10px; font-weight:800; letter-spacing:1.2px; color:var(--muted); text-transform:uppercase}
.kpi .val{font-size:20px; font-weight:900; margin-top:3px; color:#fff}
.kpi .sub{font-size:11px; color:var(--emerald)}
</style>
</head>
<body>
<div class="app-shell">
  <div class="app-inner">
    <div class="topbar">
      <div class="brand">
        <div class="logo-orb">⚡</div>
        <div>
          <h1>FANZi by IONITY — v6.0.0 OMNI QA CONSOLE</h1>
          <small>3D Stepping-Forward Folder Deck · Proprietary Software © Ionity Global (Pty) Ltd</small>
        </div>
      </div>
      <div class="badges">
        <span class="pill live" id="liveBadge">● LIVE localhost:__QA_PORT__</span>
        <span class="pill" id="adbBadge">ADB: Checking…</span>
        <span class="pill" id="avBadge">AV Defs: …</span>
        <span class="pill" id="lockBadge">Lockout: …</span>
      </div>
    </div>

    <!-- 3D PHYSICAL STEPPING-FORWARD FOLDER TABS -->
    <div class="folder-deck" id="folderDeck">
      <button class="folder-tab active" data-tab="dash">📊 Dashboard &amp; Visuals</button>
      <button class="folder-tab" data-tab="net">📡 Net · Wi-Fi · DNS · PCAP</button>
      <button class="folder-tab" data-tab="phone">📱 Phone · Battery · Shizuku</button>
      <button class="folder-tab" data-tab="term">💻 Phone Terminal</button>
      <button class="folder-tab" data-tab="vault">🔐 Files · Safe Vault · Share</button>
      <button class="folder-tab" data-tab="ble">📶 BLE &amp; IoT GATT</button>
      <button class="folder-tab" data-tab="lock">🔒 Strict Lockout</button>
      <button class="folder-tab" data-tab="av">🛡 Antivirus &amp; Proxy</button>
    </div>

    <div class="folder-body">
      <!-- 1. DASHBOARD -->
      <section class="pane active" id="pane-dash">
        <div class="kpi-row" id="dashKpis">
          <div class="kpi"><div class="lbl">BUILD VERSION</div><div class="val">v6.0.0</div><div class="sub">Omni Cyber-Folder</div></div>
          <div class="kpi"><div class="lbl">QA SERVER</div><div class="val">127.0.0.1:__QA_PORT__</div><div class="sub">Real C# Backend Active</div></div>
          <div class="kpi"><div class="lbl">ANDROID BRIDGE</div><div class="val" id="kpiAdb">Checking…</div><div class="sub">Zero-Root / No Jailbreak</div></div>
          <div class="kpi"><div class="lbl">THREAT ENGINE</div><div class="val" id="kpiDefs">…</div><div class="sub">Malware + Spyware + Proxy</div></div>
        </div>
        <div class="grid">
          <div class="card">
            <h3>✨ Live v6.0.0 System Status <button class="btn cyan" onclick="loadStatus()">↻ Refresh</button></h3>
            <pre class="out" id="statusOut">Loading live telemetry…</pre>
          </div>
          <div class="card">
            <h3>🗂 3D Folder Architecture &amp; Quick Jump</h3>
            <p style="font-size:12.5px;color:#9fc0e6;line-height:1.55">
              Every top tab is a <strong>3D physical folder stepping forward</strong> with neon cyan-violet-magenta rim lighting fused straight into the active workspace below. Click any folder tab above to test real live backend actions: Wi-Fi dBm &amp; Dead-Zone Analyzer, Multi-Hop Traceroute, DNS/WHOIS/Port Scan, Wireshark <code>.pcap</code> Export, Non-Root Android Battery/Shizuku Tweaker, Phone Terminal, AES-256-GCM Safe Vault, Offline Quick Share, BLE GATT Debugger, Strict Lockout, and Antivirus/Spyware Instant Fix.
            </p>
          </div>
        </div>
      </section>

      <!-- 2. NETWORK, WI-FI, DNS, PCAP, RSS -->
      <section class="pane" id="pane-net">
        <div class="grid">
          <div class="card">
            <h3>📶 Wi-Fi Signal (dBm), Congestion &amp; Dead-Zone <button class="btn cyan" onclick="apiCall('/api/network/wifi','GET',null,'wifiOut')">Scan Wi-Fi</button></h3>
            <pre class="out" id="wifiOut">Click "Scan Wi-Fi" to measure live dBm, channel overlap &amp; router placement advice.</pre>
          </div>
          <div class="card">
            <h3>🌐 Traceroute · DNS (A/AAAA/MX/TXT) · WHOIS · Ports</h3>
            <div class="row">
              <input id="netTarget" value="ionity.today" style="flex:1" placeholder="domain or IP"/>
              <button class="btn" onclick="apiCall('/api/network/dns','POST',{domain:val('netTarget'),type:'ALL'},'dnsOut')">DNS Records</button>
              <button class="btn cyan" onclick="apiCall('/api/network/whois','POST',{target:val('netTarget')},'dnsOut')">WHOIS</button>
              <button class="btn emerald" onclick="apiCall('/api/network/traceroute','POST',{host:'8.8.8.8',maxHops:10},'dnsOut')">Traceroute</button>
              <button class="btn ghost" onclick="apiCall('/api/network/ports','POST',{host:'127.0.0.1',udp:true},'dnsOut')">Port Scan</button>
            </div>
            <pre class="out" id="dnsOut">Run DNS, WHOIS, Traceroute, or TCP/UDP Port Scan…</pre>
          </div>
          <div class="card">
            <h3>🦈 Outbound App Traffic Inspector &amp; Wireshark .pcap Export</h3>
            <div class="row">
              <button class="btn cyan" onclick="apiCall('/api/network/connections','GET',null,'pcapOut')">Inspect App Connections</button>
              <button class="btn emerald" onclick="apiCall('/api/network/pcap','POST',{},'pcapOut')">⬇ Export Wireshark .pcap</button>
            </div>
            <pre class="out" id="pcapOut">Inspect real-time outbound process flows or export standards-compliant Wireshark .pcap.</pre>
          </div>
          <div class="card">
            <h3>📰 RSS Threat Scanner &amp; Proxy / Secure DNS</h3>
            <div class="row">
              <button class="btn" onclick="apiCall('/api/network/rss','POST',{url:'https://www.cisa.gov/cybersecurity-advisories/all.xml'},'rssOut')">Scan CISA RSS</button>
              <button class="btn cyan" onclick="apiCall('/api/network/proxy','GET',null,'rssOut')">Inspect Proxy/DNS</button>
              <button class="btn danger" onclick="apiCall('/api/network/proxy','POST',{action:'reset-proxy'},'rssOut')">Reset Hijacked Proxy</button>
            </div>
            <pre class="out" id="rssOut">Scan live threat RSS feeds or audit Windows Proxy &amp; DNS settings.</pre>
          </div>
        </div>
      </section>

      <!-- 3. PHONE, BATTERY LAB & SHIZUKU -->
      <section class="pane" id="pane-phone">
        <div class="grid">
          <div class="card">
            <h3>🔋 Phone Battery Lab (Real mAh Health · Drain · Deep Sleep · 80% Alarm)</h3>
            <div class="row">
              <input id="designMah" value="5000" style="width:95px" title="Factory mAh"/>
              <input id="alarmLim" value="80" style="width:70px" title="Charge Alarm %"/>
              <button class="btn emerald" onclick="apiCall('/api/phone/battery','POST',{designMah:+val('designMah'),alarmLimit:+val('alarmLim')},'phoneBatOut')">Read Battery Lab</button>
              <button class="btn cyan" onclick="apiCall('/api/phone/status','GET',null,'phoneBatOut')">Full Specs &amp; Thermal</button>
            </div>
            <pre class="out" id="phoneBatOut">Connect Android via USB or Wireless ADB (Zero-Root / No Jailbreak) and read Real Battery Health, Charging mA/V/W, Deep Sleep &amp; App Power Drain.</pre>
          </div>
          <div class="card">
            <h3>⚙ Zero-Root Phone UI, Developer Tweaks &amp; Shizuku Superpowers</h3>
            <div class="row">
              <button class="btn" onclick="apiCall('/api/phone/tweak','POST',{kind:'statusbar',icons:'bluetooth,alarm_clock,nfc'},'phoneTweakOut')">Hide Cluttered Status Icons</button>
              <button class="btn ghost" onclick="apiCall('/api/phone/tweak','POST',{kind:'statusbar',icons:''},'phoneTweakOut')">Restore Status Icons</button>
            </div>
            <div class="row">
              <button class="btn cyan" onclick="apiCall('/api/phone/tweak','POST',{kind:'immersive',mode:'full',pkg:'*'},'phoneTweakOut')">Force Full-Screen Immersive</button>
              <button class="btn ghost" onclick="apiCall('/api/phone/tweak','POST',{kind:'airplane',bt:true,wifi:true},'phoneTweakOut')">Airplane: Keep BT+WiFi</button>
            </div>
            <div class="row">
              <button class="btn" onclick="apiCall('/api/phone/tweak','POST',{kind:'animation',scale:0.75},'phoneTweakOut')">Anim 0.75x</button>
              <button class="btn" onclick="apiCall('/api/phone/tweak','POST',{kind:'animation',scale:0.25},'phoneTweakOut')">Anim 0.25x</button>
              <button class="btn emerald" onclick="apiCall('/api/phone/shizuku','POST',{action:'start'},'phoneTweakOut')">⚡ Start Shizuku (ADB)</button>
              <button class="btn cyan" onclick="apiCall('/api/phone/shizuku','POST',{action:'grant',package:'com.aistra.hail'},'phoneTweakOut')">Grant Hail/SD Maid/DarQ</button>
            </div>
            <pre class="out" id="phoneTweakOut">Zero-Root / No-Jailbreak special permission engine ready.</pre>
          </div>
        </div>
      </section>

      <!-- 4. DEDICATED PHONE TERMINAL -->
      <section class="pane" id="pane-term">
        <div class="card">
          <h3>💻 Dedicated Phone Terminal (Create &amp; Run From Any Working Folder)</h3>
          <div class="row">
            <input id="termFolder" value="/sdcard/FANZi-Work" style="width:240px" placeholder="Working folder"/>
            <button class="btn emerald" onclick="apiCall('/api/terminal/mkdir','POST',{path:val('termFolder'),local:false},'termOut')">📁 Create Folder (mkdir)</button>
            <input id="termCmd" value="echo FANZi-Phone-Terminal-Ready && dir" style="flex:1" placeholder="Shell command…"/>
            <button class="btn cyan" onclick="apiCall('/api/terminal/exec','POST',{cwd:val('termFolder'),cmd:val('termCmd'),local:false},'termOut')">▶ Run Command</button>
          </div>
          <pre class="out" id="termOut">Ready — runs directly on connected Android phone via ADB (with automatic Local Workspace Sandbox fallback when phone is unplugged).</pre>
        </div>
      </section>

      <!-- 5. FILES, SMART CLEANUP, SAFE VAULT & QUICK SHARE -->
      <section class="pane" id="pane-vault">
        <div class="grid">
          <div class="card">
            <h3>🧹 Smart Junk / Duplicate Cards &amp; Unused Apps</h3>
            <div class="row">
              <button class="btn cyan" onclick="apiCall('/api/vault/cleanup-scan','POST',{},'cleanOut')">Scan Duplicates · Memes · Videos</button>
              <button class="btn" onclick="apiCall('/api/vault/unused-apps','GET',null,'cleanOut')">Find Unused Apps</button>
              <button class="btn ghost" onclick="apiCall('/api/vault/files','POST',{folder:'downloads'},'cleanOut')">Browse Downloads</button>
            </div>
            <pre class="out" id="cleanOut">Scan storage for SHA-256 duplicates, blurry images, old screenshots, memes, and large videos.</pre>
          </div>
          <div class="card">
            <h3>🔐 AES-256-GCM Encrypted Safe Folder &amp; Offline Quick Share</h3>
            <div class="row">
              <input id="vaultPin" type="password" value="2580" style="width:120px" placeholder="Vault PIN"/>
              <button class="btn emerald" onclick="apiCall('/api/vault/unlock','POST',{action:'unlock',pin:val('vaultPin')},'vaultOut')">🔓 Unlock / Init Safe Folder</button>
              <button class="btn ghost" onclick="apiCall('/api/vault/unlock','POST',{action:'lock'},'vaultOut')">🔒 Lock</button>
            </div>
            <div class="row">
              <button class="btn cyan" onclick="apiCall('/api/vault/quickshare','POST',{action:'start'},'vaultOut')">📡 Start Offline Wi-Fi Quick Share</button>
              <button class="btn danger" onclick="apiCall('/api/vault/quickshare','POST',{action:'stop'},'vaultOut')">Stop Quick Share</button>
            </div>
            <pre class="out" id="vaultOut">PBKDF2-SHA256 + AES-256-GCM Safe Folder &amp; Zero-Internet Peer-to-Peer Quick Share ready.</pre>
          </div>
        </div>
      </section>

      <!-- 6. BLE & IOT GATT -->
      <section class="pane" id="pane-ble">
        <div class="card">
          <h3>📶 Bluetooth Low Energy (BLE) &amp; IoT GATT Server Debugger (ESP32 / Raspberry Pi)</h3>
          <div class="row">
            <button class="btn cyan" onclick="apiCall('/api/ble/scan','GET',null,'bleOut')">Scan BLE Devices &amp; Adv Packets</button>
            <button class="btn" onclick="apiCall('/api/ble/gatt','POST',{address:'ESP32-IoT'},'bleOut')">Inspect GATT Services</button>
            <input id="bleHex" value="AA 55 01 0F" style="width:150px" placeholder="Hex payload"/>
            <button class="btn emerald" onclick="apiCall('/api/ble/write','POST',{address:'ESP32-IoT',payload:val('bleHex'),hex:true,write:true},'bleOut')">Write GATT Hex</button>
          </div>
          <pre class="out" id="bleOut">Scan nearby BLE peripherals, inspect raw advertising hex packets, and read/write GATT characteristics.</pre>
        </div>
      </section>

      <!-- 7. STRICT FOCUS LOCKOUT -->
      <section class="pane" id="pane-lock">
        <div class="card">
          <h3>🔒 Strict Unbypassable Focus Lockout</h3>
          <div class="row">
            <input id="lockApps" value="steam,discord" style="width:180px" placeholder="PC apps"/>
            <input id="lockMins" value="25" style="width:70px" placeholder="Mins"/>
            <button class="btn danger" onclick="apiCall('/api/lockout/start','POST',{pcApps:val('lockApps'),minutes:+val('lockMins')},'lockOut')">🔒 Engage Lockout</button>
            <button class="btn ghost" onclick="apiCall('/api/lockout/status','GET',null,'lockOut')">Check State</button>
          </div>
          <div class="row">
            <input id="lockPhrase" style="flex:1" placeholder="Emergency override phrase (IONITY-EMERGENCY-OVERRIDE-CONFIRM-EXIT-NOW)"/>
            <button class="btn cyan" onclick="apiCall('/api/lockout/emergency-unlock','POST',{phrase:val('lockPhrase')},'lockOut')">Emergency Unlock</button>
          </div>
          <pre class="out" id="lockOut">Tamper-sealed strict timer &amp; app blocker. Settings lock automatically while active.</pre>
        </div>
      </section>

      <!-- 8. ANTIVIRUS & SPYWARE -->
      <section class="pane" id="pane-av">
        <div class="card">
          <h3>🛡 Antivirus · Malware · Spyware Scanner &amp; Instant Fix</h3>
          <div class="row">
            <button class="btn cyan" onclick="apiCall('/api/antivirus/update','POST',{},'avOut')">⬇ Update Threat Repo Defs</button>
            <button class="btn emerald" onclick="apiCall('/api/antivirus/scan','POST',{},'avOut')">🔍 Run Full System + File Scan</button>
            <button class="btn danger" onclick="apiCall('/api/antivirus/fix','POST',{},'avOut')">⚡ Quarantine &amp; Instant Fix</button>
          </div>
          <pre class="out" id="avOut">Scans SHA-256 malware signatures, spyware heuristics, startup persistence, hosts file &amp; proxy hijacks.</pre>
        </div>
      </section>
    </div>
  </div>
</div>

<script>
const val = id => document.getElementById(id).value;
document.querySelectorAll('.folder-tab').forEach(btn => {
  btn.addEventListener('click', () => {
    document.querySelectorAll('.folder-tab').forEach(b => b.classList.remove('active'));
    document.querySelectorAll('.pane').forEach(p => p.classList.remove('active'));
    btn.classList.add('active');
    document.getElementById('pane-' + btn.dataset.tab).classList.add('active');
  });
});

async function apiCall(url, method, payload, outId) {
  const el = document.getElementById(outId);
  el.textContent = 'Running live C# backend action (' + url + ')…';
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
    document.getElementById('adbBadge').textContent = d.adbAvailable ? 'ADB: Ready' : 'ADB: Not Found';
    document.getElementById('kpiAdb').textContent = d.adbAvailable ? 'ADB Ready' : 'Offline';
    document.getElementById('avBadge').textContent = 'AV Defs: ' + d.threatDefinitions;
    document.getElementById('kpiDefs').textContent = d.threatDefinitions + ' sigs';
    document.getElementById('lockBadge').textContent = d.lockoutActive ? '🔒 LOCKED' : '🔓 Unlocked';
  } catch (e) {
    document.getElementById('statusOut').textContent = 'Error loading status: ' + e.message;
  }
}
loadStatus();
</script>
</body>
</html>
""";
}
