using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;

namespace Fanzi.FanControl.ViewModels;

public sealed partial class NetworkManagerViewModel : ViewModelBase, IDisposable
{
    private readonly NetworkMonitorService _service = new();
    private readonly PortScannerService _portScanner = new();
    private readonly System.Timers.Timer _timer;
    private readonly CancellationTokenSource _cts = new();

    public ObservableCollection<NetworkAdapterStats> Adapters { get; } = new();
    public ObservableCollection<ProcessNetworkStats> ActiveProcesses { get; } = new();
    public ObservableCollection<PortScanResult> PortResults { get; } = new();
    public ObservableCollection<ListeningPort> ListeningPorts { get; } = new();
    public ObservableCollection<ProcessGroup> ProcessGroups { get; } = new();
    public ObservableCollection<ActiveNetworkRule> ActiveLimits { get; } = new();

    [ObservableProperty] private string _totalDownloadRate = "0 KB/s";
    [ObservableProperty] private string _totalUploadRate = "0 KB/s";
    [ObservableProperty] private double _downloadBarPercent;
    [ObservableProperty] private double _uploadBarPercent;
    [ObservableProperty] private string _lastUpdated = "";
    [ObservableProperty] private string _rateLimitAppName = "";
    [ObservableProperty] private int _rateLimitKbps = 2000;
    [ObservableProperty] private string _rateLimitStatus = "";
    [ObservableProperty] private ProcessNetworkStats? _selectedActiveProcess;
    [ObservableProperty] private bool _hasActiveLimits;

    // Google Ping & Speed Test
    [ObservableProperty] private string _googlePingText = "— ms";
    [ObservableProperty] private string _googleJitterText = "— ms";
    [ObservableProperty] private string _googleLossText = "0%";
    [ObservableProperty] private string _speedDownloadText = "— Mbps";
    [ObservableProperty] private string _speedUploadText = "— Mbps";
    [ObservableProperty] private string _speedTestGrade = "READY";
    [ObservableProperty] private string _speedTestGradeColor = "#38BDF8";
    [ObservableProperty] private string _speedTestStatus = "Click 'Ping Google' for instant latency or 'Run Speed Test' for full Mbps throughput.";
    [ObservableProperty] private double _speedTestProgress;
    [ObservableProperty] private bool _isSpeedTesting;

    // Sleek Obsidian Studio Glass feedback popup
    [ObservableProperty] private bool _showNetworkPopup;
    [ObservableProperty] private string _networkPopupTitle = "";
    [ObservableProperty] private string _networkPopupBadge = "";
    [ObservableProperty] private string _networkPopupDetail = "";
    private CancellationTokenSource? _popupCts;

    // Port scanner
    [ObservableProperty] private string _scanHost = "127.0.0.1";
    [ObservableProperty] private int _scanStartPort = 1;
    [ObservableProperty] private int _scanEndPort = 1024;
    [ObservableProperty] private string _portScanStatus = "Ready";
    [ObservableProperty] private bool _isScanning;

    // Speed limits per process
    [ObservableProperty] private string _speedLimitProcess = "";
    [ObservableProperty] private int _downloadLimitKbps = 0;
    [ObservableProperty] private int _uploadLimitKbps = 0;
    [ObservableProperty] private string _speedLimitStatus = "";

    // Process groups
    [ObservableProperty] private string _newGroupName = "";
    [ObservableProperty] private string _newGroupProcesses = "";
    [ObservableProperty] private ProcessGroup? _selectedGroup;

    public IRelayCommand RefreshNowCommand { get; }
    public IRelayCommand OpenNetworkAdaptersCommand { get; }
    public IRelayCommand ApplyRateLimitCommand { get; }
    public IRelayCommand RemoveRateLimitCommand { get; }
    public IRelayCommand<string> ApplyPresetLimitCommand { get; }
    public IRelayCommand BlockAppCommand { get; }
    public IRelayCommand UnblockAppCommand { get; }
    public IRelayCommand<ActiveNetworkRule> RemoveRuleCommand { get; }
    public IRelayCommand<ProcessNetworkStats> QuickLimitProcess1MCommand { get; }
    public IRelayCommand<ProcessNetworkStats> QuickLimitProcess5MCommand { get; }
    public IRelayCommand<ProcessNetworkStats> QuickBlockProcessCommand { get; }
    public IRelayCommand<ProcessNetworkStats> QuickClearProcessCommand { get; }
    public IAsyncRelayCommand RefreshLimitsCommand { get; }
    public IAsyncRelayCommand ClearAllLimitsCommand { get; }
    public IAsyncRelayCommand PingGoogleCommand { get; }
    public IAsyncRelayCommand RunSpeedTestCommand { get; }
    public IRelayCommand DismissNetworkPopupCommand { get; }
    public IAsyncRelayCommand ScanPortsCommand { get; }
    public IRelayCommand RefreshListeningPortsCommand { get; }
    public IRelayCommand ClosePortCommand { get; }
    public IRelayCommand ApplySpeedLimitCommand { get; }
    public IRelayCommand RemoveSpeedLimitCommand { get; }
    public IRelayCommand AddProcessGroupCommand { get; }
    public IRelayCommand RemoveProcessGroupCommand { get; }
    public IRelayCommand ApplyGroupLimitsCommand { get; }

    public NetworkManagerViewModel()
    {
        RefreshNowCommand = new RelayCommand(() => _ = RefreshAsync());
        OpenNetworkAdaptersCommand = new RelayCommand(PowerMonitorService.OpenNetworkAdapters);
        ApplyRateLimitCommand = new RelayCommand(ApplyLimit);
        RemoveRateLimitCommand = new RelayCommand(RemoveLimit);
        ApplyPresetLimitCommand = new RelayCommand<string>(ApplyPresetLimit);
        BlockAppCommand = new RelayCommand(BlockApp);
        UnblockAppCommand = new RelayCommand(UnblockApp);
        RemoveRuleCommand = new RelayCommand<ActiveNetworkRule>(RemoveRule);
        QuickLimitProcess1MCommand = new RelayCommand<ProcessNetworkStats>(p => ApplyInlineProcessLimit(p, 1000));
        QuickLimitProcess5MCommand = new RelayCommand<ProcessNetworkStats>(p => ApplyInlineProcessLimit(p, 5000));
        QuickBlockProcessCommand = new RelayCommand<ProcessNetworkStats>(ApplyInlineProcessBlock);
        QuickClearProcessCommand = new RelayCommand<ProcessNetworkStats>(ApplyInlineProcessClear);
        RefreshLimitsCommand = new AsyncRelayCommand(RefreshLimitsAsync);
        ClearAllLimitsCommand = new AsyncRelayCommand(ClearAllLimitsAsync);
        PingGoogleCommand = new AsyncRelayCommand(PingGoogleAsync);
        RunSpeedTestCommand = new AsyncRelayCommand(RunSpeedTestAsync);
        DismissNetworkPopupCommand = new RelayCommand(() => { _popupCts?.Cancel(); ShowNetworkPopup = false; });
        ScanPortsCommand = new AsyncRelayCommand(ScanPortsAsync);
        RefreshListeningPortsCommand = new RelayCommand(RefreshListeningPorts);
        ClosePortCommand = new RelayCommand<PortScanResult>(ClosePort);
        ApplySpeedLimitCommand = new RelayCommand(ApplySpeedLimit);
        RemoveSpeedLimitCommand = new RelayCommand(RemoveSpeedLimit);
        AddProcessGroupCommand = new RelayCommand(AddProcessGroup);
        RemoveProcessGroupCommand = new RelayCommand(RemoveProcessGroup);
        ApplyGroupLimitsCommand = new RelayCommand<ProcessGroup>(ApplyGroupLimits);

        // Initialize premade groups
        ProcessGroups.Add(new ProcessGroup("Browsers", "chrome.exe;edge.exe;firefox.exe;brave.exe", 0, 0));
        ProcessGroups.Add(new ProcessGroup("Gaming", "FortniteClient-Win64-Shipping.exe;VALORANT-Win64-Shipping.exe;cs2.exe;EldenRing.exe", 0, 0));
        ProcessGroups.Add(new ProcessGroup("Streaming", "obs64.exe;Streamlabs.exe;XSplit.exe", 5000, 2000));
        ProcessGroups.Add(new ProcessGroup("Downloads", "torrent.exe;dropbox.exe;onedrive.exe", 10000, 1000));
        ProcessGroups.Add(new ProcessGroup("Communication", "teams.exe;zoom.exe;discord.exe;slack.exe", 2000, 1000));

        // v4: one heartbeat with the dashboard (LiveSyncHub); the timer is only a fallback.
        _liveSync = LiveSyncHub.Shared.Register("Network", CollectAsync, LiveSyncHub.PanelInterval);
        _timer = new System.Timers.Timer(4000) { AutoReset = true };
        _timer.Elapsed += (_, _) => { if (!LiveSyncHub.Shared.IsDriven) _ = RefreshAsync(); };
        _timer.Start();
        _ = RefreshAsync();
        RefreshListeningPorts();
        _ = RefreshLimitsAsync();
    }

    private readonly IDisposable _liveSync;

    /// <summary>Total receive rate across adapters in bytes/s (overlay bars and AI insights).</summary>
    [ObservableProperty] private double _downloadBps;

    /// <summary>Total send rate across adapters in bytes/s.</summary>
    [ObservableProperty] private double _uploadBps;

    /// <summary>Highest combined rate seen this session (bytes/s) — scales the overlay's network bars.</summary>
    [ObservableProperty] private double _peakBps = 1024 * 1024;

    /// <summary>Last 120 samples (60 s) of the receive rate (bytes/s), newest last.</summary>
    public RingBuffer<double> DownloadHistory { get; } = new(120); // 60 s at the 0.5 s panel cadence

    /// <summary>Last 120 samples (60 s) of the send rate (bytes/s), newest last.</summary>
    public RingBuffer<double> UploadHistory { get; } = new(120); // 60 s at the 0.5 s panel cadence

    private async Task<Action?> CollectAsync(CancellationToken token)
    {
        var adapters = await _service.GetAdaptersAsync(token).ConfigureAwait(false);
        var procs = await _service.GetProcessNetworkActivityAsync(token).ConfigureAwait(false);
        return () => Apply(adapters, procs);
    }

    private async Task RefreshAsync()
    {
        try
        {
            var adapters = await _service.GetAdaptersAsync(_cts.Token);
            var procs = await _service.GetProcessNetworkActivityAsync(_cts.Token);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Apply(adapters, procs));
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { AppLog.Warn("Network refresh failed", ex); }
    }

    /// <summary>Applies one sample in place (UI thread) — rows are diffed, never cleared.</summary>
    private void Apply(IReadOnlyList<NetworkAdapterStats> adapters, IReadOnlyList<ProcessNetworkStats> procs)
    {
        double totalDl = 0, totalUl = 0;
        foreach (var a in adapters)
        {
            totalDl += a.DownloadBps;
            totalUl += a.UploadBps;
        }

        CollectionSync.Sync(Adapters, adapters, a => a.Name);
        CollectionSync.Sync(ActiveProcesses, procs, p => p.Pid);

        DownloadBps = totalDl;
        UploadBps = totalUl;
        PeakBps = Math.Max(PeakBps, totalDl + totalUl);
        DownloadBarPercent = PeakBps > 0 ? Math.Clamp(totalDl / PeakBps * 100.0, 0, 100) : 0;
        UploadBarPercent = PeakBps > 0 ? Math.Clamp(totalUl / PeakBps * 100.0, 0, 100) : 0;
        DownloadHistory.Add(totalDl);
        UploadHistory.Add(totalUl);
        TotalDownloadRate = FormatBps(totalDl);
        TotalUploadRate = FormatBps(totalUl);
        LastUpdated = $"Live · {DateTime.Now:HH:mm:ss}";
    }

    partial void OnSelectedActiveProcessChanged(ProcessNetworkStats? value)
    {
        if (value is not null && !string.IsNullOrWhiteSpace(value.Name))
            RateLimitAppName = NetworkMonitorService.NormalizeExeName(value.Name);
    }

    private void ApplyPresetLimit(string? kbpsText)
    {
        if (int.TryParse(kbpsText, out int kbps) && kbps > 0)
        {
            RateLimitKbps = kbps;
            if (!string.IsNullOrWhiteSpace(RateLimitAppName))
                ApplyLimit();
        }
    }

    private void ApplyLimit()
    {
        if (string.IsNullOrWhiteSpace(RateLimitAppName)) { RateLimitStatus = "Enter or click a process exe (e.g. chrome.exe)"; return; }
        string exe = NetworkMonitorService.NormalizeExeName(RateLimitAppName);
        RateLimitAppName = exe;
        bool ok = _service.ApplyRateLimit(exe, RateLimitKbps);
        string cap = RateLimitKbps >= 1000 ? $"{RateLimitKbps / 1000.0:F1} Mbps" : $"{RateLimitKbps} kbps";
        RateLimitStatus = ok
            ? $"QoS throttle active: {exe} capped at {cap}"
            : "Failed to apply QoS policy (run FANZi as Administrator)";
        ShowPopup(ok ? "Bandwidth Limit Active" : "Limit Failed", ok ? cap : "Admin Needed", $"{exe} via Windows QoS");
        if (ok) _ = RefreshLimitsAsync();
    }

    private void RemoveLimit()
    {
        if (string.IsNullOrWhiteSpace(RateLimitAppName)) { RateLimitStatus = "Enter an exe name first"; return; }
        string exe = NetworkMonitorService.NormalizeExeName(RateLimitAppName);
        bool ok = _service.RemoveRateLimit(exe);
        RateLimitStatus = ok ? $"Limits & blocks removed for {exe}" : $"Could not remove limit for {exe}";
        ShowPopup("Limit Removed", "Unlimited", $"{exe} restored to full speed");
        _ = RefreshLimitsAsync();
    }

    private void BlockApp()
    {
        if (string.IsNullOrWhiteSpace(RateLimitAppName)) { RateLimitStatus = "Select a running process or enter its .exe name first"; return; }
        string exe = NetworkMonitorService.NormalizeExeName(RateLimitAppName);
        RateLimitAppName = exe;
        bool ok = _service.BlockAppNetwork(exe);
        RateLimitStatus = ok
            ? $"Firewall BLOCK active: {exe} (Inbound & Outbound blocked)"
            : $"Could not block {exe} — make sure the app is running and FANZi is Administrator";
        ShowPopup(ok ? "App Internet Blocked" : "Block Failed", ok ? "BLOCKED" : "Not Running", $"{exe} via Windows Firewall");
        if (ok) _ = RefreshLimitsAsync();
    }

    private void UnblockApp()
    {
        if (string.IsNullOrWhiteSpace(RateLimitAppName)) { RateLimitStatus = "Enter an exe name first"; return; }
        string exe = NetworkMonitorService.NormalizeExeName(RateLimitAppName);
        _service.UnblockAppNetwork(exe);
        RateLimitStatus = $"Firewall block removed for {exe}";
        ShowPopup("App Unblocked", "Allowed", $"{exe} internet access restored");
        _ = RefreshLimitsAsync();
    }

    private void RemoveRule(ActiveNetworkRule? rule)
    {
        if (rule is null) return;
        _service.RemoveRateLimit(rule.AppExe);
        RateLimitStatus = $"Removed {rule.Kind} rule for {rule.AppExe}";
        ShowPopup("Rule Removed", "Unlimited", rule.AppExe);
        _ = RefreshLimitsAsync();
    }

    private void ApplyInlineProcessLimit(ProcessNetworkStats? proc, int kbps)
    {
        if (proc is null) return;
        RateLimitAppName = NetworkMonitorService.NormalizeExeName(proc.Name);
        RateLimitKbps = kbps;
        ApplyLimit();
    }

    private void ApplyInlineProcessBlock(ProcessNetworkStats? proc)
    {
        if (proc is null) return;
        RateLimitAppName = NetworkMonitorService.NormalizeExeName(proc.Name);
        BlockApp();
    }

    private void ApplyInlineProcessClear(ProcessNetworkStats? proc)
    {
        if (proc is null) return;
        RateLimitAppName = NetworkMonitorService.NormalizeExeName(proc.Name);
        RemoveLimit();
    }

    private async Task RefreshLimitsAsync()
    {
        var rules = await _service.GetActiveLimitsAsync(_cts.Token);
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ActiveLimits.Clear();
            foreach (var r in rules) ActiveLimits.Add(r);
            HasActiveLimits = ActiveLimits.Count > 0;
        });
    }

    private async Task PingGoogleAsync()
    {
        if (IsSpeedTesting) return;
        IsSpeedTesting = true;
        SpeedTestProgress = 12;
        SpeedTestGrade = "PINGING";
        SpeedTestGradeColor = "#38BDF8";
        SpeedTestStatus = "Pinging Google (8.8.8.8)...";
        try
        {
            var r = await _service.PingGoogleAsync(4, (idx, ms) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    SpeedTestProgress = idx * 25;
                    if (ms.HasValue) GooglePingText = $"{ms.Value} ms";
                    SpeedTestStatus = ms.HasValue
                        ? $"Google ICMP echo #{idx}/4: {ms.Value} ms"
                        : $"Google ICMP echo #{idx}/4: timeout";
                });
            }, _cts.Token);

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                GooglePingText = r.Reachable ? $"{r.AvgMs:F0} ms" : "Timeout";
                GoogleJitterText = r.Reachable ? $"{r.JitterMs:F1} ms" : "—";
                GoogleLossText = $"{r.PacketLossPercent}%";
                SpeedTestGrade = r.Grade;
                SpeedTestGradeColor = r.GradeColor;
                SpeedTestProgress = 100;
                SpeedTestStatus = r.Reachable
                    ? $"Google ({r.Target}) avg {r.AvgMs:F1} ms · min {r.MinMs:F0} / max {r.MaxMs:F0} ms · jitter {r.JitterMs:F1} ms"
                    : "Could not reach Google (check internet connection)";
                ShowPopup("Google Ping", r.Reachable ? $"{r.AvgMs:F0} ms · {r.Grade}" : "OFFLINE", SpeedTestStatus);
            });
        }
        catch (OperationCanceledException) { }
        finally { IsSpeedTesting = false; }
    }

    private async Task RunSpeedTestAsync()
    {
        if (IsSpeedTesting) return;
        IsSpeedTesting = true;
        SpeedTestProgress = 5;
        SpeedTestGrade = "TESTING";
        SpeedTestGradeColor = "#38BDF8";
        SpeedTestStatus = "Starting Google Ping + Speed Test...";
        try
        {
            var r = await _service.RunSpeedTestAsync((msg, pct, dl, ul) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    SpeedTestStatus = msg;
                    SpeedTestProgress = pct;
                    if (dl.HasValue) SpeedDownloadText = $"{dl.Value:F1} Mbps";
                    if (ul.HasValue) SpeedUploadText = $"{ul.Value:F1} Mbps";
                });
            }, _cts.Token);

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                GooglePingText = r.Ping.Reachable ? $"{r.Ping.AvgMs:F0} ms" : "Timeout";
                GoogleJitterText = r.Ping.Reachable ? $"{r.Ping.JitterMs:F1} ms" : "—";
                GoogleLossText = $"{r.Ping.PacketLossPercent}%";
                SpeedDownloadText = r.DownloadMbps > 0 ? $"{r.DownloadMbps:F1} Mbps" : "— Mbps";
                SpeedUploadText = r.UploadMbps > 0 ? $"{r.UploadMbps:F1} Mbps" : "— Mbps";
                SpeedTestGrade = r.Ping.Grade;
                SpeedTestGradeColor = r.Ping.GradeColor;
                SpeedTestProgress = 100;
                SpeedTestStatus = $"Google Ping {GooglePingText} · ↓ {SpeedDownloadText} · ↑ {SpeedUploadText}";
                ShowPopup("Speed Test Complete", $"↓ {r.DownloadMbps:F1} Mbps", $"Google Ping {GooglePingText} · ↑ {SpeedUploadText} · Jitter {GoogleJitterText}");
            });
        }
        catch (OperationCanceledException) { }
        finally { IsSpeedTesting = false; }
    }

    private async Task ClearAllLimitsAsync()
    {
        await _service.ClearAllLimitsAsync(_cts.Token);
        RateLimitStatus = "All FANZi QoS limits and Firewall blocks cleared";
        ShowPopup("All Limits Cleared", "Full Speed", "All FANZi QoS & Firewall rules removed");
        await RefreshLimitsAsync();
    }

    private void ShowPopup(string title, string badge, string detail)
    {
        _popupCts?.Cancel();
        _popupCts?.Dispose();
        var cts = new CancellationTokenSource();
        _popupCts = cts;

        NetworkPopupTitle = title;
        NetworkPopupBadge = badge;
        NetworkPopupDetail = detail;
        ShowNetworkPopup = true;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4.5), cts.Token);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!cts.IsCancellationRequested) ShowNetworkPopup = false;
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    // ── Port Scanner ──────────────────────────────────────────────────────

    private async Task ScanPortsAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        PortScanStatus = $"Scanning {ScanHost}:{ScanStartPort}-{ScanEndPort}...";
        PortResults.Clear();

        try
        {
            var results = await _portScanner.ScanAsync(ScanHost, ScanStartPort, ScanEndPort, 200, _cts.Token);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                foreach (var r in results) PortResults.Add(r);
                int open = results.Count(r => r.State == PortState.Open);
                PortScanStatus = $"Scan complete: {open} open ports found (scanned {ScanEndPort - ScanStartPort + 1} ports)";
            });
        }
        catch (Exception ex)
        {
            PortScanStatus = $"Scan failed: {ex.Message}";
        }
        finally { IsScanning = false; }
    }

    private void RefreshListeningPorts()
    {
        var ports = _portScanner.GetListeningPorts();
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ListeningPorts.Clear();
            foreach (var p in ports)
                ListeningPorts.Add(new ListeningPort(p.Port, p.ProcessName ?? "System", p.ProcessId));
        });
    }

    private void ClosePort(PortScanResult? port)
    {
        if (port is null) return;
        bool ok = _portScanner.ClosePort(port.Port);
        PortScanStatus = ok
            ? $"Port {port.Port} closed (process terminated)"
            : $"Could not close port {port.Port} (admin rights needed)";
        RefreshListeningPorts();
    }

    // ── Speed Limits ──────────────────────────────────────────────────────

    private void ApplySpeedLimit()
    {
        if (string.IsNullOrWhiteSpace(SpeedLimitProcess)) { SpeedLimitStatus = "Enter a process name"; return; }
        bool dlOk = true, ulOk = true;
        if (DownloadLimitKbps > 0)
            dlOk = _service.ApplyRateLimit(SpeedLimitProcess, DownloadLimitKbps);
        if (UploadLimitKbps > 0)
            ulOk = _service.ApplyRateLimit($"{SpeedLimitProcess}-upload", UploadLimitKbps);

        SpeedLimitStatus = (dlOk && ulOk)
            ? $"Speed limit applied: {SpeedLimitProcess} ↓{DownloadLimitKbps}kbps ↑{UploadLimitKbps}kbps"
            : "Failed (need admin)";
    }

    private void RemoveSpeedLimit()
    {
        if (string.IsNullOrWhiteSpace(SpeedLimitProcess)) return;
        _service.RemoveRateLimit(SpeedLimitProcess);
        _service.RemoveRateLimit($"{SpeedLimitProcess}-upload");
        SpeedLimitStatus = $"Speed limits removed for {SpeedLimitProcess}";
    }

    // ── Process Groups ────────────────────────────────────────────────────

    private void AddProcessGroup()
    {
        if (string.IsNullOrWhiteSpace(NewGroupName)) return;
        ProcessGroups.Add(new ProcessGroup(NewGroupName, NewGroupProcesses, DownloadLimitKbps, UploadLimitKbps));
        NewGroupName = "";
        NewGroupProcesses = "";
    }

    private void RemoveProcessGroup()
    {
        if (SelectedGroup is null) return;
        ProcessGroups.Remove(SelectedGroup);
        SelectedGroup = null;
    }

    private void ApplyGroupLimits(ProcessGroup? group)
    {
        if (group is null) return;
        var processes = group.ProcessList.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int applied = 0;
        foreach (var proc in processes)
        {
            if (group.DownloadLimitKbps > 0)
                _service.ApplyRateLimit(proc, group.DownloadLimitKbps);
            applied++;
        }
        SpeedLimitStatus = $"Applied limits to {applied} processes in '{group.Name}'";
        ShowPopup("Group Limit Applied", $"{group.DownloadLimitKbps} kbps", $"{applied} apps in '{group.Name}' throttled");
        _ = RefreshLimitsAsync();
    }

    internal static string FormatBps(double bps)
    {
        if (bps < 1024) return $"{bps:F0} B/s";
        if (bps < 1024 * 1024) return $"{bps / 1024:F1} KB/s";
        if (bps < 1024 * 1024 * 1024) return $"{bps / 1024 / 1024:F2} MB/s";
        return $"{bps / 1024 / 1024 / 1024:F2} GB/s";
    }

    public void Dispose()
    {
        _popupCts?.Cancel();
        _popupCts?.Dispose();
        _liveSync.Dispose();
        _timer.Stop();
        _timer.Dispose();
        _cts.Cancel();
        _cts.Dispose();
    }
}

public sealed partial class ProcessGroup : ObservableObject
{
    [ObservableProperty] private string _name;
    [ObservableProperty] private string _processList;
    [ObservableProperty] private int _downloadLimitKbps;
    [ObservableProperty] private int _uploadLimitKbps;

    public ProcessGroup(string name, string processList, int dlLimit, int ulLimit)
    {
        _name = name;
        _processList = processList;
        _downloadLimitKbps = dlLimit;
        _uploadLimitKbps = ulLimit;
    }
}

public sealed record ListeningPort(int Port, string ProcessName, int? ProcessId)
{
    public string Display => $"Port {Port} — {ProcessName}{(ProcessId.HasValue ? $" (PID {ProcessId})" : "")}";
}
