using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;

namespace Fanzi.FanControl.ViewModels;

public sealed partial class PowerMonitorViewModel : ViewModelBase, IDisposable
{
    private readonly PowerMonitorService _service = new();
    private readonly SystemControlHubService _sysHub = new();
    private readonly System.Timers.Timer _timer;
    private readonly CancellationTokenSource _cts = new();

    public ObservableCollection<ComponentPower> Components { get; } = new();
    public ObservableCollection<DriveInfoStats> Drives { get; } = new();
    public ObservableCollection<StayAwakeBlockerEntry> StayAwakeBlockers { get; } = new();

    [ObservableProperty] private string _totalSystemWatts = "—";
    [ObservableProperty] private string _totalComponentWatts = "—";
    [ObservableProperty] private string _lastUpdated = "";

    // ── 4.8 Power Saving, Hibernation & Eco Controls ──────────────────────────
    [ObservableProperty] private string _hibernationStatus = "Checking hiberfil.sys...";
    [ObservableProperty] private bool _isHibernationEnabled;
    [ObservableProperty] private int _cpuMaxPowerPercent = 100;
    [ObservableProperty] private int _displayTimeoutMin = 10;
    [ObservableProperty] private int _sleepTimeoutMin = 30;
    [ObservableProperty] private int _hibernateTimeoutMin = 0;
    [ObservableProperty] private int _displayDcTimeoutMin = 5;
    [ObservableProperty] private int _sleepDcTimeoutMin = 15;
    [ObservableProperty] private int _hibernateDcTimeoutMin = 30;
    [ObservableProperty] private bool _fanziStayAwakeActive;
    [ObservableProperty] private int _scheduledSleepMinutes = 30;
    [ObservableProperty] private string _overrideProcessName = "";
    [ObservableProperty] private string _stayAwakeStatus = "Click 'Detect Stay-Awake Processes' to find apps or drivers preventing Sleep/Hibernate.";
    [ObservableProperty] private string _ecoStatus = "Pick a Power Saving mode, manage Hibernation, or tune sleep timers.";

    // Sleek Obsidian Studio Glass feedback popup
    [ObservableProperty] private bool _showPowerPopup;
    [ObservableProperty] private string _powerPopupTitle = "";
    [ObservableProperty] private string _powerPopupBadge = "";
    [ObservableProperty] private string _powerPopupDetail = "";
    private CancellationTokenSource? _popupCts;

    public IRelayCommand RefreshNowCommand { get; }
    public IRelayCommand OpenDeviceManagerCommand { get; }
    public IRelayCommand OpenDiskManagementCommand { get; }
    public IRelayCommand OpenPowerOptionsCommand { get; }
    public IRelayCommand<string> ApplyPowerPresetCommand { get; }
    public IRelayCommand ApplyCpuCapCommand { get; }
    public IRelayCommand EnableHibernationCommand { get; }
    public IRelayCommand EnableReducedHibernationCommand { get; }
    public IRelayCommand DisableHibernationCommand { get; }
    public IRelayCommand ApplyTimersCommand { get; }
    public IRelayCommand KeepAwakeTimersCommand { get; }
    public IRelayCommand DisableWakeTimersCommand { get; }
    public IRelayCommand EnableWakeTimersCommand { get; }
    public IRelayCommand SleepNowCommand { get; }
    public IRelayCommand HibernateNowCommand { get; }
    public IRelayCommand DisplayOffNowCommand { get; }
    public IRelayCommand LockPcNowCommand { get; }
    public IRelayCommand DismissPowerPopupCommand { get; }

    public PowerMonitorViewModel()
    {
        RefreshNowCommand = new RelayCommand(() => { _ = RefreshAsync(); RefreshHibernationState(); });
        OpenDeviceManagerCommand = new RelayCommand(PowerMonitorService.OpenDeviceManager);
        OpenDiskManagementCommand = new RelayCommand(PowerMonitorService.OpenDiskManagement);
        OpenPowerOptionsCommand = new RelayCommand(PowerMonitorService.OpenPowerOptions);

        ApplyPowerPresetCommand = new RelayCommand<string>(ApplyPowerPreset);
        ApplyCpuCapCommand = new RelayCommand(ApplyCpuCap);
        EnableHibernationCommand = new RelayCommand(() => ToggleHibernation(true, false));
        EnableReducedHibernationCommand = new RelayCommand(() => ToggleHibernation(true, true));
        DisableHibernationCommand = new RelayCommand(() => ToggleHibernation(false, false));
        ApplyTimersCommand = new RelayCommand(ApplyTimers);
        KeepAwakeTimersCommand = new RelayCommand(KeepAwakeTimers);
        DisableWakeTimersCommand = new RelayCommand(() => SetWakeTimers(false));
        EnableWakeTimersCommand = new RelayCommand(() => SetWakeTimers(true));
        SleepNowCommand = new RelayCommand(() => { ShowPopup("Entering Sleep", "S3 / Modern", "Putting PC to sleep..."); PowerMonitorService.SleepNow(); });
        HibernateNowCommand = new RelayCommand(() => { ShowPopup("Hibernating PC", "S4 Disk", "Saving RAM to disk and powering down..."); PowerMonitorService.HibernateNow(); });
        DisplayOffNowCommand = new RelayCommand(() => PowerMonitorService.TurnOffDisplayNow());
        LockPcNowCommand = new RelayCommand(() => PowerMonitorService.LockPcNow());
        DismissPowerPopupCommand = new RelayCommand(() => { _popupCts?.Cancel(); ShowPowerPopup = false; });

        RefreshHibernationState();

        // v4: one heartbeat with the dashboard (LiveSyncHub); the timer is only a fallback.
        _liveSync = LiveSyncHub.Shared.Register("Power", CollectAsync, LiveSyncHub.PanelInterval);
        _timer = new System.Timers.Timer(5000) { AutoReset = true };
        _timer.Elapsed += (_, _) => { if (!LiveSyncHub.Shared.IsDriven) _ = RefreshAsync(); };
        _timer.Start();
        _ = RefreshAsync();
    }

    private readonly IDisposable _liveSync;

    private void RefreshHibernationState()
    {
        var (enabled, gb) = PowerMonitorService.GetHibernationState();
        IsHibernationEnabled = enabled;
        HibernationStatus = enabled
            ? $"Hibernation ON · hiberfil.sys uses {gb:F1} GB on C:"
            : "Hibernation OFF · 0 GB used on C:";
    }

    private void ApplyPowerPreset(string? preset)
    {
        if (string.IsNullOrWhiteSpace(preset)) return;
        bool ok = PowerMonitorService.ApplyPowerPreset(preset);
        if (preset == "UltraEco") { CpuMaxPowerPercent = 70; DisplayTimeoutMin = 5; SleepTimeoutMin = 15; HibernateTimeoutMin = 45; }
        else if (preset is "Balanced" or "HighPerf" or "Ultimate") { CpuMaxPowerPercent = 100; }

        string label = preset switch
        {
            "UltraEco" => "Ultra Eco Saver (70% CPU cap)",
            "Balanced" => "Balanced Eco (100% CPU)",
            "HighPerf" => "High Performance",
            "Ultimate" => "Ultimate Performance",
            _ => preset,
        };
        EcoStatus = ok ? $"Power profile active: {label}" : $"Could not switch to {label} (some OEM systems lock schemes).";
        ShowPopup("Power Mode", ok ? label : "Locked", EcoStatus);
    }

    private void ApplyCpuCap()
    {
        bool ok = PowerMonitorService.SetCpuMaxPercent(CpuMaxPowerPercent);
        EcoStatus = ok
            ? $"CPU Max Power State set to {CpuMaxPowerPercent}% (reduces heat & watts immediately)."
            : "Could not apply CPU power cap (Administrator required).";
        ShowPopup("CPU Eco Cap", $"{CpuMaxPowerPercent}% Max", EcoStatus);
    }

    private void ToggleHibernation(bool enable, bool reduced)
    {
        var (ok, reclaimed, msg) = PowerMonitorService.SetHibernation(enable, reduced);
        EcoStatus = msg;
        RefreshHibernationState();
        string badge = !ok ? "Admin Needed"
            : enable ? (reduced ? "Reduced ON" : "Full ON")
            : reclaimed > 0 ? $"+{reclaimed:F1} GB freed" : "OFF";
        ShowPopup("Hibernation", badge, msg);
    }

    private void ApplyTimers()
    {
        bool okAc = PowerMonitorService.SetSleepTimersAc(DisplayTimeoutMin, SleepTimeoutMin, HibernateTimeoutMin);
        var hubRes = _sysHub.SetPowerTimers(
            DisplayTimeoutMin, SleepTimeoutMin, HibernateTimeoutMin,
            DisplayDcTimeoutMin, SleepDcTimeoutMin, HibernateDcTimeoutMin);
        bool ok = okAc || hubRes.Ok;
        EcoStatus = ok
            ? $"Timers updated — AC: {DisplayTimeoutMin}/{SleepTimeoutMin}/{HibernateTimeoutMin}m · Battery (DC): {DisplayDcTimeoutMin}/{SleepDcTimeoutMin}/{HibernateDcTimeoutMin}m (0 = Never)."
            : "Could not update sleep timers.";
        ShowPopup("AC + DC Timers", ok ? "Applied" : "Error", EcoStatus);
    }

    private void KeepAwakeTimers()
    {
        DisplayTimeoutMin = 0;
        SleepTimeoutMin = 0;
        HibernateTimeoutMin = 0;
        DisplayDcTimeoutMin = 0;
        SleepDcTimeoutMin = 0;
        HibernateDcTimeoutMin = 0;
        _ = _sysHub.DisableAllSleepAndHibernateTimers();
        ApplyTimers();
    }

    private void SetWakeTimers(bool enable)
    {
        bool ok = PowerMonitorService.SetWakeTimers(enable);
        EcoStatus = ok
            ? (enable ? "Wake timers ENABLED." : "Wake timers DISABLED (stops Windows Update from waking PC overnight).")
            : "Could not change wake timer setting.";
        ShowPopup("Wake Timers", enable ? "Enabled" : "Blocked", EcoStatus);
    }

    private void ShowPopup(string title, string badge, string detail)
    {
        _popupCts?.Cancel();
        _popupCts?.Dispose();
        var cts = new CancellationTokenSource();
        _popupCts = cts;

        PowerPopupTitle = title;
        PowerPopupBadge = badge;
        PowerPopupDetail = detail;
        ShowPowerPopup = true;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4.5), cts.Token);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!cts.IsCancellationRequested) ShowPowerPopup = false;
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    private async Task<Action?> CollectAsync(CancellationToken token)
    {
        var snap = await _service.GetSnapshotAsync(token).ConfigureAwait(false);
        return () => Apply(snap);
    }

    private async Task RefreshAsync()
    {
        try
        {
            var snap = await _service.GetSnapshotAsync(_cts.Token);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Apply(snap));
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { AppLog.Warn("Power refresh failed", ex); }
    }

    /// <summary>Applies one sample in place (UI thread) - rows are diffed, never cleared.</summary>
    private void Apply(PowerSnapshot snap)
    {
        CollectionSync.Sync(Components, snap.Components, c => c.Category + "|" + c.Name);
        CollectionSync.Sync(Drives, snap.Drives, d => d.Letter);

        TotalComponentWatts = $"{snap.TotalComponentWatts:F1} W";
        TotalSystemWatts = $"{snap.EstimatedSystemWatts:F1} W (estimated)";
        LastUpdated = $"Live · {DateTime.Now:HH:mm:ss}";
    }

    [RelayCommand]
    private void ToggleFanziStayAwake()
    {
        FanziStayAwakeActive = !FanziStayAwakeActive;
        var r = _sysHub.SetFanziStayAwake(FanziStayAwakeActive, FanziStayAwakeActive);
        StayAwakeStatus = r.Message;
        ShowPopup("Stay-Awake Lock", FanziStayAwakeActive ? "ACTIVE" : "OFF", r.Message);
    }

    [RelayCommand]
    private void ScheduleSleepCountdown(string? mode)
    {
        var r = _sysHub.SchedulePowerAction(mode ?? "Sleep", ScheduledSleepMinutes);
        StayAwakeStatus = r.Message;
        ShowPopup("Countdown Timer", $"{ScheduledSleepMinutes}m", r.Message);
    }

    [RelayCommand]
    private void CancelSleepCountdown()
    {
        StayAwakeStatus = _sysHub.CancelScheduledPowerAction().Message;
    }

    [RelayCommand]
    private async Task DetectStayAwakeProcessesAsync()
    {
        StayAwakeStatus = "Scanning powercfg /requests & active stay-awake processes...";
        var found = await _sysHub.DetectStayAwakeProcessesAsync();
        StayAwakeBlockers.Clear();
        foreach (var b in found) StayAwakeBlockers.Add(b);
        StayAwakeStatus = $"Detected {found.Count} stay-awake entry(s) at {DateTime.Now:HH:mm:ss}.";
    }

    [RelayCommand]
    private void AddStayAwakeOverride()
    {
        var r = _sysHub.AddPowerRequestOverride(OverrideProcessName);
        StayAwakeStatus = r.Message;
        ShowPopup("Power Override", r.Ok ? "Applied" : "Info", r.Message);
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
        _sysHub.Dispose();
        _service.Dispose();
    }
}
