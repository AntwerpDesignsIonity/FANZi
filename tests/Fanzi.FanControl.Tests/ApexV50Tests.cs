using Avalonia.Input;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Tools;
using System;
using System.Linq;

namespace Fanzi.FanControl.Tests;

public sealed class ApexV50Tests
{
    [Fact]
    public void UsbDebug_ExtractsVidPidAndDescribesErrorCodes()
    {
        Assert.Equal("VID_0416 : PID_5020", UsbDebugService.ExtractVidPid(@"USB\VID_0416&PID_5020\6&1A2B3C4D&0&2"));
        Assert.Equal("Root Hub / Bus", UsbDebugService.ExtractVidPid(@"PCI\VEN_1022&DEV_149C"));
        Assert.Contains("Code 43", UsbDebugService.DescribeProblemCode(43));
        Assert.Contains("Code 10", UsbDebugService.DescribeProblemCode(10));
        Assert.Contains("working properly", UsbDebugService.DescribeProblemCode(0));
    }

    [Fact]
    public void SafeModeBoot_ParsesBcdEnumModesAccurately()
    {
        Assert.Equal(WindowsBootMode.Normal, SafeModeBootService.ParseBcdEnumOutput("identifier {current}\npath \\Windows\\system32\\winload.efi"));
        Assert.Equal(WindowsBootMode.SafeModeMinimal, SafeModeBootService.ParseBcdEnumOutput("safeboot                Minimal"));
        Assert.Equal(WindowsBootMode.SafeModeNetwork, SafeModeBootService.ParseBcdEnumOutput("safeboot                Network"));
        Assert.Equal(WindowsBootMode.SafeModeCommandPrompt, SafeModeBootService.ParseBcdEnumOutput("safeboot                Minimal\nsafebootalternateshell  Yes"));
    }

    [Fact]
    public void AppAutoProfiles_MatchesGamesAndCreativeAppsAndRevertsWhenClosed()
    {
        var svc = new AppAutoProfileService();
        var rules = AppAutoProfileService.CreateDefaultRules();

        var gameMatch = svc.DetectActiveRule(rules, new[] { "explorer", "chrome", "cs2" });
        Assert.NotNull(gameMatch);
        Assert.Equal("Gaming", gameMatch!.Category);

        var renderMatch = svc.DetectActiveRule(rules, new[] { "explorer", "blender.exe" });
        Assert.NotNull(renderMatch);
        Assert.Equal("MaxCool", renderMatch!.FanMode);

        var idleMatch = svc.DetectActiveRule(rules, new[] { "explorer", "notepad" });
        Assert.Null(idleMatch);
    }

    [Fact]
    public void ThermalSafetyWatchdog_TriggersAtCeilingReleasesWithHysteresisAndDebouncesPumpStall()
    {
        var wd = new ThermalSafetyWatchdogService();

        // Normal temps
        var ok = wd.Evaluate(cpuTempC: 62, gpuTempC: 58, pumpRpm: 2600, hasPumpDetected: true, emergencyCeilingC: 95);
        Assert.False(ok.IsEmergency);

        // Emergency CPU spike
        var hot = wd.Evaluate(cpuTempC: 96, gpuTempC: 60, pumpRpm: 2600, hasPumpDetected: true, emergencyCeilingC: 95);
        Assert.True(hot.IsEmergency);
        Assert.Equal(100, hot.RecommendedDutyPercent);

        // Still latched at 92C (inside 6C hysteresis band)
        var stillLatched = wd.Evaluate(cpuTempC: 92, gpuTempC: 60, pumpRpm: 2600, hasPumpDetected: true, emergencyCeilingC: 95);
        Assert.True(stillLatched.IsEmergency);

        // Releases cleanly below 89C
        var cooled = wd.Evaluate(cpuTempC: 85, gpuTempC: 60, pumpRpm: 2600, hasPumpDetected: true, emergencyCeilingC: 95);
        Assert.False(cooled.IsEmergency);

        // Pump stall debounce: 2 ticks of 0 RPM does not false-trigger; 3rd consecutive tick triggers emergency
        Assert.False(wd.Evaluate(55, 50, 0, true, 95).IsEmergency);
        Assert.False(wd.Evaluate(55, 50, 0, true, 95).IsEmergency);
        var stalled = wd.Evaluate(55, 50, 0, true, 95);
        Assert.True(stalled.IsEmergency);
        Assert.True(stalled.PumpStallDetected);
    }

    [Fact]
    public void AcousticCalibration_ComputesSmoothSilentCurveAboveSpinUpDuty()
    {
        var samples = new[]
        {
            new CalibrationStepSample(20, 0),
            new CalibrationStepSample(35, 620),
            new CalibrationStepSample(50, 1050),
            new CalibrationStepSample(70, 1520),
            new CalibrationStepSample(85, 1900),
            new CalibrationStepSample(100, 2240)
        };

        var result = ThermalSafetyWatchdogService.ComputeCalibratedCurve("CPU Fan #1", samples);
        Assert.Equal(35, result.SpinUpDutyPercent);
        Assert.Equal(2240, result.MaxMeasuredRpm);
        Assert.Equal(5, result.RecommendedCurve.Count);
        Assert.True(result.RecommendedCurve[0].FanPercent >= 35);
        Assert.Equal(100, result.RecommendedCurve[^1].FanPercent);
    }

    [Fact]
    public void KeyboardShortcuts_ResolvesCtrlKAndCtrlG()
    {
        Assert.Equal(new ShortcutCommand(ShortcutAction.CommandPalette), KeyboardShortcuts.Resolve(Key.K, KeyModifiers.Control));
        Assert.Equal(new ShortcutCommand(ShortcutAction.ToggleGamingHud), KeyboardShortcuts.Resolve(Key.G, KeyModifiers.Control));
    }
}
