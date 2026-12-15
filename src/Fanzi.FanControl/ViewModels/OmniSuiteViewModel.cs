using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v6.0.0 Omni Suite ViewModel powering all 7 Dedicated 3D Physical Folder Workspaces:
/// 1) net-pcap (Wi-Fi dBm &amp; Congestion, Traceroute, DNS/WHOIS/Ports, App Flows + Wireshark .pcap, RSS, Proxy/DNS)
/// 2) phone-lab (Zero-Root ADB + Shizuku Battery Lab, UI/Dev Tweaks, Thermal &amp; Specs)
/// 3) phone-terminal (Dedicated Phone Terminal with folder creator &amp; working directory switcher)
/// 4) vault-files (Smart Junk/Duplicate Cards, Unused Apps, Full File Manager, AES-256-GCM Safe Folder, Offline Quick Share)
/// 5) ble-gatt (BLE Scanner, Raw Adv Packets &amp; IoT GATT Read/Write Debugger)
/// 6) focus-lockout (Strict Unbypassable Timed/Scheduled/Zone Focus Lockout)
/// 7) antivirus-proxy (Threat Repo Updater, Malware/Spyware/Proxy Scanner &amp; 1-Click Quarantine/Fix)
/// </summary>
public partial class OmniSuiteViewModel : ViewModelBase, IDisposable
{
    private readonly AdvancedNetworkDiagService _net = new();
    private readonly PhoneCompanionService _phone = new();
    private readonly VaultFileShareService _vault = new();
    private readonly BleGattDebuggerService _ble = new();
    private readonly FocusLockoutAntivirusService _sec = new();

    // ── Active Omni Folder Key (empty = show standard 12-tab TabControl) ──────
    [ObservableProperty] private string _activeFolder = "";

    public bool IsOmniActive => !string.IsNullOrEmpty(ActiveFolder);
    public bool IsNetPcapFolder => ActiveFolder == "net-pcap";
    public bool IsPhoneLabFolder => ActiveFolder == "phone-lab";
    public bool IsPhoneTerminalFolder => ActiveFolder == "phone-terminal";
    public bool IsVaultFilesFolder => ActiveFolder == "vault-files";
    public bool IsBleGattFolder => ActiveFolder == "ble-gatt";
    public bool IsFocusLockoutFolder => ActiveFolder == "focus-lockout";
    public bool IsAntivirusFolder => ActiveFolder == "antivirus-proxy";

    partial void OnActiveFolderChanged(string value)
    {
        OnPropertyChanged(nameof(IsOmniActive));
        OnPropertyChanged(nameof(IsNetPcapFolder));
        OnPropertyChanged(nameof(IsPhoneLabFolder));
        OnPropertyChanged(nameof(IsPhoneTerminalFolder));
        OnPropertyChanged(nameof(IsVaultFilesFolder));
        OnPropertyChanged(nameof(IsBleGattFolder));
        OnPropertyChanged(nameof(IsFocusLockoutFolder));
        OnPropertyChanged(nameof(IsAntivirusFolder));
    }

    [RelayCommand]
    public void SelectFolder(string? folderKey)
    {
        ActiveFolder = folderKey ?? "";
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 1. NET · WI-FI · DNS · WHOIS · PORTS · PCAP · RSS · PROXY
    // ══════════════════════════════════════════════════════════════════════════

    [ObservableProperty] private string _netTargetHost = "ionity.today";
    [ObservableProperty] private string _netRssUrl = "https://www.cisa.gov/cybersecurity-advisories/all.xml";
    [ObservableProperty] private string _wifiSummaryText = "Click 'Analyze Wi-Fi dBm' to measure signal strength, channel overlap & router dead-zone placement.";
    [ObservableProperty] private string _netDiagOutput = "Run Multi-Hop Traceroute, DNS (A/AAAA/MX/TXT), WHOIS, or TCP+UDP Port Scan.";
    [ObservableProperty] private string _pcapStatusText = "Inspect active outbound app connections and export directly to Wireshark (.pcap).";
    [ObservableProperty] private string _proxyDnsText = "Click 'Audit Proxy & DNS' to inspect WinINET proxy & switch to Cloudflare/Quad9/AdGuard DNS.";
    [ObservableProperty] private string _rssOutputText = "Scan live CISA / security RSS threat advisories.";
    [ObservableProperty] private bool _isNetBusy;

    public ObservableCollection<OutboundConnectionEntry> OutboundConnections { get; } = new();

    [RelayCommand]
    private async Task AnalyzeWifiSignalAsync()
    {
        IsNetBusy = true;
        try
        {
            var r = await _net.AnalyzeWifiSignalAsync();
            var sb = new StringBuilder();
            sb.AppendLine($"SSID: {r.Ssid}  |  BSSID: {r.Bssid}  |  Band: {r.Band} (Ch {r.Channel})");
            sb.AppendLine($"Signal: {r.SignalPercent}% ({r.SignalDbm:F1} dBm)  |  Zone: {r.ZoneRating}  |  Congestion: {r.CongestionGrade} ({r.OverlappingNeighbors} overlap)");
            sb.AppendLine($"Router Placement Advice: {r.RouterAdvice}");
            if (r.Neighbors.Count > 0)
            {
                sb.AppendLine($"Nearby Networks ({r.Neighbors.Count}):");
                foreach (var n in r.Neighbors.Take(8))
                    sb.AppendLine($"  • {n.Ssid} [{n.Bssid}]  Ch {n.Channel}  {n.SignalDbm:F1} dBm ({n.SignalPercent}%)  {n.Auth}");
            }
            WifiSummaryText = sb.ToString().TrimEnd();
        }
        finally { IsNetBusy = false; }
    }

    [RelayCommand]
    private async Task RunTracerouteAsync()
    {
        IsNetBusy = true;
        try
        {
            var hops = await _net.RunTracerouteAsync(NetTargetHost, 16);
            NetDiagOutput = string.Join(Environment.NewLine,
                hops.Select(h => $"Hop {h.Hop,2}: {h.Address,-16} ({h.Hostname}) — {h.RoundtripMs} ms [{h.Status}]"));
        }
        finally { IsNetBusy = false; }
    }

    [RelayCommand]
    private async Task RunDnsLookupAsync()
    {
        IsNetBusy = true;
        try
        {
            var recs = await _net.QueryDnsRecordsAsync(NetTargetHost, "ALL");
            NetDiagOutput = recs.Count == 0
                ? $"No DNS records returned for {NetTargetHost}."
                : string.Join(Environment.NewLine, recs.Select(r => $"[{r.RecordType,-5}] {r.Domain} -> {r.Value} (TTL {r.TtlSeconds}s)"));
        }
        finally { IsNetBusy = false; }
    }

    [RelayCommand]
    private async Task RunWhoisAsync()
    {
        IsNetBusy = true;
        try
        {
            var w = await _net.QueryWhoisAsync(NetTargetHost);
            NetDiagOutput = $"WHOIS {w.Target} (via {w.ServerUsed})\nRegistrar: {w.Registrar}\nOrg: {w.Organization}\nCreated: {w.CreatedDate} | Expires: {w.ExpiryDate}\n\n{w.RawExcerpt}";
        }
        finally { IsNetBusy = false; }
    }

    [RelayCommand]
    private async Task RunPortScanAsync()
    {
        IsNetBusy = true;
        try
        {
            var open = await _net.ScanPortsAsync(NetTargetHost, null, includeUdp: true);
            NetDiagOutput = open.Count == 0
                ? $"No common open TCP/UDP ports responded on {NetTargetHost}."
                : string.Join(Environment.NewLine, open.Select(p => $"{p.Protocol,-3} {p.Port,5}  {p.State,-6}  {p.ServiceName} ({p.LatencyMs} ms)"));
        }
        finally { IsNetBusy = false; }
    }

    [RelayCommand]
    private async Task InspectConnectionsAsync()
    {
        IsNetBusy = true;
        try
        {
            var flows = await _net.InspectOutboundConnectionsAsync();
            OutboundConnections.Clear();
            foreach (var f in flows.Take(35)) OutboundConnections.Add(f);
            PcapStatusText = $"Captured {flows.Count} live outbound app flows ({flows.Select(f => f.ProcessName).Distinct().Count()} apps). Ready to export .pcap for Wireshark.";
        }
        finally { IsNetBusy = false; }
    }

    [RelayCommand]
    private async Task ExportPcapAsync()
    {
        IsNetBusy = true;
        try
        {
            var res = await _net.ExportConnectionsToPcapAsync(null, OutboundConnections.Count > 0 ? OutboundConnections.ToList() : null);
            PcapStatusText = res.Ok ? $"✓ {res.Message} Saved: {res.Path}" : res.Message;
        }
        finally { IsNetBusy = false; }
    }

    [RelayCommand]
    private async Task ScanRssAsync()
    {
        IsNetBusy = true;
        try
        {
            var items = await _net.ScanRssFeedAsync(NetRssUrl);
            RssOutputText = string.Join(Environment.NewLine, items.Select(i => $"[{i.Severity}] {i.Title} ({i.Published})"));
        }
        finally { IsNetBusy = false; }
    }

    [RelayCommand]
    private void AuditProxyDns()
    {
        var s = _net.GetProxyDnsStatus();
        ProxyDnsText = $"Proxy Enabled: {s.ProxyEnabled} ({s.ProxyServer})\nCurrent DNS: {s.CurrentDnsServers}\n{s.SecuritySummary}";
    }

    [RelayCommand]
    private void ResetHijackedProxy()
    {
        var r = _net.SetSystemProxy(false);
        ProxyDnsText = r.Message;
    }

    [RelayCommand]
    private async Task ApplySecureDnsAsync(string? preset)
    {
        var r = await _net.ApplySecureDnsPresetAsync(preset ?? "cloudflare");
        ProxyDnsText = r.Message;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 2. PHONE · BATTERY LAB · UI/DEV TWEAKS · SHIZUKU · SPECS
    // ══════════════════════════════════════════════════════════════════════════

    [ObservableProperty] private string _phoneWirelessIp = "192.168.1.50:5555";
    [ObservableProperty] private string _phonePairCode = "";
    [ObservableProperty] private int _phoneDesignMah = 5000;
    [ObservableProperty] private int _phoneChargeAlarmLimit = 80;
    [ObservableProperty] private string _phoneBatterySummary = "Connect Android via USB or Wireless Debugging (Zero-Root / No Jailbreak). Click 'Read Battery Lab'.";
    [ObservableProperty] private string _phoneSpecsSummary = "Click 'Read Full Phone Specs & Thermal' for SoC, RAM, Display, OS Update & Thermal zones.";
    [ObservableProperty] private string _phoneTweakStatus = "Zero-Root Special Permissions Engine Ready (Status Bar, Immersive Mode, Airplane Mode, 0.25x/0.75x Animations, Shizuku).";
    [ObservableProperty] private string _phoneImmersivePackage = "*";
    [ObservableProperty] private string _phoneShizukuTargetPkg = "com.aistra.hail";
    [ObservableProperty] private bool _hideBtIcon = true;
    [ObservableProperty] private bool _hideWifiIcon;
    [ObservableProperty] private bool _hideAlarmIcon = true;
    [ObservableProperty] private bool _hideNfcIcon = true;
    [ObservableProperty] private bool _hideBatteryIcon;
    [ObservableProperty] private bool _airplaneKeepBluetooth = true;
    [ObservableProperty] private bool _airplaneKeepWifi = true;

    [RelayCommand]
    private async Task ConnectWirelessPhoneAsync()
    {
        var r = await _phone.ConnectWirelessAdbAsync(PhoneWirelessIp);
        PhoneTweakStatus = r.Output;
    }

    [RelayCommand]
    private async Task ReadPhoneBatteryLabAsync()
    {
        var b = await _phone.ReadBatteryLabAsync(null, PhoneDesignMah, PhoneChargeAlarmLimit);
        var sb = new StringBuilder();
        sb.AppendLine($"Connected: {b.DeviceConnected} | Level: {b.LevelPercent}% ({b.ChargerType})");
        sb.AppendLine($"Real Health: {b.HealthPercent:F1}%  |  Est. Full: {b.EstimatedFullCapacityMah:F0} mAh / Factory {b.DesignCapacityMah} mAh  |  Cycles: {b.CycleCount}");
        sb.AppendLine($"Live Charging: {b.LiveCurrentMa:F0} mA  ·  {b.VoltageV:F2} V  ·  {b.ChargingWatts:F1} W  ·  Temp: {b.TemperatureC:F1} °C");
        sb.AppendLine($"Deep Sleep: {b.DeepSleepPercent:F0}%  |  {b.WakeLockSummary}");
        sb.AppendLine($"Charge Alarm ({b.ChargeAlarmLimitPercent}%): {(b.ChargeAlarmTriggered ? "🔔 ALARM TRIGGERED — UNPLUG NOW!" : "Armed")}");
        if (b.TopAppDrain.Count > 0)
        {
            sb.AppendLine("Top App Power Drain:");
            foreach (var app in b.TopAppDrain.Take(6))
                sb.AppendLine($"  • {app.PackageOrUid}: {app.DrainMah:F1} mAh ({app.PercentOfTotal:F1}%)");
        }
        sb.AppendLine(b.StatusNote);
        PhoneBatterySummary = sb.ToString().TrimEnd();
    }

    [RelayCommand]
    private async Task ReadPhoneSpecsThermalAsync()
    {
        var s = await _phone.GetFullPhoneSpecsAndThermalAsync();
        PhoneSpecsSummary = s.RawSpecsText;
    }

    [RelayCommand]
    private async Task ApplyStatusBarIconsAsync()
    {
        var list = new List<string>();
        if (HideBtIcon) list.Add("bluetooth");
        if (HideWifiIcon) list.Add("wifi");
        if (HideAlarmIcon) list.Add("alarm_clock");
        if (HideNfcIcon) list.Add("nfc");
        if (HideBatteryIcon) list.Add("battery");
        var r = await _phone.ApplyStatusBarHiddenIconsAsync(list);
        PhoneTweakStatus = r.Message;
    }

    [RelayCommand]
    private async Task RestoreStatusBarIconsAsync()
    {
        var r = await _phone.ApplyStatusBarHiddenIconsAsync(Array.Empty<string>());
        PhoneTweakStatus = r.Message;
    }

    [RelayCommand]
    private async Task ApplyImmersiveModeAsync(string? mode)
    {
        var r = await _phone.ApplyImmersiveModeAsync(mode ?? "full", PhoneImmersivePackage);
        PhoneTweakStatus = r.Message;
    }

    [RelayCommand]
    private async Task ApplyAirplaneModeRadiosAsync()
    {
        var r = await _phone.ApplyAirplaneModeBehaviorAsync(AirplaneKeepBluetooth, AirplaneKeepWifi);
        PhoneTweakStatus = r.Message;
    }

    [RelayCommand]
    private async Task ApplyAnimationScaleAsync(string? scaleText)
    {
        if (!double.TryParse(scaleText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double sc))
            sc = 0.75;
        var r = await _phone.ApplyAnimationScaleAsync(sc);
        PhoneTweakStatus = r.Message;
    }

    [RelayCommand]
    private async Task ApplyPhoneSystemTweakAsync(string? key)
    {
        var r = await _phone.ApplySystemPowerDisplayTweakAsync(key ?? "dark_mode", true);
        PhoneTweakStatus = r.Message;
    }

    [RelayCommand]
    private async Task StartShizukuAsync()
    {
        var r = await _phone.StartShizukuAsync();
        PhoneTweakStatus = r.Message;
    }

    [RelayCommand]
    private async Task GrantShizukuAppPermsAsync(string? pkg)
    {
        string target = string.IsNullOrWhiteSpace(pkg) ? PhoneShizukuTargetPkg : pkg;
        var r = await _phone.GrantSpecialPermissionsAsync(target);
        PhoneTweakStatus = r.Message;
    }

    [RelayCommand]
    private async Task OpenPhoneOsUpdateAsync()
    {
        var r = await _phone.OpenPhoneSystemUpdateAsync();
        PhoneTweakStatus = r.Message;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 3. DEDICATED PHONE TERMINAL
    // ══════════════════════════════════════════════════════════════════════════

    [ObservableProperty] private string _terminalWorkingFolder = "/sdcard";
    [ObservableProperty] private string _terminalNewFolderPath = "/sdcard/FANZi-Workspace";
    [ObservableProperty] private string _terminalCommandInput = "ls -la";
    [ObservableProperty] private string _terminalOutputLog = "FANZi Phone Terminal v6.0 Ready (Zero-Root ADB shell + Local Workspace fallback).\nSelect or create a working folder above and run any command.";
    public ObservableCollection<string> TerminalFolders { get; } = new() { "/sdcard", "/sdcard/Download", "/sdcard/DCIM", "/sdcard/Documents", "/data/local/tmp" };

    [RelayCommand]
    private void PickTerminalFolder(string? folder)
    {
        if (!string.IsNullOrWhiteSpace(folder)) TerminalWorkingFolder = folder;
    }

    [RelayCommand]
    private async Task CreateTerminalFolderAsync()
    {
        var r = await _phone.CreateTerminalFolderAsync(TerminalNewFolderPath);
        if (r.Ok)
        {
            TerminalWorkingFolder = r.FolderPath;
            if (!TerminalFolders.Contains(r.FolderPath)) TerminalFolders.Add(r.FolderPath);
        }
        TerminalOutputLog = $"$ mkdir -p {TerminalNewFolderPath}\n{r.Message}\n\n" + TerminalOutputLog;
    }

    [RelayCommand]
    private async Task RunTerminalCommandAsync()
    {
        var res = await _phone.ExecuteTerminalCommandAsync(TerminalWorkingFolder, TerminalCommandInput);
        string mode = res.UsedAdb ? "ADB-PHONE" : "LOCAL-SANDBOX";
        TerminalOutputLog = $"[{mode} {res.WorkingDirectory}]$ {res.Command}\n{res.Output}\n────────────────────────────────────\n" + TerminalOutputLog;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 4. SMART CLEANUP CARDS · UNUSED APPS · FILE MANAGER · SAFE VAULT · QUICK SHARE
    // ══════════════════════════════════════════════════════════════════════════

    [ObservableProperty] private string _fileManagerFolder = "downloads";
    [ObservableProperty] private string _fileManagerSearch = "";
    [ObservableProperty] private string _cleanupSummaryText = "Click 'Scan Smart Cleanup Cards' to find SHA-256 duplicates, blurry images, old screenshots, memes, and large videos.";
    [ObservableProperty] private string _unusedAppsSummary = "Click 'Find Unused Apps' to discover heavy rarely-used apps to uninstall.";
    [ObservableProperty] private string _fileManagerOutput = "Browse Downloads, Images, Audio, Documents or enter any path.";
    [ObservableProperty] private string _vaultPinInput = "";
    [ObservableProperty] private string _vaultFilePathInput = "";
    [ObservableProperty] private string _vaultStatusText = "Safe Folder Locked (AES-256-GCM + PBKDF2-SHA256 100k). Enter a 4+ digit PIN to initialize or unlock.";
    [ObservableProperty] private string _quickShareStatusText = "Offline Peer-to-Peer Quick Share stopped — zero internet / mobile data needed.";

    public ObservableCollection<SmartCleanupCard> CleanupCards { get; } = new();
    public ObservableCollection<SafeVaultItem> VaultItems { get; } = new();

    [RelayCommand]
    private async Task ScanSmartCleanupAsync()
    {
        CleanupSummaryText = "Scanning storage for SHA-256 duplicates, blurry/tiny images, old screenshots, memes & large videos…";
        var cards = await _vault.ScanSmartCleanupCardsAsync();
        CleanupCards.Clear();
        foreach (var c in cards) CleanupCards.Add(c);
        long total = cards.Sum(c => c.TotalBytes);
        CleanupSummaryText = $"Found {cards.Sum(c => c.ItemCount)} cleanup suggestions totaling {VaultFileShareService.FormatBytes(total)}.";
    }

    [RelayCommand]
    private async Task FindUnusedAppsAsync()
    {
        var apps = await _vault.FindUnusedAppsAsync();
        UnusedAppsSummary = string.Join(Environment.NewLine,
            apps.Take(16).Select(a => $"• {a.Name} ({a.EstimatedSizeMb:F1} MB) — {a.Publisher} [{a.InstallDate}]"));
    }

    [RelayCommand]
    private void BrowseFiles(string? folderOverride)
    {
        if (!string.IsNullOrWhiteSpace(folderOverride)) FileManagerFolder = folderOverride;
        string resolved = _vault.ResolveQuickFolder(FileManagerFolder);
        var entries = _vault.ListDirectory(resolved, FileManagerSearch);
        FileManagerOutput = $"Path: {resolved} ({entries.Count} items)\n" +
            string.Join(Environment.NewLine, entries.Take(35).Select(e => $"{(e.IsDirectory ? "📁" : "📄")} {e.Name,-38} {e.SizeText,10}  [{e.Category}]  {e.ModifiedText}"));
    }

    [RelayCommand]
    private void UnlockSafeVault()
    {
        var r = _vault.InitializeOrUnlockVault(VaultPinInput);
        VaultStatusText = r.Message;
        VaultItems.Clear();
        foreach (var item in _vault.ListVaultItems()) VaultItems.Add(item);
    }

    [RelayCommand]
    private void LockSafeVault()
    {
        _vault.LockVault();
        VaultItems.Clear();
        VaultStatusText = "Safe Folder Locked — AES-256-GCM key zeroed from RAM.";
    }

    [RelayCommand]
    private async Task EncryptFileIntoVaultAsync()
    {
        var r = await _vault.ImportFileToVaultAsync(VaultFilePathInput, removeOriginal: false);
        VaultStatusText = r.Message;
        VaultItems.Clear();
        foreach (var item in _vault.ListVaultItems()) VaultItems.Add(item);
    }

    [RelayCommand]
    private void ToggleQuickShare()
    {
        var st = _vault.GetQuickShareStatus();
        if (st.IsRunning)
        {
            _vault.StopQuickShareServer();
            QuickShareStatusText = "Offline Quick Share stopped.";
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(VaultFilePathInput)) _vault.StageQuickShareFile(VaultFilePathInput);
            var started = _vault.StartQuickShareServer();
            QuickShareStatusText = $"LIVE: {started.LocalUrl}  |  PIN: {started.PinCode}  |  {started.Instructions}";
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 5. BLE & IOT GATT HARDWARE DEBUGGER
    // ══════════════════════════════════════════════════════════════════════════

    [ObservableProperty] private string _bleOutputText = "Scan nearby BLE peripherals (ESP32, Raspberry Pi, sensors) & inspect raw advertising hex packets.";
    [ObservableProperty] private string _bleSelectedDevice = "ESP32-IoT";
    [ObservableProperty] private string _bleCharacteristicUuid = "6e400002-b5a3-f393-e0a9-e50e24dcca9e";
    [ObservableProperty] private string _blePayloadInput = "AA 55 01 0F";
    [ObservableProperty] private string _bleGattLog = "Select a BLE device and click 'Inspect GATT Services' or Read/Write characteristic payloads.";

    [RelayCommand]
    private async Task ScanBleAsync()
    {
        var devs = await _ble.ScanBleDevicesAsync();
        BleOutputText = string.Join(Environment.NewLine,
            devs.Select(d => $"• {d.Name} [{d.Address}]  {d.RssiDbm} dBm  ({d.DeviceType} · {d.ManufacturerHint})\n   ADV HEX: {d.RawAdvertisingHex}"));
        if (devs.Count > 0) BleSelectedDevice = devs[0].Name;
    }

    [RelayCommand]
    private async Task InspectBleGattAsync()
    {
        var chars = await _ble.InspectGattServicesAsync(BleSelectedDevice);
        BleGattLog = $"GATT Profile for {BleSelectedDevice}:\n" +
            string.Join(Environment.NewLine, chars.Select(c => $"• {c.ServiceName}\n   Char {c.CharacteristicUuid} [{c.Properties}]  HEX={c.LastHexValue}  UTF8='{c.LastUtf8Value}'"));
    }

    [RelayCommand]
    private async Task WriteBleGattHexAsync()
    {
        var r = await _ble.WriteOrReadCharacteristicAsync(BleSelectedDevice, BleCharacteristicUuid, BlePayloadInput, isHex: true, isWrite: true);
        BleGattLog = $"{r.Message}\n" + BleGattLog;
    }

    [RelayCommand]
    private async Task ReadBleGattAsync()
    {
        var r = await _ble.WriteOrReadCharacteristicAsync(BleSelectedDevice, BleCharacteristicUuid, "", isHex: false, isWrite: false);
        BleGattLog = $"{r.Message} => UTF8='{r.Utf8Value}' HEX={r.HexValue}\n" + BleGattLog;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 6. STRICT UNBYPASSABLE FOCUS LOCKOUT
    // ══════════════════════════════════════════════════════════════════════════

    [ObservableProperty] private string _lockoutPcAppsInput = "steam,discord,epicgameslauncher";
    [ObservableProperty] private string _lockoutPhonePkgsInput = "com.zhiliaoapp.musically,com.instagram.android";
    [ObservableProperty] private int _lockoutDurationMinutes = 30;
    [ObservableProperty] private string _lockoutZoneNote = "Deep Work Schedule / Office Wi-Fi";
    [ObservableProperty] private string _lockoutEmergencyPhraseInput = "";
    [ObservableProperty] private string _lockoutStatusText = "Unlocked — configure apps/packages & duration to engage a tamper-sealed strict lockout.";

    public bool IsStrictLockoutActive => _sec.IsLockoutActive;

    [RelayCommand]
    private void RefreshLockoutStatus()
    {
        var st = _sec.GetLockoutState();
        LockoutStatusText = st.IsActive
            ? $"🔒 STRICT LOCKOUT ACTIVE ({st.RemainingText}) · Blocked PC: [{string.Join(", ", st.BlockedPcApps)}] · Settings LOCKED · Kills: {st.EnforcedKillsCount}"
            : "🔓 No active Focus Lockout — all settings unlocked.";
        OnPropertyChanged(nameof(IsStrictLockoutActive));
    }

    [RelayCommand]
    private void StartStrictLockout()
    {
        var pc = LockoutPcAppsInput.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var ph = LockoutPhonePkgsInput.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var r = _sec.StartStrictLockout(pc, ph, LockoutDurationMinutes, LockoutZoneNote);
        LockoutStatusText = r.Message;
        OnPropertyChanged(nameof(IsStrictLockoutActive));
    }

    [RelayCommand]
    private void EmergencyUnlockLockout()
    {
        var r = _sec.AttemptEmergencyUnlock(LockoutEmergencyPhraseInput);
        LockoutStatusText = r.Message;
        OnPropertyChanged(nameof(IsStrictLockoutActive));
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 7. ANTIVIRUS · MALWARE · SPYWARE SCANNER & INSTANT FIX
    // ══════════════════════════════════════════════════════════════════════════

    [ObservableProperty] private string _avScanFolder = "";
    [ObservableProperty] private string _avStatusText = "Threat Engine Ready — update MalwareBazaar SHA-256 definitions and scan system + files.";
    public ObservableCollection<ThreatFinding> ThreatFindings { get; } = new();

    [RelayCommand]
    private async Task UpdateAntivirusDefsAsync()
    {
        AvStatusText = "Syncing latest malware SHA-256 indicators from threat-intel repo…";
        var r = await _sec.UpdateThreatDefinitionsAsync();
        AvStatusText = r.Message;
    }

    [RelayCommand]
    private async Task RunAntivirusScanAsync()
    {
        AvStatusText = "Scanning running processes, startup persistence, hosts file, WinINET proxy & target files…";
        var sum = await _sec.RunSecurityScanAsync(AvScanFolder, scanSystemHooks: true);
        ThreatFindings.Clear();
        foreach (var f in sum.Findings) ThreatFindings.Add(f);
        AvStatusText = $"{sum.StatusText} (Last repo sync: {sum.LastRepoUpdateUtc})";
    }

    [RelayCommand]
    private void QuarantineAndFixAllThreats()
    {
        var r = _sec.QuarantineAndFixAll(ThreatFindings.ToList());
        AvStatusText = r.Message;
        if (r.FixedCount > 0) ThreatFindings.Clear();
    }

    public void Dispose() => _vault.Dispose();
}
