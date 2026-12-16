using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// Network Advisor partial for <see cref="NetworkManagerViewModel"/>:
/// Easy IP / DHCP / DNS Changer + LAN / Wi-Fi / Bluetooth Scanner + Security Rating Engine.
/// </summary>
public sealed partial class NetworkManagerViewModel
{
    private readonly NetworkAdvisorService _advisor = new();
    private readonly SystemControlHubService _netSysHub = new();

    // Sub-tab switcher: 0 = Traffic & NetLimiter, 1 = Network Advisor & Security, 2 = Wi-Fi / BT / All Connections
    public IReadOnlyList<string> NetworkSectionOptions { get; } = new[]
    {
        "Traffic & NetLimiter",
        "Network Advisor & IP Changer",
        "Wi-Fi, Bluetooth & All Connections"
    };

    [ObservableProperty] private int _networkSectionIndex;
    public bool IsTrafficSection => NetworkSectionIndex == 0;
    public bool IsAdvisorSection => NetworkSectionIndex == 1;
    public bool IsRadiosSection => NetworkSectionIndex == 2;

    partial void OnNetworkSectionIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsTrafficSection));
        OnPropertyChanged(nameof(IsAdvisorSection));
        OnPropertyChanged(nameof(IsRadiosSection));
        if (value == 1 && AdvisorAdapters.Count == 0)
            RefreshAdvisorAdapters();
        if (value == 2 && NetRadioConnections.Count == 0)
            _ = ScanNetRadiosAsync();
    }

    public ObservableCollection<RadioConnectionEntry> NetRadioConnections { get; } = new();
    [ObservableProperty] private string _netRadiosStatus = "Click 'Scan Connections' to inspect Wi-Fi, Bluetooth & Ethernet radios or toggle any switch below.";

    [RelayCommand]
    private async Task ScanNetRadiosAsync()
    {
        var items = await _netSysHub.GetConnectionStatesAsync(_cts.Token);
        NetRadioConnections.Clear();
        foreach (var item in items) NetRadioConnections.Add(item);
        NetRadiosStatus = $"Detected {items.Count} wireless radios & adapters ({items.Count(i => i.IsEnabled)} active).";
    }

    [RelayCommand]
    private async Task SetNetWifiAsync(string? onOff)
    {
        bool enable = !string.Equals(onOff, "off", StringComparison.OrdinalIgnoreCase);
        var r = await _netSysHub.SetRadioKindStateAsync("WiFi", enable, _cts.Token);
        NetRadiosStatus = r.Message;
        ShowPopup("Wi-Fi Radio", enable ? "ON" : "OFF", r.Message);
        await ScanNetRadiosAsync();
    }

    [RelayCommand]
    private async Task SetNetBluetoothAsync(string? onOff)
    {
        bool enable = !string.Equals(onOff, "off", StringComparison.OrdinalIgnoreCase);
        var r = await _netSysHub.SetRadioKindStateAsync("Bluetooth", enable, _cts.Token);
        NetRadiosStatus = r.Message;
        ShowPopup("Bluetooth Radio", enable ? "ON" : "OFF", r.Message);
        await ScanNetRadiosAsync();
    }

    [RelayCommand]
    private async Task SetNetAllConnectionsAsync(string? onOff)
    {
        bool enable = !string.Equals(onOff, "off", StringComparison.OrdinalIgnoreCase);
        var r = await _netSysHub.SetAllConnectionsStateAsync(enable, _cts.Token);
        NetRadiosStatus = r.Message;
        ShowPopup("All Connections", enable ? "RESTORED" : "ALL OFF", r.Message);
        await ScanNetRadiosAsync();
    }

    public ObservableCollection<AdapterIpConfig> AdvisorAdapters { get; } = new();
    public ObservableCollection<LanDeviceItem> LanDevices { get; } = new();
    public ObservableCollection<WifiNetworkItem> WifiNetworks { get; } = new();
    public ObservableCollection<BluetoothDeviceItem> BluetoothDevices { get; } = new();

    [ObservableProperty] private AdapterIpConfig? _selectedAdvisorAdapter;
    [ObservableProperty] private string _editIpAddress = "";
    [ObservableProperty] private string _editSubnetMask = "255.255.255.0";
    [ObservableProperty] private string _editGateway = "";
    [ObservableProperty] private string _editPrimaryDns = "1.1.1.1";
    [ObservableProperty] private string _editSecondaryDns = "1.0.0.1";
    [ObservableProperty] private string _ipChangeStatus = "Pick an adapter to switch between DHCP, Static IP, or fast DNS (Cloudflare / Google / Quad9).";

    [ObservableProperty] private bool _isAdvisorScanning;
    [ObservableProperty] private string _advisorStatus = "Click 'Scan Network & Rate Security' to scan LAN computers, Wi-Fi networks, and Bluetooth devices.";
    [ObservableProperty] private int _securityScore = 100;
    [ObservableProperty] private string _securityGrade = "READY";
    [ObservableProperty] private string _securityGradeColor = "#38BDF8";
    [ObservableProperty] private string _securityHeadline = "Run a scan to evaluate LAN, Wi-Fi, and Bluetooth security posture.";
    [ObservableProperty] private int _lanDeviceCount;
    [ObservableProperty] private int _wifiNetworkCount;
    [ObservableProperty] private int _bluetoothDeviceCount;

    partial void OnSelectedAdvisorAdapterChanged(AdapterIpConfig? value)
    {
        if (value is null) return;
        EditIpAddress = value.IpAddress;
        EditSubnetMask = string.IsNullOrWhiteSpace(value.SubnetMask) ? "255.255.255.0" : value.SubnetMask;
        EditGateway = value.Gateway;
        var dnsParts = value.DnsServers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        EditPrimaryDns = dnsParts.Length > 0 ? dnsParts[0] : "1.1.1.1";
        EditSecondaryDns = dnsParts.Length > 1 ? dnsParts[1] : "1.0.0.1";
    }

    [RelayCommand]
    private void SelectNetworkSection(string indexStr)
    {
        if (int.TryParse(indexStr, out int idx))
            NetworkSectionIndex = idx;
    }

    [RelayCommand]
    private void RefreshAdvisorAdapters()
    {
        var adapters = _advisor.GetAdapters();
        AdvisorAdapters.Clear();
        foreach (var a in adapters) AdvisorAdapters.Add(a);
        SelectedAdvisorAdapter = AdvisorAdapters.FirstOrDefault(a => a.IsUp) ?? AdvisorAdapters.FirstOrDefault();
    }

    [RelayCommand]
    private async Task ApplyDhcpAsync()
    {
        if (SelectedAdvisorAdapter is null) { IpChangeStatus = "Select a network adapter first."; return; }
        var (ok, msg) = await _advisor.ApplyDhcpAsync(SelectedAdvisorAdapter.Name, _cts.Token);
        IpChangeStatus = msg;
        ShowPopup(ok ? "DHCP Enabled" : "IP Update Notice", ok ? "AUTO IP" : "ADMIN", msg);
        if (ok) RefreshAdvisorAdapters();
    }

    [RelayCommand]
    private async Task ApplyStaticIpAsync()
    {
        if (SelectedAdvisorAdapter is null) { IpChangeStatus = "Select a network adapter first."; return; }
        var (ok, msg) = await _advisor.ApplyStaticIpAsync(
            SelectedAdvisorAdapter.Name, EditIpAddress, EditSubnetMask, EditGateway, EditPrimaryDns, EditSecondaryDns, _cts.Token);
        IpChangeStatus = msg;
        ShowPopup(ok ? "Static IP Applied" : "IP Update Notice", ok ? EditIpAddress : "CHECK", msg);
        if (ok) RefreshAdvisorAdapters();
    }

    [RelayCommand]
    private async Task ApplyDnsPresetAsync(string preset)
    {
        if (SelectedAdvisorAdapter is null) { IpChangeStatus = "Select a network adapter first."; return; }
        var (p1, p2, label) = preset switch
        {
            "cloudflare" => ("1.1.1.1", "1.0.0.1", "Cloudflare 1.1.1.1"),
            "google" => ("8.8.8.8", "8.8.4.4", "Google 8.8.8.8"),
            "quad9" => ("9.9.9.9", "149.112.112.112", "Quad9 Security DNS"),
            _ => ("1.1.1.1", "1.0.0.1", "Cloudflare 1.1.1.1")
        };
        EditPrimaryDns = p1;
        EditSecondaryDns = p2;
        var (ok, msg) = await _advisor.ApplyDnsAsync(SelectedAdvisorAdapter.Name, p1, p2, _cts.Token);
        IpChangeStatus = msg;
        ShowPopup(ok ? "DNS Updated" : "DNS Notice", label, msg);
        if (ok) RefreshAdvisorAdapters();
    }

    [RelayCommand]
    private async Task RunNetworkAdvisorScanAsync()
    {
        if (IsAdvisorScanning) return;
        IsAdvisorScanning = true;
        try
        {
            if (AdvisorAdapters.Count == 0) RefreshAdvisorAdapters();
            var progress = new Progress<string>(s => AdvisorStatus = s);
            var summary = await _advisor.ScanAllAsync(progress, _cts.Token);

            LanDevices.Clear();
            foreach (var d in summary.LanDevices) LanDevices.Add(d);
            WifiNetworks.Clear();
            foreach (var w in summary.WifiNetworks) WifiNetworks.Add(w);
            BluetoothDevices.Clear();
            foreach (var b in summary.BluetoothDevices) BluetoothDevices.Add(b);

            LanDeviceCount = LanDevices.Count;
            WifiNetworkCount = WifiNetworks.Count;
            BluetoothDeviceCount = BluetoothDevices.Count;
            SecurityScore = summary.OverallScore;
            SecurityGrade = $"{summary.OverallGrade} ({summary.OverallScore}/100)";
            SecurityGradeColor = summary.OverallColor;
            SecurityHeadline = summary.HeadlineAdvice;

            ShowPopup("Network Security Scan", SecurityGrade, $"{LanDeviceCount} LAN · {WifiNetworkCount} Wi-Fi · {BluetoothDeviceCount} Bluetooth");
        }
        catch (Exception ex)
        {
            AdvisorStatus = $"Scan error: {ex.Message}";
        }
        finally
        {
            IsAdvisorScanning = false;
        }
    }
}
