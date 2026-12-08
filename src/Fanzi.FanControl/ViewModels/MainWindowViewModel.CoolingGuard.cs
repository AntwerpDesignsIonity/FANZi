using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

/// <summary>One row of the System monitor (drive / board / cooler temperature).</summary>
public sealed record SystemReadingRow(string Group, string Source, string Name, string Value, string Color);

/// <summary>
/// 4.7 cooling safety: pump watchdog, coolant / flow monitor and emergency cooling, the liquid-cooler inventory and the
/// System monitor (drive and motherboard temperatures).
/// </summary>
public partial class MainWindowViewModel
{
    private readonly PumpGuard _pumpGuard = new();
    private readonly HashSet<string> _emergencyChannels = new(StringComparer.OrdinalIgnoreCase);
    private bool _coolingEmergency;
    private bool _emergencyBusy;

    [ObservableProperty] private bool _hasCoolingLoop;
    [ObservableProperty] private string _coolingLoopTitle = "Liquid cooling";
    [ObservableProperty] private string _coolantText = "—";
    [ObservableProperty] private string _coolantColor = "#22D3EE";
    [ObservableProperty] private string _loopPumpText = "—";
    [ObservableProperty] private string _flowText = "—";
    [ObservableProperty] private bool _hasFlow;

    /// <summary>One line: what the pump watchdog sees ("Pump guard: all good" / the problem).</summary>
    [ObservableProperty] private string _pumpGuardStatus = "Pump guard: waiting for the first reading.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PumpGuardColor))]
    private bool _coolingEmergencyActive;

    public string PumpGuardColor => CoolingEmergencyActive ? "#EF4444" : "#34D399";

    /// <summary>Drive / motherboard / cooler temperatures for the System monitor card.</summary>
    public ObservableCollection<SystemReadingRow> SystemReadings { get; } = new();
    [ObservableProperty] private bool _hasSystemReadings;

    /// <summary>Liquid coolers / pump controllers found by the last scan.</summary>
    public ObservableCollection<CoolerEntry> CoolerInventory { get; } = new();
    [ObservableProperty] private string _coolerInventoryStatus = "Press Scan to list liquid coolers and pump controllers.";
    [ObservableProperty] private bool _isScanningCoolers;

    private IAsyncRelayCommand? _scanCoolersCommand;
    public IAsyncRelayCommand ScanCoolersCommand => _scanCoolersCommand ??= new AsyncRelayCommand(ScanCoolersAsync, () => !IsScanningCoolers);

    private string[] _lastCoolerNames = Array.Empty<string>();
    private string[] _lastBoardPumps = Array.Empty<string>();

    private void UpdateCoolingGuard(HardwareSnapshot snapshot)
    {
        _lastCoolerNames = snapshot.CoolerNames.ToArray();
        _lastBoardPumps = snapshot.Fans.Where(f => f.IsPump && f.HardwareSource is not "USB" && !snapshot.CoolerNames.Any(n => f.HardwareSource.Contains(n, StringComparison.OrdinalIgnoreCase)))
            .Select(f => f.Name).ToArray();

        var loop = snapshot.CoolingLoop;
        HasCoolingLoop = loop?.HasData == true;
        if (loop is not null)
        {
            CoolingLoopTitle = string.IsNullOrWhiteSpace(loop.CoolerName) ? "Liquid cooling" : loop.CoolerName;
            CoolantText = loop.CoolantC is double c ? $"{c:F1} °C" : "—";
            CoolantColor = loop.CoolantC switch { >= PumpGuard.CoolantHotC => "#EF4444", >= PumpGuard.CoolantWarmC => "#FBBF24", _ => "#22D3EE" };
            LoopPumpText = loop.PumpRpm is double r ? $"{r:F0} RPM" + (loop.PumpDutyPercent is double d ? $" · {d:F0} %" : "") : "—";
            FlowText = loop.FlowLph is double f ? $"{f:F0} L/h" : "—";
            HasFlow = loop.FlowLph.HasValue;
        }

        SyncSystemReadings(snapshot.SystemReadings);

        var pumps = snapshot.Fans.Where(f => f.IsPump).Select(f => (f.Id, f.Name, f.SpeedRpm)).ToList();
        var events = _pumpGuard.Update(pumps, loop);
        foreach (var e in events) OnPumpGuardEvent(e);

        bool emergency = _pumpGuard.EmergencyActive;
        PumpGuardStatus = emergency
            ? "Pump guard: EMERGENCY — fans held at full speed. " + string.Join(" ", events.Select(e => e.Message)).Trim()
            : pumps.Count == 0 && !HasCoolingLoop
                ? "Pump guard: no pump or coolant sensor found (air cooling, or the pump has no tachometer)."
                : $"Pump guard: watching {pumps.Count} pump(s){(loop?.CoolantC is double cc ? $", coolant {cc:F1} °C" : "")} — all good.";

        if (emergency != _coolingEmergency) _ = SetCoolingEmergencyAsync(emergency);
    }

    private void OnPumpGuardEvent(PumpGuardEvent e)
    {
        var (level, title) = e.Kind switch
        {
            PumpGuardEventKind.PumpStopped => (AppAlertLevel.Error, "Pump stopped"),
            PumpGuardEventKind.CoolantHot => (AppAlertLevel.Error, "Coolant too hot"),
            PumpGuardEventKind.FlowLow => (AppAlertLevel.Error, "Coolant flow low"),
            PumpGuardEventKind.CoolantWarm => (AppAlertLevel.Warning, "Coolant warm"),
            _ => (AppAlertLevel.Success, "Cooling back to normal"),
        };
        AppLog.Info($"Pump guard: {e.Kind} — {e.Message}");
        RaiseAlert(AppAlertKind.TemperatureHigh, level, "pump-guard:" + e.Kind + ":" + e.Subject, title, e.Message);
    }

    /// <summary>
    /// Emergency on: every controllable fan (and any pump the user unlocked) goes to 100 %, AI Auto-Fan and Autopilot
    /// pause. Off: the channels FANZi forced are handed back to automatic / BIOS control and the normal logic resumes.
    /// </summary>
    private async Task SetCoolingEmergencyAsync(bool on)
    {
        if (_emergencyBusy) return;
        _emergencyBusy = true;
        try
        {
            _coolingEmergency = on;
            CoolingEmergencyActive = on;
            if (on)
            {
                foreach (var c in FanChannels.Where(c => c.CanControl).ToList())
                {
                    var r = await _hardwareMonitorService.SetFanControlAsync(c.Id, 100, _disposeTokenSource.Token);
                    if (r.Success) _emergencyChannels.Add(c.Id);
                }
                AppLog.Warn($"Pump guard: emergency cooling — {_emergencyChannels.Count} channel(s) at 100 %.");
            }
            else
            {
                foreach (string id in _emergencyChannels.ToList())
                    await _hardwareMonitorService.RestoreAutomaticControlAsync(id, _disposeTokenSource.Token);
                _emergencyChannels.Clear();
                _lastAiAppliedPercent = null; // let AI Auto-Fan / Autopilot re-apply their target on the next poll
                AppLog.Info("Pump guard: emergency over — fans handed back.");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppLog.Warn("Pump guard: emergency cooling change failed", ex); }
        finally { _emergencyBusy = false; }
    }

    private void SyncSystemReadings(IReadOnlyList<SystemReadingSnapshot> readings)
    {
        var rows = readings.Select(r => new SystemReadingRow(r.Group, r.Source, r.Name, $"{r.Value:F1} {r.Unit}",
            r.Group == "Storage"
                ? r.Value >= 70 ? "#EF4444" : r.Value >= 55 ? "#FBBF24" : "#34D399"
                : r.Value >= 85 ? "#EF4444" : r.Value >= 70 ? "#FBBF24" : "#34D399")).ToList();
        CollectionSync.Sync(SystemReadings, rows, r => (r.Group, r.Source, r.Name));
        HasSystemReadings = SystemReadings.Count > 0;
    }

    private async Task ScanCoolersAsync()
    {
        IsScanningCoolers = true;
        ScanCoolersCommand.NotifyCanExecuteChanged();
        CoolerInventoryStatus = "Scanning USB devices and fan headers…";
        try
        {
            var usb = await CoolingHardwareInventory.ReadUsbAsync(_disposeTokenSource.Token);
            var list = CoolingHardwareInventory.Classify(usb, _lastCoolerNames, _lastBoardPumps);
            CoolerInventory.Clear();
            foreach (var c in list) CoolerInventory.Add(c);
            int driven = list.Count(c => c.Support != CoolerSupport.VendorAppNeeded);
            CoolerInventoryStatus = list.Count == 0
                ? "No liquid cooler or pump controller found — air cooling, or a pump without USB / tachometer."
                : $"{list.Count} cooler / pump controller(s): {driven} watched by FANZi, {list.Count - driven} run by their own app.";
            AppLog.Info("Cooling inventory: " + CoolerInventoryStatus);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            CoolerInventoryStatus = "Scan failed: " + ex.Message;
            AppLog.Warn("Cooling inventory scan failed", ex);
        }
        finally
        {
            IsScanningCoolers = false;
            ScanCoolersCommand.NotifyCanExecuteChanged();
        }
    }
}
