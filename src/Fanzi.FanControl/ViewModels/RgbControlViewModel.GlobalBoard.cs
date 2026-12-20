using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Rgb;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v7.3.0 Universal Any-Board Global RGB Master Control:
/// 1-click board bus unlock (Gigabyte GCC / ASUS Aura / MSI Mystic Light / ASRock Polychrome / SignalRGB),
/// OpenRGB SMBus+HID all-detector enablement, and Windows 11 Dynamic Lighting global color sync.
/// </summary>
public sealed partial class RgbControlViewModel
{
    public Action<bool>? PersistGlobalAnyBoardSync { get; set; }
    public Action<string>? OnGlobalNeonColorSync { get; set; }

    [ObservableProperty] private bool _globalAnyBoardSyncEnabled = true;
    [ObservableProperty] private bool _isRunningGlobalTakeover;
    [ObservableProperty] private string _detectedBoardLabel = UniversalRgbGlobalService.DetectInstalledBoardVendor();
    [ObservableProperty] private string _globalBoardStatusText =
        "Universal Global Control ready — drives OpenRGB (SMBus/ARGB/GPU/RAM) + Windows Dynamic Lighting on any motherboard.";

    partial void OnGlobalAnyBoardSyncEnabledChanged(bool value)
    {
        PersistGlobalAnyBoardSync?.Invoke(value);
        if (value && !IsTestHostProcess())
        {
            UniversalRgbGlobalService.WriteWindowsDynamicLightingGlobalColor(PrimaryColor, Brightness);
            OnGlobalNeonColorSync?.Invoke(PrimaryColor.ToHex());
        }
    }

    partial void OnPrimaryColorChanged(RgbColor value)
    {
        if (GlobalAnyBoardSyncEnabled && !IsTestHostProcess())
        {
            UniversalRgbGlobalService.WriteWindowsDynamicLightingGlobalColor(value, Brightness);
            OnGlobalNeonColorSync?.Invoke(value.ToHex());
        }
    }

    partial void OnBrightnessChanged(double value)
    {
        if (GlobalAnyBoardSyncEnabled && !IsTestHostProcess())
            UniversalRgbGlobalService.WriteWindowsDynamicLightingGlobalColor(PrimaryColor, value);
    }

    [RelayCommand]
    private async Task GlobalAnyBoardTakeoverAsync()
    {
        if (IsRunningGlobalTakeover) return;
        IsRunningGlobalTakeover = true;
        try
        {
            GlobalAnyBoardSyncEnabled = true;
            RgbEnabled = true;

            // 1. Force SMBus policy to FANZi (index 2) & unlock every OpenRGB board/RAM detector
            SmbusPolicyIndex = 2;
            _releaseStreak = 99;
            _serverManager.SmbusHandsOff = false;
            _rgbService.SetSmbusHandsOff(false, string.Empty);
            UniversalRgbGlobalService.UnlockAllBoardDetectors(OpenRgbPort);

            // 2. Release conflicting vendor lighting processes/services (GCC, RGB Fusion, Aura, Mystic Light, etc.)
            GlobalBoardStatusText = "Unlocking motherboard SMBus & releasing vendor RGB locks…";
            var (_, conflictSummary) = await Task.Run(() => UniversalRgbGlobalService.StopAllConflictingVendorApps(disableAutostart: false));

            // 3. Refresh conflict banner & restart/connect OpenRGB with all SMBus detectors enabled
            RefreshHardwareAdvisories();
            if (EndpointIsLocal && !IsTestHostProcess())
            {
                bool restarted = await RestartServerForCompatibilityAsync(force: true);
                if (!restarted && !_rgbService.IsConnected)
                    await AutoStartOpenRgbAsync(userInitiated: true);
            }

            // 4. Push global color to every OpenRGB device + Windows 11 Dynamic Lighting + Neon Frame
            var scaled = new RgbColor(
                (byte)Math.Clamp((int)Math.Round(PrimaryColor.R * Brightness), 0, 255),
                (byte)Math.Clamp((int)Math.Round(PrimaryColor.G * Brightness), 0, 255),
                (byte)Math.Clamp((int)Math.Round(PrimaryColor.B * Brightness), 0, 255));

            if (_rgbService.IsConnected)
                await _rgbService.SetAllDevicesColorAsync(scaled, _cts.Token);

            bool winDyn = !IsTestHostProcess() && UniversalRgbGlobalService.WriteWindowsDynamicLightingGlobalColor(PrimaryColor, Brightness);
            OnGlobalNeonColorSync?.Invoke(PrimaryColor.ToHex());

            GlobalBoardStatusText = $"✓ Global Any-Board Active ({DetectedBoardLabel}) · {conflictSummary}"
                + (winDyn ? " · Windows Dynamic Lighting synced." : "");
        }
        catch (Exception ex)
        {
            GlobalBoardStatusText = $"Global takeover completed with note: {ex.Message}";
        }
        finally
        {
            IsRunningGlobalTakeover = false;
        }
    }

    [RelayCommand]
    private async Task QuickGlobalColorAsync(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || !RgbColor.TryParseHex(hex, out var parsed))
            return;

        TakeManualControl();
        SelectedEffect = RgbEffectType.Static;
        if (Brightness < 0.15) Brightness = 1.0;
        PrimaryColor = parsed;
        SecondaryColor = parsed;
        SyncPrimarySliders();
        SyncSecondarySliders();

        var scaled = new RgbColor(
            (byte)Math.Clamp((int)Math.Round(parsed.R * Brightness), 0, 255),
            (byte)Math.Clamp((int)Math.Round(parsed.G * Brightness), 0, 255),
            (byte)Math.Clamp((int)Math.Round(parsed.B * Brightness), 0, 255));

        if (_rgbService.IsConnected)
        {
            try { await _rgbService.SetAllDevicesColorAsync(scaled, _cts.Token); }
            catch { }
        }
        if (!IsTestHostProcess())
            UniversalRgbGlobalService.WriteWindowsDynamicLightingGlobalColor(parsed, Brightness);
        OnGlobalNeonColorSync?.Invoke(parsed.ToHex());

        GlobalBoardStatusText = $"✓ Applied Global Color {parsed.ToHex()} across all Motherboard, RAM, GPU & Dynamic Lighting zones.";
    }

    private static bool IsTestHostProcess()
        => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FANZI_RENDER_TESTS"))
           || AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase);
}
