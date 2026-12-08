using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Rgb;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// 4.7 sync with other lighting software: per-device owner, Windows Dynamic Lighting (status, hand over / give back,
/// follow its colour) and giving closed apps their lights back when FANZi exits.
/// </summary>
public partial class RgbControlViewModel
{
    private readonly RgbDeviceOwnership _ownership = new();
    private Dictionary<string, string> _ownerMap = new(StringComparer.OrdinalIgnoreCase);
    private DynamicLightingState _dynamicLighting = DynamicLightingState.None;
    private List<string> _dlTakenOver = new();
    private Action<Dictionary<string, string>>? _persistOwners;
    private Action<bool, bool, List<string>>? _persistSync;
    private bool _applyingSync;

    /// <summary>Colour of the device cards follows Windows Dynamic Lighting (or the Windows accent colour).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FollowWindowsText))]
    private bool _followWindowsLighting;

    /// <summary>Start the apps FANZi closed again when FANZi exits.</summary>
    [ObservableProperty] private bool _restoreAppsOnExit = true;

    [ObservableProperty] private bool _hasDynamicLighting;
    [ObservableProperty] private string _dynamicLightingStatus = "";
    [ObservableProperty] private bool _canHandDynamicLightingToFanzi;
    [ObservableProperty] private bool _canGiveDynamicLightingBack;
    [ObservableProperty] private string _devicesOwnerSummary = "";

    public string FollowWindowsText => FollowWindowsLighting
        ? "On: FANZi's colour follows Windows (Settings → Personalisation → Dynamic Lighting, or your accent colour)."
        : "Off: FANZi uses its own colours.";

    private IRelayCommand<RgbDeviceInfo>? _cycleOwnerCommand;
    /// <summary>Device card chip: FANZi → its own app → off → FANZi.</summary>
    public IRelayCommand<RgbDeviceInfo> CycleDeviceOwnerCommand => _cycleOwnerCommand ??= new RelayCommand<RgbDeviceInfo>(CycleOwner);

    private IRelayCommand? _handDlCommand;
    public IRelayCommand HandDynamicLightingToFanziCommand => _handDlCommand ??= new RelayCommand(HandDynamicLightingToFanzi);

    private IRelayCommand? _giveDlBackCommand;
    public IRelayCommand GiveDynamicLightingBackCommand => _giveDlBackCommand ??= new RelayCommand(GiveDynamicLightingBack);

    /// <summary>Loads the 4.7 sync settings and their save callbacks (called by MainWindowViewModel).</summary>
    public void ApplySyncSettings(IReadOnlyDictionary<string, string>? owners, bool followWindows, bool restoreOnExit, IEnumerable<string>? dlTakenOver,
        Action<Dictionary<string, string>> persistOwners, Action<bool, bool, List<string>> persistSync)
    {
        _applyingSync = true;
        try
        {
            _ownerMap = owners is null ? new(StringComparer.OrdinalIgnoreCase) : new(owners, StringComparer.OrdinalIgnoreCase);
            _ownership.Set(_ownerMap);
            _rgbService.SetDeviceOwnership(_ownership);
            FollowWindowsLighting = followWindows;
            RestoreAppsOnExit = restoreOnExit;
            TakeOverLedger.RestoreOnExit = restoreOnExit;
            _dlTakenOver = dlTakenOver?.ToList() ?? new();
        }
        finally { _applyingSync = false; }
        _persistOwners = persistOwners;
        _persistSync = persistSync;
        RefreshDynamicLighting();
    }

    partial void OnFollowWindowsLightingChanged(bool value)
    {
        if (_applyingSync) return;
        PersistSync();
        if (value) RefreshDynamicLighting();
    }

    partial void OnRestoreAppsOnExitChanged(bool value)
    {
        TakeOverLedger.RestoreOnExit = value;
        if (!_applyingSync) PersistSync();
    }

    private void PersistSync() => _persistSync?.Invoke(FollowWindowsLighting, RestoreAppsOnExit, _dlTakenOver.ToList());

    private void CycleOwner(RgbDeviceInfo? device)
    {
        if (device is null) return;
        string key = RgbDeviceOwnership.Key(device.Name, device.Vendor, device.Location);
        var next = RgbDeviceOwnership.Next(_ownership.Resolve(key));
        if (next == RgbDeviceOwner.Fanzi) _ownerMap.Remove(key);
        else _ownerMap[key] = next.ToString();
        _ownership.Set(_ownerMap);
        _persistOwners?.Invoke(new Dictionary<string, string>(_ownerMap, StringComparer.OrdinalIgnoreCase));
        AppLog.Info($"RGB: {device.DisplayName} → {RgbDeviceOwnership.Label(next)}.");
        ServerStatus = next switch
        {
            RgbDeviceOwner.Vendor => $"{device.DisplayName}: left to its own app — FANZi no longer writes it.",
            RgbDeviceOwner.Off => $"{device.DisplayName}: FANZi keeps it dark.",
            _ => $"{device.DisplayName}: FANZi lights it again.",
        };
        // Re-plan modes: a device given back to FANZi needs its Direct mode again; one left to its app keeps its own.
        _ = RescanDevicesAsync();
    }

    /// <summary>Reads Windows Dynamic Lighting (cheap registry read) and applies the follow-Windows colour. Never throws.</summary>
    internal void RefreshDynamicLighting()
    {
        var state = WindowsDynamicLighting.Read();
        _dynamicLighting = state;
        var active = state.ActiveDevices;
        var shared = Devices.Where(d => WindowsDynamicLighting.SharesDevice(d.Location, active)).ToList();

        void Publish()
        {
            HasDynamicLighting = state.Present;
            CanHandDynamicLightingToFanzi = active.Count > 0;
            CanGiveDynamicLightingBack = _dlTakenOver.Count > 0;
            DynamicLightingStatus = !state.Present
                ? "Windows Dynamic Lighting is not available on this PC."
                : !state.GlobalEnabled
                    ? "Windows Dynamic Lighting is off — FANZi has the lights to itself."
                    : active.Count == 0
                        ? "Windows Dynamic Lighting is on, but no lighting device is assigned to it."
                        : shared.Count > 0
                            ? $"Windows Dynamic Lighting also lights {string.Join(", ", shared.Select(d => d.DisplayName))} — the two overwrite each other. Hand them to FANZi, or set the device to \"Its own app\"."
                            : $"Windows Dynamic Lighting lights {active.Count} device(s) FANZi does not drive ({string.Join(", ", active.Select(d => d.VidPid))}).";

            int vendor = _ownerMap.Values.Count(v => v == nameof(RgbDeviceOwner.Vendor));
            int off = _ownerMap.Values.Count(v => v == nameof(RgbDeviceOwner.Off));
            DevicesOwnerSummary = vendor + off == 0 ? "" : $"{vendor} device(s) left to their own app, {off} kept dark.";

            if (FollowWindowsLighting && state.Color is RgbColor c && _aiOverride is null && c != PrimaryColor)
            {
                PrimaryColor = c;
                SyncPrimarySliders();
                AiLightingStatus = $"Following Windows {(state.UsesAccentColor ? "accent colour" : "Dynamic Lighting colour")} {c.ToHex()}.";
            }
        }

        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Publish();
        else Avalonia.Threading.Dispatcher.UIThread.Post(Publish);
    }

    private void HandDynamicLightingToFanzi()
    {
        var names = _dynamicLighting.ActiveDevices.Select(d => d.RegistryName).ToList();
        int n = WindowsDynamicLighting.SetDevicesEnabled(names, enabled: false);
        foreach (var name in names) if (!_dlTakenOver.Contains(name)) _dlTakenOver.Add(name);
        PersistSync();
        ServerStatus = n > 0
            ? $"Windows Dynamic Lighting switched off for {n} device(s). If Windows still lights them, sign out and back in once."
            : "Nothing changed — no device was under Windows Dynamic Lighting.";
        RefreshDynamicLighting();
        _ = RescanDevicesAsync();
    }

    private void GiveDynamicLightingBack()
    {
        int n = WindowsDynamicLighting.SetDevicesEnabled(_dlTakenOver, enabled: true);
        _dlTakenOver.Clear();
        PersistSync();
        ServerStatus = $"Windows Dynamic Lighting switched back on for {n} device(s).";
        RefreshDynamicLighting();
    }
}
