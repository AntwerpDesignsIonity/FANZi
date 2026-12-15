using Fanzi.FanControl.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Fanzi.FanControl.Services;

public sealed record CalibrationStepSample(double DutyPercent, double MeasuredRpm);

public sealed record FanCalibrationResult(
    string ChannelName,
    double SpinUpDutyPercent,
    double MaxMeasuredRpm,
    IReadOnlyList<FanCurvePoint> RecommendedCurve,
    string Summary);

public sealed record ThermalWatchdogEvaluation(
    bool IsEmergency,
    string Reason,
    double RecommendedDutyPercent,
    bool PumpStallDetected);

/// <summary>
/// Thermal &amp; Fan Safety Watchdog + 1-Click Acoustic Fan Curve Auto-Calibrator.
/// Monitors CPU/GPU emergency ceiling and AIO pump stall (0 RPM debounce) to trigger instant
/// 100% fan override + red neon alert, and builds tailored silent curves from real RPM sweeps.
/// </summary>
public sealed class ThermalSafetyWatchdogService
{
    private int _pumpZeroStreak;
    private bool _emergencyLatched;
    private string _latchedReason = "";

    public bool IsEmergencyLatched => _emergencyLatched;

    public ThermalWatchdogEvaluation Evaluate(
        double? cpuTempC,
        double? gpuTempC,
        double? pumpRpm,
        bool hasPumpDetected,
        double emergencyCeilingC = 95.0,
        bool watchPumpStall = true)
    {
        double ceiling = Math.Clamp(emergencyCeilingC, 75.0, 105.0);
        double hystClear = ceiling - 6.0;

        bool cpuHot = cpuTempC is double c && c >= ceiling;
        bool gpuHot = gpuTempC is double g && g >= ceiling;

        bool pumpStalled = false;
        if (watchPumpStall && hasPumpDetected && pumpRpm is double pr)
        {
            if (pr <= 50) _pumpZeroStreak++;
            else _pumpZeroStreak = 0;
            pumpStalled = _pumpZeroStreak >= 3; // 3 consecutive samples prevents sensor glitch false alarms
        }
        else
        {
            _pumpZeroStreak = 0;
        }

        if (pumpStalled)
        {
            _emergencyLatched = true;
            _latchedReason = "CRITICAL: AIO Pump stalled (0 RPM) — Emergency 100% fan override active!";
            return new ThermalWatchdogEvaluation(true, _latchedReason, 100, true);
        }

        if (cpuHot || gpuHot)
        {
            _emergencyLatched = true;
            _latchedReason = cpuHot
                ? string.Create(CultureInfo.InvariantCulture, $"EMERGENCY: CPU reached {cpuTempC:F0} °C (limit {ceiling:F0} °C) — All fans forced to 100%!")
                : string.Create(CultureInfo.InvariantCulture, $"EMERGENCY: GPU reached {gpuTempC:F0} °C (limit {ceiling:F0} °C) — All fans forced to 100%!");
            return new ThermalWatchdogEvaluation(true, _latchedReason, 100, false);
        }

        if (_emergencyLatched)
        {
            bool cpuSafe = cpuTempC is null || cpuTempC <= hystClear;
            bool gpuSafe = gpuTempC is null || gpuTempC <= hystClear;
            if (cpuSafe && gpuSafe && !pumpStalled)
            {
                _emergencyLatched = false;
                _latchedReason = "";
            }
            else
            {
                return new ThermalWatchdogEvaluation(true, _latchedReason, 100, false);
            }
        }

        return new ThermalWatchdogEvaluation(false, "Thermal Watchdog armed — all sensors within safe operating limits.", 0, false);
    }

    public void ResetLatch()
    {
        _emergencyLatched = false;
        _latchedReason = "";
        _pumpZeroStreak = 0;
    }

    /// <summary>
    /// Computes an acoustic-optimized 5-point fan curve from real measured (Duty%, RPM) calibration sweep samples.
    /// Automatically sits just above the fan's spin-up threshold at idle and ramps smoothly to 100% under heavy load.
    /// </summary>
    public static FanCalibrationResult ComputeCalibratedCurve(string channelName, IReadOnlyList<CalibrationStepSample> samples)
    {
        var ordered = samples.OrderBy(s => s.DutyPercent).ToList();
        var firstSpin = ordered.FirstOrDefault(s => s.MeasuredRpm >= 150);
        double spinUpDuty = firstSpin?.DutyPercent ?? 30.0;
        double maxRpm = ordered.Count > 0 ? ordered.Max(s => s.MeasuredRpm) : 0;

        double idleDuty = Math.Clamp(Math.Ceiling(spinUpDuty + 5.0), 25.0, 45.0);
        double warmDuty = Math.Clamp(idleDuty + 14.0, 40.0, 62.0);
        double loadDuty = Math.Clamp(warmDuty + 18.0, 60.0, 82.0);
        double highDuty = Math.Clamp(loadDuty + 14.0, 80.0, 95.0);

        var curve = new List<FanCurvePoint>
        {
            new() { TemperatureC = 35, FanPercent = idleDuty },
            new() { TemperatureC = 50, FanPercent = warmDuty },
            new() { TemperatureC = 65, FanPercent = loadDuty },
            new() { TemperatureC = 78, FanPercent = highDuty },
            new() { TemperatureC = 88, FanPercent = 100 }
        };

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"Calibrated {channelName}: spin-up {spinUpDuty:F0}%, peak {maxRpm:F0} RPM → quiet idle {idleDuty:F0}% ramping smoothly to 100% @ 88 °C.");

        return new FanCalibrationResult(channelName, spinUpDuty, maxRpm, curve, summary);
    }
}
