using System;
using System.Collections.Generic;
using System.Linq;

namespace Fanzi.FanControl.Services;

/// <summary>Things <see cref="PumpGuard"/> reports.</summary>
public enum PumpGuardEventKind { PumpStopped, PumpRecovered, CoolantWarm, CoolantHot, CoolantOk, FlowLow, FlowOk }

public sealed record PumpGuardEvent(PumpGuardEventKind Kind, string Subject, string Message);

/// <summary>Coolant loop readings for one poll (any value may be missing).</summary>
public sealed record CoolingLoopSnapshot(string CoolerName, double? CoolantC, double? PumpRpm, double? FlowLph, double? PumpDutyPercent)
{
    public bool HasData => CoolantC.HasValue || PumpRpm.HasValue || FlowLph.HasValue;
}

/// <summary>
/// 4.7 pump watchdog. A liquid cooler whose pump stops keeps its fans spinning while the CPU block boils; the fans
/// alone will not save it. The guard watches every pump channel, the coolant temperature and the flow rate:
/// <list type="bullet">
/// <item>Pump stopped: a pump that was seen running (≥ <see cref="ArmRpm"/>) reads below <see cref="StallRpm"/> for
/// <see cref="StallPolls"/> polls in a row. Released after <see cref="StallPolls"/> polls back above <see cref="ArmRpm"/>.</item>
/// <item>Coolant: warm at ≥ <see cref="CoolantWarmC"/> °C, hot at ≥ <see cref="CoolantHotC"/> °C, OK again
/// <see cref="CoolantHysteresisC"/> °C lower (most AIO makers rate the loop for about 60 °C).</item>
/// <item>Flow: below <see cref="FlowLowLph"/> L/h for <see cref="StallPolls"/> polls after flow was seen.</item>
/// </list>
/// Pure — unit-tested; the view model raises the alerts and does the emergency cooling.
/// </summary>
public sealed class PumpGuard
{
    public const double ArmRpm = 500, StallRpm = 200;
    public const int StallPolls = 3;
    public const double CoolantWarmC = 45, CoolantHotC = 50, CoolantHysteresisC = 2;
    public const double FlowLowLph = 20;

    private sealed class PumpState { public bool Armed; public int Low; public int High; public bool Stopped; }
    private readonly Dictionary<string, PumpState> _pumps = new(StringComparer.Ordinal);
    private int _coolantLevel; // 0 ok, 1 warm, 2 hot
    private bool _flowArmed, _flowLow;
    private int _flowLowPolls, _flowOkPolls;

    /// <summary>Ids of pumps currently reported as stopped.</summary>
    public IReadOnlyCollection<string> StoppedPumps => _pumps.Where(p => p.Value.Stopped).Select(p => p.Key).ToArray();

    public bool AnyPumpStopped => _pumps.Values.Any(p => p.Stopped);

    public IReadOnlyList<PumpGuardEvent> Update(IEnumerable<(string Id, string Name, double? Rpm)> pumps, CoolingLoopSnapshot? loop)
    {
        var events = new List<PumpGuardEvent>();
        foreach (var (id, name, rpm) in pumps)
        {
            if (rpm is not double r) continue; // no tachometer reading: cannot judge
            if (!_pumps.TryGetValue(id, out var s)) _pumps[id] = s = new PumpState();

            if (r >= ArmRpm) { s.Armed = true; s.Low = 0; s.High++; }
            else if (r < StallRpm) { s.Low++; s.High = 0; }
            else { s.Low = 0; s.High = 0; }

            if (!s.Stopped && s.Armed && s.Low >= StallPolls)
            {
                s.Stopped = true;
                events.Add(new PumpGuardEvent(PumpGuardEventKind.PumpStopped, name,
                    $"{name} reads {r:F0} RPM — the pump has stopped or lost its tachometer signal. Save your work; FANZi set the fans to full speed."));
            }
            else if (s.Stopped && s.High >= StallPolls)
            {
                s.Stopped = false;
                events.Add(new PumpGuardEvent(PumpGuardEventKind.PumpRecovered, name, $"{name} is running again ({r:F0} RPM)."));
            }
        }

        if (loop?.CoolantC is double c)
        {
            int level = c >= CoolantHotC ? 2 : c >= CoolantWarmC ? 1 : 0;
            if (level < _coolantLevel)
            {
                // Hysteresis: step down only when clearly below the lower threshold.
                double threshold = _coolantLevel == 2 ? CoolantHotC : CoolantWarmC;
                if (c > threshold - CoolantHysteresisC) level = _coolantLevel;
            }
            if (level != _coolantLevel)
            {
                string who = string.IsNullOrWhiteSpace(loop.CoolerName) ? "Coolant" : $"{loop.CoolerName} coolant";
                events.Add(level switch
                {
                    2 => new PumpGuardEvent(PumpGuardEventKind.CoolantHot, loop.CoolerName, $"{who} is {c:F1} °C — the loop is close to its limit. Fans set to full speed."),
                    1 => new PumpGuardEvent(PumpGuardEventKind.CoolantWarm, loop.CoolerName, $"{who} is {c:F1} °C — check radiator airflow and dust."),
                    _ => new PumpGuardEvent(PumpGuardEventKind.CoolantOk, loop.CoolerName, $"{who} is back to {c:F1} °C."),
                });
                _coolantLevel = level;
            }
        }

        if (loop?.FlowLph is double f)
        {
            if (f >= FlowLowLph * 2) _flowArmed = true;
            if (_flowArmed && f < FlowLowLph) { _flowLowPolls++; _flowOkPolls = 0; }
            else { _flowOkPolls++; _flowLowPolls = 0; }

            if (!_flowLow && _flowLowPolls >= StallPolls)
            {
                _flowLow = true;
                events.Add(new PumpGuardEvent(PumpGuardEventKind.FlowLow, loop.CoolerName, $"Coolant flow fell to {f:F0} L/h — pump, kinked tube or air in the loop. Fans set to full speed."));
            }
            else if (_flowLow && _flowOkPolls >= StallPolls)
            {
                _flowLow = false;
                events.Add(new PumpGuardEvent(PumpGuardEventKind.FlowOk, loop.CoolerName, $"Coolant flow is back ({f:F0} L/h)."));
            }
        }
        return events;
    }

    /// <summary>True while the loop needs emergency cooling (pump stopped, coolant hot or flow low).</summary>
    public bool EmergencyActive => AnyPumpStopped || _coolantLevel == 2 || _flowLow;

    public string CoolantLevelText => _coolantLevel switch { 2 => "hot", 1 => "warm", _ => "ok" };
}

/// <summary>Sensor names that mean "coolant temperature" on liquid coolers and boards with a water-in header.</summary>
public static class CoolingLoopNames
{
    public static bool IsCoolantSensor(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string n = name.ToLowerInvariant();
        return n.Contains("liquid") || n.Contains("coolant") || n.Contains("water") || n.Contains("fluid") || n.Contains("t_sensor") && n.Contains("w_");
    }
}
