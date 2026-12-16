using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

/// <summary>
/// Embedded Localhost QA Server (http://127.0.0.1:5188/).
/// Uses TcpListener on Loopback so it requires ZERO Windows HTTP URLACL admin rights,
/// works both standalone (--qa-server) and embedded in the desktop app, and exposes a live
/// Classic FANZi Sapphire-Glass Web Studio backed by all real C# services.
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
                var (ramUsedGb, ramTotalGb, ramPct) = GetMemorySnapshot();
                var dispOverview = _sysHub.GetDisplayOverview();
                int health = Math.Clamp(100 - Math.Max(0, (int)Math.Round(ramPct - 55) / 2), 62, 100);
                return new
                {
                    ok = true,
                    product = AppVersion.ProductTitle,
                    version = AppVersion.Display,
                    owner = "Ionity Global (Pty) Ltd — Proprietary (NOT Open Source)",
                    machine = Environment.MachineName,
                    os = Environment.OSVersion.VersionString,
                    cpuCores = Environment.ProcessorCount,
                    ramUsedGb = Math.Round(ramUsedGb, 1),
                    ramTotalGb = Math.Round(ramTotalGb, 1),
                    ramPct = Math.Round(ramPct, 0),
                    resolutionLabel = dispOverview.CurrentMode.Label,
                    windowsDpiPercent = dispOverview.WindowsDpiPercent,
                    healthScore = health,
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

            // ── SLEEP / HIBERNATE / STAY-AWAKE DETECTOR ──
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

            // ── NATIVE FANZi CLIPBOARD & LIVE VIEWER ──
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
                    if (cAct == "pin-toggle")
                    {
                        _sysHub.TogglePinClip(Str("id", ""));
                        return new { ok = true, clipboard = _sysHub.PollClipboardSnapshot() };
                    }
                    if (cAct == "delete")
                    {
                        _sysHub.DeleteClip(Str("id", ""));
                        return new { ok = true, clipboard = _sysHub.PollClipboardSnapshot() };
                    }
                    if (cAct == "clear")
                    {
                        var r = _sysHub.ClearSystemAndHistoryClipboard(true);
                        return new { ok = r.Ok, message = r.Message, clipboard = _sysHub.PollClipboardSnapshot() };
                    }
                }
                return new { ok = true, clipboard = _sysHub.PollClipboardSnapshot() };

            // ── WI-FI / BLUETOOTH / ALL CONNECTIONS ──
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

            // ── SCREEN RESOLUTION & WINDOWS VIEWPORT SCALING ──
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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private static (double UsedGb, double TotalGb, double Percent) GetMemorySnapshot()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var st = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (GlobalMemoryStatusEx(ref st) && st.ullTotalPhys > 0)
                {
                    double total = st.ullTotalPhys / (1024.0 * 1024 * 1024);
                    double used = (st.ullTotalPhys - st.ullAvailPhys) / (1024.0 * 1024 * 1024);
                    return (used, total, st.dwMemoryLoad);
                }
            }
        }
        catch { }
        var gc = GC.GetGCMemoryInfo();
        double fallbackTotal = Math.Max(8.0, gc.TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024));
        return (fallbackTotal * 0.42, fallbackTotal, 42);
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

    private static string BuildQaHtml(int port) =>
        QaHtmlTemplate
            .Replace("__QA_PORT__", port.ToString())
            .Replace("__APP_VERSION__", AppVersion.Display);

    private const string QaHtmlTemplate = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8"/>
<meta name="viewport" content="width=device-width,initial-scale=1"/>
<title>FANZi IO-nity v__APP_VERSION__ — Sapphire-Glass Thermal &amp; System Studio</title>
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
@keyframes livePulse{
  0%,100%{opacity:1;transform:scale(1)}
  50%{opacity:.55;transform:scale(.9)}
}
:root{
  --bg0:#04070E; --bg1:#080E1B; --surface:#0D1628; --surface-alt:#0A1222;
  --border:#1E3154; --border-bright:#385A8E;
  --accent:#2563EB; --accent-hover:#3B82F6; --accent-soft:#60A5FA;
  --violet:#7C3AED; --cyan:#22D3EE; --sky:#38BDF8;
  --text:#F0F6FF; --text-sec:#A6C4E6; --muted:#7292B8; --dim:#507096;
  --success:#22C55E; --ai:#34D399; --danger:#EF4444;
  --rgb-duration:4s;
}
*{box-sizing:border-box}
body{
  margin:0; font-family:'Segoe UI',Inter,system-ui,sans-serif; color:var(--text);
  background:
    radial-gradient(circle at 14% 10%, rgba(37,99,235,.22), transparent 46%),
    radial-gradient(circle at 86% 14%, rgba(124,58,237,.18), transparent 44%),
    radial-gradient(circle at 52% 92%, rgba(6,182,212,.12), transparent 48%),
    radial-gradient(rgba(96,165,250,.11) 1px, transparent 1px) 0 0 / 28px 28px,
    var(--bg0);
  min-height:100vh; padding:12px;
}
/* Continuously moving neon RGB perimeter edge matching Desktop NeonRgbEdgeFrame */
.app-shell{
  position:relative; z-index:1; border-radius:14px; padding:2px;
  background:conic-gradient(from var(--rgb-angle) at 50% 50%,
    #00f5ff 0deg, #3b82f6 72deg, #a855f7 144deg, #ff2e93 216deg, #00ffa3 288deg, #00f5ff 360deg);
  animation:rgbPerimeterSpin var(--rgb-duration) linear infinite;
  box-shadow:0 18px 50px rgba(0,0,0,.65);
}
.app-shell::before{
  content:''; position:absolute; inset:-2px; z-index:-1; border-radius:15px;
  background:conic-gradient(from var(--rgb-angle) at 50% 50%,
    #00f5ff 0deg, #3b82f6 72deg, #a855f7 144deg, #ff2e93 216deg, #00ffa3 288deg, #00f5ff 360deg);
  filter:blur(12px); opacity:.45; pointer-events:none;
  animation:rgbPerimeterSpin var(--rgb-duration) linear infinite;
}
.app-shell.rgb-paused, .app-shell.rgb-paused::before{animation-play-state:paused}
@media (prefers-reduced-motion:reduce){
  .app-shell, .app-shell::before{animation:none}
}
.app-inner{
  background:linear-gradient(180deg, rgba(8,14,27,.97), rgba(4,7,14,.99));
  border-radius:12px; padding:14px 18px 18px; min-height:calc(100vh - 28px);
  display:flex; flex-direction:column; gap:12px;
}
.ico{width:14px; height:14px; stroke:currentColor; fill:none; stroke-width:1.9; stroke-linecap:round; stroke-linejoin:round; flex:0 0 auto}

/* ═══ CLASSIC FANZi TITLEBAR ═══ */
.titlebar{
  display:flex; align-items:center; justify-content:space-between; flex-wrap:wrap; gap:12px;
  padding-bottom:10px;
  border-bottom:1px solid rgba(56,189,248,.18);
}
.brand{display:flex; align-items:center; gap:11px}
.logo-halo{
  width:42px; height:42px; border-radius:12px; display:grid; place-items:center;
  background:linear-gradient(135deg, rgba(37,99,235,.32), rgba(124,58,237,.28), rgba(6,182,212,.25));
  border:1px solid rgba(96,165,250,.45);
  box-shadow:0 0 22px rgba(37,99,235,.45), inset 0 1px 0 rgba(255,255,255,.22);
  color:#E8F4FF;
}
.brand-title{
  margin:0; font-size:17px; font-weight:900; letter-spacing:.4px;
  background:linear-gradient(95deg,#60A5FA 0%,#A78BFA 50%,#22D3EE 100%);
  -webkit-background-clip:text; -webkit-text-fill-color:transparent;
}
.ver-chip{
  padding:2px 8px; border-radius:7px; font-size:10.5px; font-weight:800;
  background:#121E36; border:1px solid #233960; color:#7A9EC8;
}
.center-beacon{
  display:flex; align-items:center; gap:8px; font-size:10.5px; font-weight:800;
  letter-spacing:2px; color:#5C82AD; text-transform:uppercase;
}
.dot-live{
  width:7px; height:7px; border-radius:50%; background:#38BDF8;
  box-shadow:0 0 10px #38BDF8; animation:livePulse 2.4s ease-in-out infinite;
}
.dot-green{
  width:7px; height:7px; border-radius:50%; background:#34D399;
  box-shadow:0 0 9px #34D399;
}
.title-right{display:flex; align-items:center; gap:8px; flex-wrap:wrap}
.pill-link{
  display:inline-flex; align-items:center; gap:5px; padding:4px 10px; border-radius:14px;
  font-size:11px; font-weight:700; text-decoration:none;
  background:rgba(15,27,48,.85); border:1px solid #233C68; color:#60A5FA;
  transition:.15s;
}
.pill-link:hover{border-color:#38BDF8; color:#FFF; background:#14284B}
.mini-ctrl{
  display:inline-flex; align-items:center; gap:6px; padding:4px 10px; border-radius:14px;
  background:rgba(12,23,43,.85); border:1px solid #1E3154; font-size:10.5px; font-weight:700; color:var(--text-sec);
}
.mini-ctrl input[type=range]{width:66px; accent-color:#38BDF8; cursor:pointer; margin:0}

/* ═══ CLASSIC 7-TILE SAPPHIRE-GLASS HUD STRIP (Matches MainWindow.axaml) ═══ */
.hud-strip{
  background:linear-gradient(135deg, rgba(13,23,43,.94), rgba(8,16,32,.95), rgba(11,19,38,.94));
  border:1px solid rgba(56,90,142,.48); border-radius:18px; padding:12px 14px;
  box-shadow:0 10px 30px rgba(0,0,0,.45), inset 0 1px 0 rgba(255,255,255,.14);
  display:flex; flex-direction:column; gap:10px;
}
.hud-grid{
  display:grid; grid-template-columns:repeat(7, minmax(0,1fr)) auto; gap:8px; align-items:stretch;
}
@media (max-width:1040px){.hud-grid{grid-template-columns:repeat(4, minmax(0,1fr))}}
.hud-tile{
  background:linear-gradient(180deg, rgba(18,32,56,.82), rgba(10,19,36,.88));
  border:1px solid #1C3156; border-radius:12px; padding:9px 11px;
  display:flex; flex-direction:column; gap:3px; min-width:0;
}
.hud-lbl{font-size:9.5px; font-weight:800; letter-spacing:1.1px; color:var(--muted); text-transform:uppercase}
.hud-val{font-size:15px; font-weight:900; color:var(--text); white-space:nowrap; overflow:hidden; text-overflow:ellipsis}
.hud-sub{font-size:10px; color:var(--text-sec); white-space:nowrap; overflow:hidden; text-overflow:ellipsis}
.hud-bar{height:4px; border-radius:99px; background:#071020; overflow:hidden; margin-top:2px}
.hud-bar > i{display:block; height:100%; border-radius:99px; background:linear-gradient(90deg,#2563EB,#38BDF8,#22D3EE); transition:width .4s ease}
.hud-refresh{
  width:42px; border-radius:12px; border:1px solid rgba(96,165,250,.45); cursor:pointer;
  background:linear-gradient(135deg,#2563EB,#3B82F6,#0EA5E9); color:#FFF; font-size:18px; font-weight:900;
  box-shadow:0 4px 16px rgba(37,99,235,.4); transition:.15s;
}
.hud-refresh:hover{filter:brightness(1.12); transform:translateY(-1px)}

.hud-row2{
  display:flex; align-items:center; justify-content:space-between; gap:10px; flex-wrap:wrap;
}
.profile-row{display:flex; align-items:center; gap:6px; flex-wrap:wrap}
.profile-pill{
  padding:5px 12px; border-radius:20px; border:1px solid #203459; background:#101C33;
  color:var(--text-sec); font-size:11.5px; font-weight:700; cursor:pointer; transition:.15s;
}
.profile-pill:hover{border-color:#3B82F6; color:#FFF}
.profile-pill.active{
  background:linear-gradient(135deg,#2563EB,#3B82F6,#0EA5E9);
  border-color:#60A5FA; color:#FFF; box-shadow:0 2px 14px rgba(37,99,235,.45);
}
.aedi-chip{
  display:inline-flex; align-items:center; gap:7px; padding:4px 11px; border-radius:14px;
  background:#0A1A10; border:1px solid #166534; font-size:10.5px; font-weight:800; color:#34D399;
}
.rgb-chip{
  display:inline-flex; align-items:center; gap:6px; padding:4px 11px; border-radius:14px;
  background:rgba(15,27,48,.85); border:1px solid #233C68; font-size:10.5px; font-weight:700; color:var(--text-sec);
}
.studio-btn{
  display:inline-flex; align-items:center; gap:7px; padding:6px 13px; border-radius:10px; border:1px solid rgba(96,165,250,.45);
  background:linear-gradient(135deg,#2563EB,#3B82F6,#0EA5E9); color:#FFF;
  font-size:11px; font-weight:800; letter-spacing:.6px; cursor:pointer;
  box-shadow:0 4px 14px rgba(37,99,235,.38); transition:.15s;
}
.studio-btn:hover{filter:brightness(1.1)}

/* ═══ MAIN WORKSPACE + COLLAPSIBLE PULLOUT SIDEBAR ═══ */
.shell-body{display:flex; gap:14px; flex:1; min-height:0; align-items:flex-start}
.pullout-sidebar{
  width:278px; flex:0 0 278px;
  background:linear-gradient(180deg, rgba(13,22,40,.96), rgba(7,13,25,.98));
  border:1px solid rgba(56,90,142,.48); border-radius:14px; padding:12px;
  box-shadow:0 12px 32px rgba(0,0,0,.48), inset 0 1px 0 rgba(255,255,255,.12);
  display:flex; flex-direction:column; gap:9px;
}
.pullout-sidebar.collapsed{display:none}
.sb-head{
  display:flex; align-items:center; justify-content:space-between;
  padding-bottom:8px; border-bottom:1px solid #1E3154;
}
.sb-head strong{font-size:11px; font-weight:900; letter-spacing:1px; color:var(--text)}
.sb-group{display:flex; flex-direction:column; gap:4px}
.sb-group-hdr{
  display:flex; align-items:center; justify-content:space-between; width:100%;
  padding:7px 10px; border-radius:9px; border:1px solid #1E3459; background:#0E1B33;
  color:#93C5FD; font-size:10px; font-weight:900; letter-spacing:.8px; cursor:pointer;
}
.sb-group-hdr:hover{border-color:#38BDF8; color:#FFF; background:#14284C}
.sb-items{display:flex; flex-direction:column; gap:4px; padding-left:4px}
.sb-items.closed{display:none}
.sb-item{
  display:flex; align-items:center; justify-content:space-between; gap:8px; width:100%;
  padding:7px 10px; border-radius:9px; border:1px solid #192D4E; background:#091326;
  color:var(--text-sec); font-size:11.5px; font-weight:600; cursor:pointer; text-align:left; transition:.14s;
}
.sb-item:hover{background:#122444; border-color:#38BDF8; color:#FFF}
.sb-item.active{
  background:linear-gradient(135deg, rgba(37,99,235,.32), rgba(124,58,237,.22));
  border-color:#60A5FA; color:#FFF; font-weight:700;
}
.sb-tag{font-size:9px; font-weight:800; color:#7292B8; background:#0F1E38; border:1px solid #1E355C; padding:1px 6px; border-radius:6px}

/* ═══ SINGLE-ROW CONNECTED FOLDER-TAB BAR + PINNED DROPDOWN ═══ */
.workspace{flex:1; min-width:0; display:flex; flex-direction:column}
.folder-bar-wrap{
  display:flex; align-items:flex-end; gap:8px; justify-content:space-between;
}
.folder-bar{
  display:flex; flex:1; min-width:0; flex-wrap:nowrap; overflow-x:auto; gap:3px; padding:2px 2px 0;
  scrollbar-width:thin; scrollbar-color:#254070 transparent;
}
.tab-dropdown{
  flex:0 0 auto; width:215px; margin-bottom:4px;
  background:linear-gradient(180deg,#122240,#0A1529); border:1px solid #2A477A; border-radius:10px;
  color:#E8F2FF; padding:6px 10px; font-size:11.5px; font-weight:700; cursor:pointer;
}
.tab-dropdown:hover, .tab-dropdown:focus{border-color:#38BDF8; outline:none}
.folder-tab{
  flex:0 0 auto; display:inline-flex; align-items:center; gap:6px;
  padding:8px 13px 7px; border-radius:10px 10px 0 0;
  border:1px solid #1E3359; border-bottom:none;
  background:linear-gradient(180deg, rgba(18,31,56,.9), rgba(10,19,36,.92));
  color:#8AAAD0; font-size:11.5px; font-weight:700; cursor:pointer;
  white-space:nowrap; transition:.15s; margin-top:3px;
}
.folder-tab:hover{color:#F0F6FF; border-color:#3B82F6; background:#162849; margin-top:1px}
.folder-tab.active{
  margin-top:0; padding-top:9px; padding-bottom:8px; color:#FFF;
  background:linear-gradient(180deg, #1A315A 0%, #101F3B 65%, #0B1528 100%);
  border-color:#60A5FA; border-top:2px solid #38BDF8;
  box-shadow:0 -3px 16px rgba(37,99,235,.4), inset 0 1px 0 rgba(255,255,255,.22);
  position:relative; z-index:4;
}
.folder-deck{
  background:linear-gradient(160deg, rgba(11,21,40,.92), rgba(7,13,25,.96));
  border:1px solid rgba(56,90,142,.5); border-radius:0 14px 14px 14px;
  padding:16px; box-shadow:0 14px 36px rgba(0,0,0,.45), inset 0 1px 0 rgba(255,255,255,.1);
}
.panel{display:none}
.panel.active{display:flex; flex-direction:column; gap:14px}

/* ═══ SAPPHIRE-GLASS CARDS, GRIDS, BUTTONS, INPUTS & STRUCTURED DATA VIEWS ═══ */
.grid2{display:grid; grid-template-columns:repeat(2, minmax(0,1fr)); gap:14px}
.grid3{display:grid; grid-template-columns:repeat(3, minmax(0,1fr)); gap:12px}
.grid4{display:grid; grid-template-columns:repeat(4, minmax(0,1fr)); gap:10px}
@media (max-width:980px){.grid2,.grid3,.grid4{grid-template-columns:1fr}}

.card{
  background:linear-gradient(145deg, rgba(17,29,52,.86), rgba(11,20,38,.90), rgba(9,16,30,.94));
  border:1px solid rgba(56,90,142,.44); border-radius:16px; padding:15px 16px;
  box-shadow:0 8px 26px rgba(0,0,0,.38), inset 0 1px 0 rgba(255,255,255,.12);
  display:flex; flex-direction:column; gap:11px; min-width:0;
}
.card-hdr{
  display:flex; align-items:center; justify-content:space-between; gap:10px; flex-wrap:wrap;
  padding-bottom:8px; border-bottom:1px solid rgba(30,49,84,.8);
}
.card-title{
  margin:0; font-size:12px; font-weight:900; letter-spacing:1.1px; text-transform:uppercase;
  color:#93C5FD; display:flex; align-items:center; gap:7px;
}
.card-sub{font-size:11.5px; color:var(--muted); margin:0}

.row{display:flex; gap:8px; flex-wrap:wrap; align-items:center}
.btn{
  padding:7px 13px; border-radius:10px; border:1px solid rgba(96,165,250,.45);
  background:linear-gradient(135deg,#2563EB,#3B82F6,#0EA5E9);
  color:#FFF; font-size:11.5px; font-weight:700; cursor:pointer;
  box-shadow:0 3px 12px rgba(37,99,235,.32); transition:.15s;
}
.btn:hover{filter:brightness(1.12); transform:translateY(-1px)}
.btn.ghost{
  background:linear-gradient(180deg,#192844,#111C31); border-color:#273E66; color:#D6E6FA; box-shadow:none;
}
.btn.ghost:hover{border-color:#38BDF8; color:#FFF; background:#1E3359}
.btn.danger{
  background:linear-gradient(135deg,#EF4444,#B91C1C); border-color:rgba(248,113,113,.5); box-shadow:0 3px 12px rgba(239,68,68,.28);
}
.btn.sm{padding:4px 9px; font-size:10.5px; border-radius:8px}

input[type=text], input[type=number], input[type=password], select{
  background:#071020; border:1px solid #223B66; border-radius:10px; color:var(--text);
  padding:7px 10px; font-size:12px; outline:none; font-family:inherit;
}
input:focus, select:focus{border-color:#38BDF8; box-shadow:0 0 0 2px rgba(56,189,248,.18)}

/* Structured Visual Output (replaces raw JSON walls!) */
.kv-grid{display:grid; grid-template-columns:repeat(2, minmax(0,1fr)); gap:8px}
.kv-tile{
  background:rgba(10,19,36,.82); border:1px solid #1C3156; border-radius:11px; padding:9px 11px;
}
.kv-tile .k{font-size:9.5px; font-weight:800; letter-spacing:.9px; color:var(--muted); text-transform:uppercase}
.kv-tile .v{font-size:13px; font-weight:800; color:var(--text); margin-top:2px; word-break:break-word}

.list-box{display:flex; flex-direction:column; gap:6px; max-height:310px; overflow:auto; padding-right:2px}
.list-row{
  display:flex; align-items:center; justify-content:space-between; gap:10px;
  background:rgba(10,18,34,.85); border:1px solid #1B2E4E; border-radius:11px; padding:9px 12px;
}
.list-row:hover{border-color:#33558C; background:rgba(16,30,56,.88)}
.row-main{display:flex; flex-direction:column; gap:2px; min-width:0}
.row-title{font-size:12.5px; font-weight:700; color:var(--text); overflow:hidden; text-overflow:ellipsis; white-space:nowrap}
.row-desc{font-size:11px; color:var(--muted); overflow:hidden; text-overflow:ellipsis; white-space:nowrap}

.badge{
  display:inline-flex; align-items:center; gap:5px; padding:3px 9px; border-radius:12px;
  font-size:10px; font-weight:800; white-space:nowrap;
  background:#112240; border:1px solid #254272; color:#93C5FD;
}
.badge.ok{background:rgba(34,197,94,.14); border-color:rgba(52,211,153,.4); color:#34D399}
.badge.off{background:rgba(100,116,139,.14); border-color:rgba(100,116,139,.35); color:#94A3B8}
.badge.warn{background:rgba(251,191,36,.14); border-color:rgba(251,191,36,.4); color:#FBBF24}
.badge.err{background:rgba(239,68,68,.16); border-color:rgba(248,113,113,.45); color:#FCA5A5}

.status-banner{
  padding:9px 12px; border-radius:11px; font-size:12px; font-weight:600;
  background:rgba(14,28,54,.85); border:1px solid #234070; color:#C4DCFA;
}
.status-banner.ok{background:rgba(16,42,30,.7); border-color:rgba(52,211,153,.38); color:#A7F3D0}
.status-banner.err{background:rgba(50,15,20,.75); border-color:rgba(248,113,113,.42); color:#FECACA}

.clip-preview{
  background:#070F1F; border:1px solid #1E355C; border-radius:12px; padding:11px 13px;
  font-family:'Cascadia Code',Consolas,monospace; font-size:12px; color:#DCEBFF;
  min-height:66px; max-height:130px; overflow:auto; white-space:pre-wrap; word-break:break-word;
}
.timer-grid{
  display:grid; grid-template-columns:1fr 78px 78px; gap:8px; align-items:center;
}
.timer-grid .th{font-size:10px; font-weight:800; color:var(--muted); text-transform:uppercase; letter-spacing:.8px}
.timer-grid label{font-size:12px; font-weight:600; color:var(--text-sec)}

details.raw-drawer{margin-top:4px}
details.raw-drawer summary{
  cursor:pointer; font-size:11px; font-weight:700; color:var(--muted); user-select:none;
}
details.raw-drawer pre{
  margin:8px 0 0; padding:10px; border-radius:10px; background:#050B16; border:1px solid #182B4A;
  color:#9CC2E8; font-size:11px; max-height:200px; overflow:auto;
}

.quick-tile{
  display:flex; flex-direction:column; gap:4px; padding:12px 13px; border-radius:13px; text-align:left;
  background:linear-gradient(145deg, rgba(16,30,56,.86), rgba(9,17,33,.92));
  border:1px solid #1E355D; color:var(--text); cursor:pointer; transition:.15s;
}
.quick-tile:hover{border-color:#38BDF8; transform:translateY(-2px); box-shadow:0 8px 20px rgba(37,99,235,.25)}
.quick-tile strong{font-size:12.5px; color:#F0F6FF}
.quick-tile span{font-size:11px; color:var(--muted)}
</style>
</head>
<body>
<div class="app-shell" id="appShell">
  <div class="app-inner" id="zoomRoot">

    <!-- ═══ CLASSIC FANZi TITLEBAR ═══ -->
    <header class="titlebar">
      <div class="brand">
        <div class="logo-halo" title="FANZi IO-nity">
          <svg class="ico" style="width:22px;height:22px" viewBox="0 0 24 24">
            <circle cx="12" cy="12" r="9"/>
            <path d="M12 3v4M12 17v4M3 12h4M17 12h4M5.6 5.6l2.8 2.8M15.6 15.6l2.8 2.8M18.4 5.6l-2.8 2.8M8.4 15.6l-2.8 2.8"/>
            <circle cx="12" cy="12" r="2.2"/>
          </svg>
        </div>
        <div>
          <div style="display:flex;align-items:center;gap:8px">
            <h1 class="brand-title">FANZi by IONITY</h1>
            <span class="ver-chip">v__APP_VERSION__</span>
          </div>
          <div style="font-size:10.5px;color:#7292B8;font-weight:600">FANZi IO-nity — Sapphire-Glass Thermal, Power &amp; System Studio</div>
        </div>
      </div>

      <div class="center-beacon">
        <span class="dot-live"></span>
        <span>AI THERMAL INTELLIGENCE</span>
      </div>

      <div class="title-right">
        <a class="pill-link" href="https://www.ionity.co.za" target="_blank" rel="noopener">ionity.co.za ↗</a>
        <div class="mini-ctrl">
          <span>RGB</span>
          <input type="range" id="rgbSpeedSlider" min="0" max="10" step="0.5" value="4" oninput="updateRgbSpeed()"/>
          <span id="rgbSpeedLbl">4.0s</span>
        </div>
        <div class="mini-ctrl">
          <span>SCALE</span>
          <input type="range" id="viewportScaleSlider" min="80" max="135" step="5" value="100" oninput="updateViewportScale()"/>
          <span id="viewportScaleLbl">100%</span>
        </div>
      </div>
    </header>

    <!-- ═══ CLASSIC 7-TILE HARDWARE TELEMETRY HUD STRIP ═══ -->
    <section class="hud-strip">
      <div class="hud-grid">
        <div class="hud-tile">
          <div class="hud-lbl">MACHINE</div>
          <div class="hud-val" id="hudMachine">Loading...</div>
          <div class="hud-sub" id="hudCores">— cores</div>
        </div>
        <div class="hud-tile">
          <div class="hud-lbl">DISPLAY MODE</div>
          <div class="hud-val" id="hudDisplay">—</div>
          <div class="hud-sub" id="hudDpi">Windows DPI —</div>
        </div>
        <div class="hud-tile">
          <div class="hud-lbl">MEMORY (RAM)</div>
          <div class="hud-val" id="hudRam">—</div>
          <div class="hud-bar"><i id="hudRamBar" style="width:45%"></i></div>
        </div>
        <div class="hud-tile">
          <div class="hud-lbl">ANDROID BRIDGE</div>
          <div class="hud-val" id="hudAdb">Checking...</div>
          <div class="hud-sub">Zero-Root ADB</div>
        </div>
        <div class="hud-tile">
          <div class="hud-lbl">THREAT ENGINE</div>
          <div class="hud-val" id="hudDefs">—</div>
          <div class="hud-sub" id="hudLockState">Unlocked</div>
        </div>
        <div class="hud-tile">
          <div class="hud-lbl">STUDIO UPTIME</div>
          <div class="hud-val" id="hudUptime">0s</div>
          <div class="hud-sub">127.0.0.1:__QA_PORT__</div>
        </div>
        <div class="hud-tile">
          <div class="hud-lbl">SYSTEM HEALTH</div>
          <div class="hud-val" id="hudHealth">—</div>
          <div class="hud-bar"><i id="hudHealthBar" style="width:90%"></i></div>
        </div>
        <button class="hud-refresh" onclick="loadStatus()" title="Refresh all live telemetry">⟳</button>
      </div>

      <div class="hud-row2">
        <div class="profile-row">
          <span class="hud-lbl" style="margin-right:4px">PROFILE</span>
          <button class="profile-pill" onclick="selectProfile(this,'Silent')">Silent</button>
          <button class="profile-pill active" onclick="selectProfile(this,'Balanced')">Balanced</button>
          <button class="profile-pill" onclick="selectProfile(this,'Performance')">Performance</button>
          <button class="profile-pill" onclick="selectProfile(this,'AEDi Auto')">AEDi Auto</button>
          <span class="aedi-chip"><span class="dot-green"></span> AEDi Thermal AI · Optimal</span>
          <span class="rgb-chip"><span class="dot-live"></span> RGB Edge Active</span>
        </div>
        <div class="row">
          <label class="mini-ctrl" style="cursor:pointer">
            <input type="checkbox" id="autoSyncToggle" checked onchange="resetAutoTimer()"/>
            <span>AUTO-SYNC</span>
          </label>
          <button class="studio-btn" onclick="toggleSidebar()">
            <svg class="ico" viewBox="0 0 24 24"><rect x="3" y="4" width="18" height="16" rx="2"/><line x1="9" y1="4" x2="9" y2="20"/></svg>
            STUDIOS &amp; MODULES ▸
          </button>
        </div>
      </div>
    </section>

    <!-- ═══ PULLOUT SIDEBAR + SINGLE-ROW FOLDER WORKSPACE ═══ -->
    <div class="shell-body">
      <aside class="pullout-sidebar collapsed" id="pulloutSidebar">
        <div class="sb-head">
          <strong>STUDIO PULLOUT DECK</strong>
          <button class="btn ghost sm" onclick="toggleSidebar()">◂</button>
        </div>

        <div class="sb-group">
          <button class="sb-group-hdr" onclick="toggleGroup('grp-sys',this)"><span>SYSTEM, CLIPBOARD &amp; DISPLAY</span><span>▾</span></button>
          <div class="sb-items" id="grp-sys">
            <button class="sb-item" onclick="switchTab('sleep')"><span>Sleep · Hibernate · Stay-Awake</span><span class="sb-tag">PWR</span></button>
            <button class="sb-item" onclick="switchTab('clip')"><span>Native Clipboard Viewer</span><span class="sb-tag">CLIP</span></button>
            <button class="sb-item" onclick="switchTab('radios')"><span>Wi-Fi · Bluetooth · All Radios</span><span class="sb-tag">RF</span></button>
            <button class="sb-item" onclick="switchTab('display')"><span>Resolution · Windows DPI Scale</span><span class="sb-tag">DISP</span></button>
          </div>
        </div>

        <div class="sb-group">
          <button class="sb-group-hdr" onclick="toggleGroup('grp-net',this)"><span>NETWORK &amp; RF</span><span>▾</span></button>
          <div class="sb-items" id="grp-net">
            <button class="sb-item" onclick="switchTab('net')"><span>Wi-Fi dBm · DNS · PCAP</span><span class="sb-tag">NET</span></button>
          </div>
        </div>

        <div class="sb-group">
          <button class="sb-group-hdr" onclick="toggleGroup('grp-mob',this)"><span>MOBILE &amp; HARDWARE</span><span>▾</span></button>
          <div class="sb-items" id="grp-mob">
            <button class="sb-item" onclick="switchTab('phone')"><span>Phone Battery &amp; Shizuku</span><span class="sb-tag">ADB</span></button>
            <button class="sb-item" onclick="switchTab('term')"><span>Phone Terminal &amp; Folders</span><span class="sb-tag">SH</span></button>
            <button class="sb-item" onclick="switchTab('ble')"><span>BLE &amp; IoT GATT Debugger</span><span class="sb-tag">BLE</span></button>
          </div>
        </div>

        <div class="sb-group">
          <button class="sb-group-hdr" onclick="toggleGroup('grp-sec',this)"><span>STORAGE &amp; SECURITY</span><span>▾</span></button>
          <div class="sb-items" id="grp-sec">
            <button class="sb-item" onclick="switchTab('vault')"><span>Files · Safe Vault · Share</span><span class="sb-tag">AES</span></button>
            <button class="sb-item" onclick="switchTab('lockout')"><span>Strict Focus Lockout</span><span class="sb-tag">LOCK</span></button>
            <button class="sb-item" onclick="switchTab('av')"><span>Antivirus · Spyware · Proxy</span><span class="sb-tag">AV</span></button>
          </div>
        </div>
      </aside>

      <main class="workspace">
        <!-- SINGLE-ROW CONNECTED FOLDER TABS + PINNED TAB/FUNCTION DROPDOWN -->
        <div class="folder-bar-wrap">
          <nav class="folder-bar" id="folderBar">
            <button class="folder-tab active" data-tab="dash" onclick="switchTab('dash')">
              <svg class="ico" viewBox="0 0 24 24"><rect x="3" y="3" width="7" height="7" rx="1"/><rect x="14" y="3" width="7" height="7" rx="1"/><rect x="3" y="14" width="7" height="7" rx="1"/><rect x="14" y="14" width="7" height="7" rx="1"/></svg>
              Dashboard
            </button>
            <button class="folder-tab" data-tab="sleep" onclick="switchTab('sleep')">
              <svg class="ico" viewBox="0 0 24 24"><path d="M21 12.8A9 9 0 1 1 11.2 3 7 7 0 0 0 21 12.8z"/></svg>
              Sleep &amp; Awake
            </button>
            <button class="folder-tab" data-tab="clip" onclick="switchTab('clip')">
              <svg class="ico" viewBox="0 0 24 24"><rect x="8" y="2" width="8" height="4" rx="1"/><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/></svg>
              Clipboard
            </button>
            <button class="folder-tab" data-tab="radios" onclick="switchTab('radios')">
              <svg class="ico" viewBox="0 0 24 24"><path d="M5 12.55a11 11 0 0 1 14.08 0"/><path d="M1.42 9a16 16 0 0 1 21.16 0"/><path d="M8.53 16.11a6 6 0 0 1 6.95 0"/><line x1="12" y1="20" x2="12.01" y2="20"/></svg>
              Wi-Fi &amp; Radios
            </button>
            <button class="folder-tab" data-tab="display" onclick="switchTab('display')">
              <svg class="ico" viewBox="0 0 24 24"><rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/></svg>
              Resolution
            </button>
            <button class="folder-tab" data-tab="net" onclick="switchTab('net')">
              <svg class="ico" viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><line x1="3" y1="12" x2="21" y2="12"/><path d="M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18"/></svg>
              Net &amp; PCAP
            </button>
            <button class="folder-tab" data-tab="phone" onclick="switchTab('phone')">
              <svg class="ico" viewBox="0 0 24 24"><rect x="6" y="2" width="12" height="20" rx="2"/><line x1="11" y1="18" x2="13" y2="18"/></svg>
              Phone
            </button>
            <button class="folder-tab" data-tab="vault" onclick="switchTab('vault')">
              <svg class="ico" viewBox="0 0 24 24"><path d="M3 7a2 2 0 0 1 2-2h5l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/></svg>
              Vault
            </button>
            <button class="folder-tab" data-tab="av" onclick="switchTab('av')">
              <svg class="ico" viewBox="0 0 24 24"><path d="M12 2l8 4v6c0 5-3.5 9-8 10-4.5-1-8-5-8-10V6z"/></svg>
              Security
            </button>
          </nav>
          <select id="tabDropdown" class="tab-dropdown" onchange="switchTab(this.value)" title="Switch to any tab or new function via dropdown">
            <option value="dash">▾ Tab: Dashboard</option>
            <option value="sleep">Tab: Sleep, Hibernate &amp; Stay-Awake</option>
            <option value="clip">Tab: Native Clipboard &amp; Viewer</option>
            <option value="radios">Tab: Wi-Fi, Bluetooth &amp; All Radios</option>
            <option value="display">Tab: Screen Resolution &amp; DPI Scale</option>
            <option value="net">Tab: Network, Wi-Fi dBm &amp; PCAP</option>
            <option value="phone">Tab: Phone Battery Lab &amp; Shizuku</option>
            <option value="term">Tab: Phone &amp; Local Terminal</option>
            <option value="vault">Tab: Files, Safe Vault &amp; Quick Share</option>
            <option value="ble">Tab: BLE &amp; IoT GATT Debugger</option>
            <option value="lockout">Tab: Strict Focus Lockout</option>
            <option value="av">Tab: Antivirus, Spyware &amp; Proxy</option>
          </select>
        </div>

        <div class="folder-deck">

          <!-- ═══ 1. DASHBOARD ═══ -->
          <section class="panel active" id="panel-dash">
            <div class="grid2">
              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">Live System Telemetry</h2>
                  <button class="btn sm" onclick="loadStatus()">Refresh Now</button>
                </div>
                <div class="kv-grid" id="dashTelemetryGrid">
                  <div class="kv-tile"><div class="k">Status</div><div class="v">Loading telemetry...</div></div>
                </div>
                <details class="raw-drawer">
                  <summary>Inspect Raw Telemetry Payload</summary>
                  <pre id="dashRawJson"></pre>
                </details>
              </div>

              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">Quick Launch Studios</h2>
                  <span class="badge ok">Sapphire-Glass v__APP_VERSION__</span>
                </div>
                <div class="grid2">
                  <button class="quick-tile" onclick="switchTab('sleep'); loadPowerAwake()">
                    <strong>Sleep &amp; Stay-Awake</strong>
                    <span>AC/DC sleep &amp; hibernate timers + awake-blocker detector</span>
                  </button>
                  <button class="quick-tile" onclick="switchTab('clip'); loadClipboard()">
                    <strong>Clipboard Viewer</strong>
                    <span>Live Windows clipboard viewer, 50-item history &amp; pins</span>
                  </button>
                  <button class="quick-tile" onclick="switchTab('radios'); loadRadios()">
                    <strong>Wi-Fi, BT &amp; All Radios</strong>
                    <span>Master ON/OFF switches for Wi-Fi, Bluetooth &amp; adapters</span>
                  </button>
                  <button class="quick-tile" onclick="switchTab('display'); loadDisplay()">
                    <strong>Resolution &amp; DPI Scale</strong>
                    <span>Hardware monitor modes, refresh rates &amp; viewport zoom</span>
                  </button>
                </div>
                <div class="status-banner" id="dashNote">
                  Proprietary © Ionity Global (Pty) Ltd (<a href="https://www.ionity.co.za" target="_blank" rel="noopener" style="color:#60A5FA">www.ionity.co.za</a>) · Classic FANZi Sapphire-Glass look restored with all v__APP_VERSION__ controls live.
                </div>
              </div>
            </div>
          </section>

          <!-- ═══ 2A. SLEEP, HIBERNATE & STAY-AWAKE DETECTOR ═══ -->
          <section class="panel" id="panel-sleep">
            <div class="grid2">
              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">Sleep &amp; Hibernate AC / Battery Timers</h2>
                  <span class="badge">0 = Never</span>
                </div>
                <div class="timer-grid">
                  <div class="th">Timer Target</div><div class="th">AC (min)</div><div class="th">Battery</div>
                  <label>Display Off Timeout</label>
                  <input type="number" id="tDispAc" value="10" min="0" max="999"/>
                  <input type="number" id="tDispDc" value="5" min="0" max="999"/>
                  <label>System Sleep Timeout</label>
                  <input type="number" id="tSleepAc" value="30" min="0" max="999"/>
                  <input type="number" id="tSleepDc" value="15" min="0" max="999"/>
                  <label>Hibernate Timeout</label>
                  <input type="number" id="tHibAc" value="60" min="0" max="999"/>
                  <input type="number" id="tHibDc" value="30" min="0" max="999"/>
                </div>
                <div class="row">
                  <button class="btn" onclick="applyTimers()">Apply AC+DC Timers</button>
                  <button class="btn ghost" onclick="powerAct({action:'disable-timers'})">Turn All Timers Off</button>
                  <button class="btn ghost" onclick="powerAct({action:'stay-awake',system:true,display:true})">Engage Stay-Awake</button>
                </div>
                <div class="row">
                  <select id="cdMode"><option value="Sleep">Sleep</option><option value="Hibernate">Hibernate</option><option value="DisplayOff">Display Off</option></select>
                  <input type="number" id="cdMins" value="30" min="1" max="480" style="width:80px"/>
                  <button class="btn sm" onclick="powerAct({action:'countdown',mode:val('cdMode'),minutes:parseInt(val('cdMins'))||30})">Start Countdown</button>
                  <button class="btn ghost sm" onclick="powerAct({action:'cancel-countdown'})">Cancel</button>
                </div>
              </div>

              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">Stay-Awake Process &amp; Request Detector</h2>
                  <button class="btn sm" onclick="loadPowerAwake()">Detect Stay-Awake Processes</button>
                </div>
                <div class="status-banner" id="sleepStatus">Click "Detect Stay-Awake Processes" to inspect active powercfg requests and apps holding the system awake.</div>
                <div class="list-box" id="awakeList"></div>
              </div>
            </div>
          </section>

          <!-- ═══ 2B. NATIVE FANZi CLIPBOARD & LIVE VIEWER ═══ -->
          <section class="panel" id="panel-clip">
            <div class="card">
              <div class="card-hdr">
                <h2 class="card-title">Native FANZi Clipboard &amp; Live Viewer</h2>
                <div class="row">
                  <span class="badge" id="clipFormatBadge">Ready</span>
                  <button class="btn sm" onclick="loadClipboard()">Refresh Live Clipboard</button>
                </div>
              </div>
              <div class="clip-preview" id="clipPreviewBox">Click "Refresh Live Clipboard" to read the live Windows clipboard.</div>
              <div class="row">
                <input type="text" id="clipTextIn" style="flex:1" placeholder="Type text to save into FANZi Clipboard..."/>
                <button class="btn sm" onclick="clipAct('copy')">Copy</button>
                <button class="btn ghost sm" onclick="clipAct('pin')">Pin</button>
                <button class="btn danger sm" onclick="clipAct('clear')">Wipe All</button>
              </div>
              <div class="list-box" id="clipHistoryList"></div>
            </div>
          </section>

          <!-- ═══ 3A. WI-FI, BLUETOOTH & ALL CONNECTIONS SWITCHBOARD ═══ -->
          <section class="panel" id="panel-radios">
            <div class="card">
              <div class="card-hdr">
                <h2 class="card-title">Wi-Fi, Bluetooth &amp; All Connections Switchboard</h2>
                <button class="btn sm" onclick="loadRadios()">Scan All Connections</button>
              </div>
              <div class="row">
                <button class="btn sm" onclick="radioAct('wifi',true)">Wi-Fi ON</button>
                <button class="btn ghost sm" onclick="radioAct('wifi',false)">Wi-Fi OFF</button>
                <button class="btn sm" onclick="radioAct('bluetooth',true)">BT ON</button>
                <button class="btn ghost sm" onclick="radioAct('bluetooth',false)">BT OFF</button>
                <button class="btn danger sm" onclick="radioAct('all',false)">ALL OFF</button>
                <button class="btn ghost sm" onclick="radioAct('all',true)">Restore ALL ON</button>
              </div>
              <div class="status-banner" id="radiosStatus">Click "Scan All Connections" to view live Wi-Fi, Bluetooth, and Ethernet states.</div>
              <div class="list-box" id="radiosList"></div>
            </div>
          </section>

          <!-- ═══ 3B. SCREEN RESOLUTION & WINDOWS VIEWPORT / DPI SCALING ═══ -->
          <section class="panel" id="panel-display">
            <div class="card">
              <div class="card-hdr">
                <h2 class="card-title">Screen Resolution &amp; Windows Viewport Scaling</h2>
                <button class="btn sm" onclick="loadDisplay()">Load Supported Resolutions</button>
              </div>
              <div class="kv-grid" id="displaySummaryGrid">
                <div class="kv-tile"><div class="k">Current Resolution</div><div class="v" id="dispCurMode">—</div></div>
                <div class="kv-tile"><div class="k">Windows DPI Scale</div><div class="v" id="dispCurDpi">—</div></div>
              </div>
              <div class="row">
                <select id="resSelect" style="flex:1"><option value="">Click "Load Supported Resolutions"...</option></select>
                <button class="btn sm" onclick="applySelectedRes()">Apply Res</button>
              </div>
              <div class="row">
                <select id="winDpiSelect" style="flex:1">
                  <option value="100">Windows DPI: 100% (Native)</option>
                  <option value="125">Windows DPI: 125%</option>
                  <option value="150">Windows DPI: 150%</option>
                  <option value="175">Windows DPI: 175%</option>
                  <option value="200">Windows DPI: 200%</option>
                </select>
                <button class="btn ghost sm" onclick="applyWinDpi()">Set Windows DPI %</button>
              </div>
              <div class="status-banner" id="displayStatus">Use the top-right SCALE slider (80%–135%) for instant viewport zoom, or choose a hardware display mode above.</div>
            </div>
          </section>

          <!-- ═══ 4. NETWORK & PCAP ═══ -->
          <section class="panel" id="panel-net">
            <div class="grid2">
              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">Wi-Fi Signal (dBm) &amp; Congestion</h2>
                  <button class="btn sm" onclick="richApi('/api/network/wifi','GET',null,'wifiBox')">Scan Wi-Fi</button>
                </div>
                <div id="wifiBox"><div class="status-banner">Scan live Wi-Fi SSID, dBm signal strength, channel congestion, and dead-zone score.</div></div>
              </div>
              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">DNS · WHOIS · Traceroute · Ports</h2>
                </div>
                <div class="row">
                  <input type="text" id="netTarget" value="ionity.co.za" style="flex:1"/>
                  <button class="btn sm" onclick="richApi('/api/network/dns','POST',{domain:val('netTarget'),type:'ALL'},'netDiagBox')">DNS</button>
                  <button class="btn ghost sm" onclick="richApi('/api/network/whois','POST',{target:val('netTarget')},'netDiagBox')">WHOIS</button>
                  <button class="btn ghost sm" onclick="richApi('/api/network/traceroute','POST',{host:val('netTarget'),maxHops:10},'netDiagBox')">Trace</button>
                  <button class="btn ghost sm" onclick="richApi('/api/network/ports','POST',{host:val('netTarget'),udp:true},'netDiagBox')">Ports</button>
                </div>
                <div id="netDiagBox"><div class="status-banner">Enter a domain or IP to query DNS records, WHOIS, traceroute hops, or open ports.</div></div>
              </div>
              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">Outbound Flows &amp; Wireshark .pcap</h2>
                  <div class="row">
                    <button class="btn sm" onclick="richApi('/api/network/connections','GET',null,'pcapBox')">Inspect Flows</button>
                    <button class="btn ghost sm" onclick="richApi('/api/network/pcap','POST',{},'pcapBox')">Export .pcap</button>
                  </div>
                </div>
                <div id="pcapBox"><div class="status-banner">Inspect active outbound app connections or capture directly to a Wireshark .pcap file.</div></div>
              </div>
              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">RSS Threat Feed &amp; Proxy / DNS Audit</h2>
                  <div class="row">
                    <button class="btn sm" onclick="richApi('/api/network/rss','POST',{url:''},'proxyBox')">Scan CISA RSS</button>
                    <button class="btn ghost sm" onclick="richApi('/api/network/proxy','GET',null,'proxyBox')">Audit Proxy</button>
                  </div>
                </div>
                <div id="proxyBox"><div class="status-banner">Scan security threat feeds and audit Windows proxy &amp; DNS configuration.</div></div>
              </div>
            </div>
          </section>

          <!-- ═══ 5. PHONE & SHIZUKU ═══ -->
          <section class="panel" id="panel-phone">
            <div class="grid2">
              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">Phone Companion · Battery Lab &amp; Specs</h2>
                  <div class="row">
                    <button class="btn sm" onclick="richApi('/api/phone/status','GET',null,'phoneBox')">Detect Phone</button>
                    <button class="btn ghost sm" onclick="richApi('/api/phone/battery','POST',{designMah:5000,alarmLimit:80},'phoneBox')">Battery Lab</button>
                  </div>
                </div>
                <div id="phoneBox"><div class="status-banner">Connect an Android device via USB or Wireless ADB (zero root / no jailbreak required).</div></div>
              </div>
              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">Zero-Root UI Tweaks &amp; Shizuku</h2>
                  <button class="btn sm" onclick="richApi('/api/phone/shizuku','POST',{action:'start'},'shizukuBox')">Start Shizuku</button>
                </div>
                <div class="row">
                  <button class="btn ghost sm" onclick="richApi('/api/phone/tweak','POST',{kind:'animation',scale:0.5},'shizukuBox')">Anim 0.5x</button>
                  <button class="btn ghost sm" onclick="richApi('/api/phone/tweak','POST',{kind:'immersive',mode:'full',pkg:'*'},'shizukuBox')">Immersive Mode</button>
                  <button class="btn ghost sm" onclick="richApi('/api/phone/tweak','POST',{kind:'update'},'shizukuBox')">OS Update</button>
                </div>
                <div id="shizukuBox"><div class="status-banner">Apply status-bar cleanup, animation scale, immersive mode, or launch Shizuku superpowers.</div></div>
              </div>
            </div>
          </section>

          <!-- ═══ 6. PHONE TERMINAL ═══ -->
          <section class="panel" id="panel-term">
            <div class="card">
              <div class="card-hdr">
                <h2 class="card-title">Phone &amp; Local Working-Folder Terminal</h2>
              </div>
              <div class="row">
                <input type="text" id="termCwd" value="/sdcard" style="width:220px" placeholder="Working folder"/>
                <input type="text" id="termCmd" value="pwd && ls -la" style="flex:1" placeholder="Shell command"/>
                <label class="mini-ctrl"><input type="checkbox" id="termLocal" checked/> Local PC</label>
                <button class="btn sm" onclick="richApi('/api/terminal/exec','POST',{cwd:val('termCwd'),cmd:val('termCmd'),local:document.getElementById('termLocal').checked},'termBox')">Run Command</button>
              </div>
              <div id="termBox"><div class="status-banner">Execute shell commands in any chosen phone or local workspace directory.</div></div>
            </div>
          </section>

          <!-- ═══ 7. FILES & SAFE VAULT ═══ -->
          <section class="panel" id="panel-vault">
            <div class="grid2">
              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">File Manager &amp; Smart Cleanup</h2>
                  <div class="row">
                    <button class="btn sm" onclick="richApi('/api/vault/files','POST',{folder:'downloads',search:''},'vaultFilesBox')">Downloads</button>
                    <button class="btn ghost sm" onclick="richApi('/api/vault/cleanup-scan','POST',{root:''},'vaultFilesBox')">Smart Cleanup</button>
                    <button class="btn ghost sm" onclick="richApi('/api/vault/unused-apps','GET',null,'vaultFilesBox')">Unused Apps</button>
                  </div>
                </div>
                <div id="vaultFilesBox"><div class="status-banner">Browse Downloads, find duplicate/junk files, or list unused applications.</div></div>
              </div>
              <div class="card">
                <div class="card-hdr">
                  <h2 class="card-title">AES-256 Safe Folder &amp; Quick Share</h2>
                  <button class="btn ghost sm" onclick="richApi('/api/vault/quickshare','POST',{action:'status'},'vaultSecBox')">Quick Share Status</button>
                </div>
                <div class="row">
                  <input type="password" id="vaultPin" placeholder="Vault PIN (4+ chars)" style="flex:1"/>
                  <button class="btn sm" onclick="richApi('/api/vault/unlock','POST',{action:'unlock',pin:val('vaultPin')},'vaultSecBox')">Unlock Vault</button>
                  <button class="btn ghost sm" onclick="richApi('/api/vault/unlock','POST',{action:'lock'},'vaultSecBox')">Lock</button>
                </div>
                <div id="vaultSecBox"><div class="status-banner">Protect sensitive files with AES-256-GCM encryption or start offline LAN Quick Share.</div></div>
              </div>
            </div>
          </section>

          <!-- ═══ 8. BLE & GATT ═══ -->
          <section class="panel" id="panel-ble">
            <div class="card">
              <div class="card-hdr">
                <h2 class="card-title">BLE &amp; IoT GATT Debugger (ESP32 / Raspberry Pi / Sensors)</h2>
                <div class="row">
                  <button class="btn sm" onclick="richApi('/api/ble/scan','GET',null,'bleBox')">Scan Nearby BLE</button>
                  <button class="btn ghost sm" onclick="richApi('/api/ble/gatt','POST',{address:'00:00:00:00:00:00'},'bleBox')">Inspect GATT</button>
                </div>
              </div>
              <div id="bleBox"><div class="status-banner">Discover nearby Bluetooth Low Energy peripherals and inspect GATT characteristics.</div></div>
            </div>
          </section>

          <!-- ═══ 9. STRICT FOCUS LOCKOUT ═══ -->
          <section class="panel" id="panel-lockout">
            <div class="card">
              <div class="card-hdr">
                <h2 class="card-title">Strict Focus Lockout Controller</h2>
                <button class="btn sm" onclick="richApi('/api/lockout/status','GET',null,'lockBox')">Check Lockout Status</button>
              </div>
              <div id="lockBox"><div class="status-banner">Enforce scheduled, non-bypassable focus sessions across distracting PC and mobile apps.</div></div>
            </div>
          </section>

          <!-- ═══ 10. ANTIVIRUS & SPYWARE ═══ -->
          <section class="panel" id="panel-av">
            <div class="card">
              <div class="card-hdr">
                <h2 class="card-title">Antivirus, Spyware &amp; Instant Quarantine Engine</h2>
                <div class="row">
                  <button class="btn sm" onclick="richApi('/api/antivirus/scan','POST',{folder:''},'avBox')">Run Quick Security Scan</button>
                  <button class="btn ghost sm" onclick="richApi('/api/antivirus/update','POST',{},'avBox')">Update Definitions</button>
                </div>
              </div>
              <div id="avBox"><div class="status-banner">Scan startup hooks, running processes, and folders against Ionity threat definitions.</div></div>
            </div>
          </section>

        </div>
      </main>
    </div>
  </div>
</div>

<script>
let autoTimer = null;
const val = id => (document.getElementById(id)?.value || '').trim();
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));

function toggleSidebar(){
  document.getElementById('pulloutSidebar').classList.toggle('collapsed');
}
function toggleGroup(id, btn){
  const el = document.getElementById(id);
  el.classList.toggle('closed');
  const chev = btn.querySelector('span:last-child');
  if (chev) chev.textContent = el.classList.contains('closed') ? '▸' : '▾';
}
function selectProfile(btn, name){
  document.querySelectorAll('.profile-pill').forEach(p => p.classList.remove('active'));
  btn.classList.add('active');
}
function updateRgbSpeed(){
  const s = parseFloat(val('rgbSpeedSlider'));
  const shell = document.getElementById('appShell');
  const lbl = document.getElementById('rgbSpeedLbl');
  if (s <= 0){ shell.classList.add('rgb-paused'); lbl.textContent = 'Paused'; }
  else { shell.classList.remove('rgb-paused'); document.documentElement.style.setProperty('--rgb-duration', s.toFixed(1)+'s'); lbl.textContent = s.toFixed(1)+'s'; }
}
function updateViewportScale(){
  const pct = parseInt(val('viewportScaleSlider')) || 100;
  document.getElementById('viewportScaleLbl').textContent = pct + '%';
  document.getElementById('zoomRoot').style.zoom = (pct / 100).toFixed(2);
}
function switchTab(tab){
  document.querySelectorAll('.folder-tab').forEach(b => b.classList.toggle('active', b.dataset.tab === tab));
  document.querySelectorAll('.panel').forEach(p => p.classList.toggle('active', p.id === 'panel-' + tab));
  const dd = document.getElementById('tabDropdown');
  if (dd && dd.value !== tab) dd.value = tab;
}

async function fetchJson(url, method='GET', payload=null){
  const opts = { method, headers: { 'Content-Type': 'application/json' } };
  if (method === 'POST' && payload) opts.body = JSON.stringify(payload);
  const r = await fetch(url, opts);
  return await r.json();
}

function renderStructuredHtml(data){
  if (!data || typeof data !== 'object') return `<div class="status-banner">${esc(data)}</div>`;
  let html = '';
  if (data.message){
    html += `<div class="status-banner ${data.ok === false ? 'err' : 'ok'}" style="margin-bottom:8px">${esc(data.message)}</div>`;
  }
  const primitives = [];
  const arrays = [];
  const nested = [];
  for (const [k, v] of Object.entries(data)){
    if (k === 'ok' || k === 'message') continue;
    if (Array.isArray(v)) arrays.push([k, v]);
    else if (v && typeof v === 'object') nested.push([k, v]);
    else primitives.push([k, v]);
  }
  if (primitives.length){
    html += '<div class="kv-grid" style="margin-bottom:8px">' +
      primitives.map(([k,v]) => `<div class="kv-tile"><div class="k">${esc(k)}</div><div class="v">${esc(v)}</div></div>`).join('') +
      '</div>';
  }
  for (const [k, obj] of nested){
    const pairs = Object.entries(obj).filter(([,v]) => v === null || typeof v !== 'object');
    if (pairs.length){
      html += '<div class="kv-grid" style="margin-bottom:8px">' +
        pairs.slice(0, 12).map(([sk,sv]) => `<div class="kv-tile"><div class="k">${esc(sk)}</div><div class="v">${esc(sv)}</div></div>`).join('') +
        '</div>';
    }
  }
  for (const [k, arr] of arrays){
    if (!arr.length){
      html += `<div class="status-banner">No ${esc(k)} entries reported.</div>`;
      continue;
    }
    html += '<div class="list-box">' + arr.slice(0, 40).map(item => {
      if (item && typeof item === 'object'){
        const title = item.name || item.processName || item.title || item.domain || item.host || item.path || item.uuid || item.label || Object.values(item)[0] || 'Entry';
        const sub = item.detail || item.description || item.remoteDomain || item.value || item.location || item.state || '';
        const tag = item.state || item.kind || item.protocol || item.category || item.severity || '';
        return `<div class="list-row"><div class="row-main"><div class="row-title">${esc(title)}</div>${sub ? `<div class="row-desc">${esc(sub)}</div>` : ''}</div>${tag ? `<span class="badge">${esc(tag)}</span>` : ''}</div>`;
      }
      return `<div class="list-row"><div class="row-title">${esc(item)}</div></div>`;
    }).join('') + '</div>';
  }
  return html || '<div class="status-banner ok">Operation completed.</div>';
}

async function richApi(url, method, payload, targetId){
  const el = document.getElementById(targetId);
  el.innerHTML = `<div class="status-banner">Running live backend request (${esc(url)})...</div>`;
  try {
    const data = await fetchJson(url, method, payload);
    el.innerHTML = renderStructuredHtml(data);
  } catch (e) {
    el.innerHTML = `<div class="status-banner err">Error: ${esc(e.message)}</div>`;
  }
}

async function loadStatus(){
  try {
    const d = await fetchJson('/api/status');
    document.getElementById('hudMachine').textContent = d.machine || 'PC';
    document.getElementById('hudCores').textContent = (d.cpuCores || 0) + ' logical cores';
    document.getElementById('hudDisplay').textContent = (d.resolutionLabel || '—').replace(' (Current)','');
    document.getElementById('hudDpi').textContent = 'Windows DPI ' + (d.windowsDpiPercent || 100) + '%';
    document.getElementById('hudRam').textContent = `${d.ramUsedGb ?? 0} / ${d.ramTotalGb ?? 0} GB (${d.ramPct ?? 0}%)`;
    document.getElementById('hudRamBar').style.width = Math.min(100, d.ramPct || 0) + '%';
    document.getElementById('hudAdb').textContent = d.adbAvailable ? 'ADB Ready' : 'Standby';
    document.getElementById('hudDefs').textContent = (d.threatDefinitions ?? 0) + ' sigs';
    document.getElementById('hudLockState').textContent = d.lockoutActive ? 'Focus LOCKED' : 'Unlocked';
    document.getElementById('hudUptime').textContent = (d.uptimeSeconds ?? 0) + 's';
    document.getElementById('hudHealth').textContent = (d.healthScore ?? 95) + ' / 100';
    document.getElementById('hudHealthBar').style.width = Math.min(100, d.healthScore || 95) + '%';

    document.getElementById('dashTelemetryGrid').innerHTML = [
      ['Product', d.product],
      ['Machine', d.machine],
      ['Operating System', d.os],
      ['Active Display', `${d.resolutionLabel} (${d.windowsDpiPercent}% DPI)`],
      ['Memory', `${d.ramUsedGb} GB / ${d.ramTotalGb} GB (${d.ramPct}%)`],
      ['Android Bridge', d.adbAvailable ? 'ADB Ready (' + d.adbPath + ')' : 'Standby'],
      ['Safe Vault', d.vaultUnlocked ? 'Unlocked' : 'Locked (AES-256)'],
      ['Threat Engine', d.threatDefinitions + ' active definitions']
    ].map(([k,v]) => `<div class="kv-tile"><div class="k">${esc(k)}</div><div class="v">${esc(v)}</div></div>`).join('');

    document.getElementById('dashRawJson').textContent = JSON.stringify(d, null, 2);
  } catch (e) {
    document.getElementById('dashTelemetryGrid').innerHTML = `<div class="status-banner err">Telemetry offline: ${esc(e.message)}</div>`;
  }
}

async function loadPowerAwake(){
  const st = document.getElementById('sleepStatus');
  const list = document.getElementById('awakeList');
  st.textContent = 'Scanning powercfg /requests and active stay-awake processes...';
  try {
    const d = await fetchJson('/api/sys/power-awake');
    const blockers = d.blockers || [];
    const hib = d.hibernation ? (d.hibernation.enabled ? 'Hibernate Enabled' : 'Hibernate Disabled') : '';
    const sched = d.scheduled && d.scheduled.action !== 'None' ? ` · Scheduled: ${d.scheduled.action}` : '';
    st.className = 'status-banner ok';
    st.textContent = `Detected ${blockers.length} sleep/awake entry(s) · ${hib}${sched}`;
    list.innerHTML = blockers.length ? blockers.map(b => `
      <div class="list-row">
        <div class="row-main">
          <div class="row-title">${esc(b.name)}</div>
          <div class="row-desc">${esc(b.detail)}</div>
        </div>
        <span class="badge ${b.category === 'INFO' ? 'ok' : 'warn'}">${esc(b.category || 'APP')}</span>
      </div>`).join('') : '<div class="status-banner ok">No processes are blocking system sleep.</div>';
  } catch (e) {
    st.className = 'status-banner err';
    st.textContent = 'Error: ' + e.message;
  }
}
function applyTimers(){
  powerAct({
    action:'set-timers',
    displayAc:parseInt(val('tDispAc'))||0, sleepAc:parseInt(val('tSleepAc'))||0, hibAc:parseInt(val('tHibAc'))||0,
    displayDc:parseInt(val('tDispDc'))||0, sleepDc:parseInt(val('tSleepDc'))||0, hibDc:parseInt(val('tHibDc'))||0
  });
}
async function powerAct(payload){
  const st = document.getElementById('sleepStatus');
  try {
    const d = await fetchJson('/api/sys/power-action', 'POST', payload);
    st.className = 'status-banner ' + (d.ok ? 'ok' : 'err');
    st.textContent = d.message || 'Power setting updated.';
  } catch (e) { st.className = 'status-banner err'; st.textContent = 'Error: ' + e.message; }
}

function renderClipboard(d){
  const clip = d.clipboard || {};
  document.getElementById('clipFormatBadge').textContent = `${clip.format || 'Empty'} · ${clip.sizeChars || 0} chars`;
  document.getElementById('clipPreviewBox').textContent = clip.currentText || clip.preview || '(Clipboard is currently empty)';
  const hist = clip.history || [];
  document.getElementById('clipHistoryList').innerHTML = hist.length ? hist.map(h => `
    <div class="list-row">
      <div class="row-main">
        <div class="row-title">${h.isPinned ? '★ ' : ''}${esc(h.preview)}</div>
        <div class="row-desc">${esc(h.capturedAt)} · ${esc(h.format)}</div>
      </div>
      <div class="row">
        <button class="btn ghost sm" onclick="clipItemAct('restore','${esc(h.id)}')">Copy</button>
        <button class="btn ghost sm" onclick="clipItemAct('pin-toggle','${esc(h.id)}')">${h.isPinned ? 'Unpin' : 'Pin'}</button>
        <button class="btn danger sm" onclick="clipItemAct('delete','${esc(h.id)}')">Del</button>
      </div>
    </div>`).join('') : '<div class="status-banner">Clipboard history is empty. Copy text or add a custom snippet above.</div>';
}
async function loadClipboard(){
  try { renderClipboard(await fetchJson('/api/sys/clipboard')); }
  catch (e) { document.getElementById('clipPreviewBox').textContent = 'Error: ' + e.message; }
}
async function clipAct(action){
  try {
    const d = await fetchJson('/api/sys/clipboard', 'POST', { action, text: val('clipTextIn') });
    renderClipboard(d);
    if (action !== 'clear') document.getElementById('clipTextIn').value = '';
  } catch (e) { document.getElementById('clipPreviewBox').textContent = 'Error: ' + e.message; }
}
async function clipItemAct(action, id){
  try { renderClipboard(await fetchJson('/api/sys/clipboard', 'POST', { action, id })); }
  catch (e) { document.getElementById('clipPreviewBox').textContent = 'Error: ' + e.message; }
}

function renderRadios(d){
  const conns = d.connections || [];
  const upCount = conns.filter(c => c.isEnabled).length;
  const st = document.getElementById('radiosStatus');
  st.className = 'status-banner ' + (d.ok === false ? 'err' : 'ok');
  st.textContent = d.message || `Found ${conns.length} network adapters & wireless radios (${upCount} active).`;
  document.getElementById('radiosList').innerHTML = conns.map(c => `
    <div class="list-row">
      <div class="row-main">
        <div class="row-title">${esc(c.name)}</div>
        <div class="row-desc">${esc(c.description || c.kind)}</div>
      </div>
      <div class="row">
        <span class="badge">${esc(c.kind)}</span>
        <span class="badge ${c.isEnabled ? 'ok' : 'off'}">${esc(c.state)}</span>
      </div>
    </div>`).join('');
}
async function loadRadios(){
  try { renderRadios(await fetchJson('/api/sys/radios')); }
  catch (e) { document.getElementById('radiosStatus').textContent = 'Error: ' + e.message; }
}
async function radioAct(kind, enable){
  try { renderRadios(await fetchJson('/api/sys/radios', 'POST', { kind, enable })); }
  catch (e) { document.getElementById('radiosStatus').textContent = 'Error: ' + e.message; }
}

function renderDisplay(d){
  const disp = d.display || {};
  const cur = disp.currentMode || {};
  document.getElementById('dispCurMode').textContent = cur.label || 'Unknown';
  document.getElementById('dispCurDpi').textContent = (disp.windowsDpiPercent || 100) + '%';
  const sel = document.getElementById('resSelect');
  sel.innerHTML = '';
  (disp.supportedModes || []).forEach(m => {
    const opt = document.createElement('option');
    opt.value = `${m.width}x${m.height}@${m.refreshHz}`;
    const hasTag = String(m.label || '').includes('(Current)');
    opt.textContent = hasTag ? m.label : (m.label + (m.isCurrent ? ' (Current)' : ''));
    if (m.isCurrent) opt.selected = true;
    sel.appendChild(opt);
  });
  const st = document.getElementById('displayStatus');
  st.className = 'status-banner ' + (d.ok === false ? 'err' : 'ok');
  st.textContent = d.message || `Loaded ${(disp.supportedModes || []).length} native hardware display modes.`;
}
async function loadDisplay(){
  try { renderDisplay(await fetchJson('/api/sys/display')); }
  catch (e) { document.getElementById('displayStatus').textContent = 'Error: ' + e.message; }
}
async function applySelectedRes(){
  const raw = val('resSelect');
  const m = raw.match(/(\d+)x(\d+)@(\d+)/);
  if (!m) return;
  try { renderDisplay(await fetchJson('/api/sys/display', 'POST', { action:'resolution', width:parseInt(m[1]), height:parseInt(m[2]), hz:parseInt(m[3]) })); }
  catch (e) { document.getElementById('displayStatus').textContent = 'Error: ' + e.message; }
}
async function applyWinDpi(){
  const pct = parseInt(val('winDpiSelect')) || 100;
  try { renderDisplay(await fetchJson('/api/sys/display', 'POST', { action:'dpi', percent:pct })); }
  catch (e) { document.getElementById('displayStatus').textContent = 'Error: ' + e.message; }
}

function resetAutoTimer(){
  if (autoTimer) clearInterval(autoTimer);
  if (document.getElementById('autoSyncToggle').checked) autoTimer = setInterval(loadStatus, 20000);
}

loadStatus();
resetAutoTimer();
</script>
</body>
</html>
""";
}
