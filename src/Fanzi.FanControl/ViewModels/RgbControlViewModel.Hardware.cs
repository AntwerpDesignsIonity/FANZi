using Fanzi.FanControl.Services.Rgb;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.OpenRgb;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v3 RGB hardware coverage: conflicting RGB software, the PawnIO driver (RAM / motherboard RGB),
/// and an automatic restart of an OpenRGB server that refuses FANZi's mode changes.
/// </summary>
public partial class RgbControlViewModel
{
    // ── Conflicting RGB software ─────────────────────────────────────────────

    private IReadOnlyList<RgbConflictDetector.Conflict> _conflicts = Array.Empty<RgbConflictDetector.Conflict>();

    [ObservableProperty] private bool _hasRgbConflicts;
    [ObservableProperty] private string _rgbConflictMessage = string.Empty;

    private IAsyncRelayCommand? _closeConflictingAppsCommand;
    public IAsyncRelayCommand CloseConflictingAppsCommand =>
        _closeConflictingAppsCommand ??= new AsyncRelayCommand(() => CloseConflictingAppsAsync(disableAutostart: false));

    private IAsyncRelayCommand? _disableConflictingAppsCommand;
    /// <summary>Stops the conflicting apps AND their services, and turns their auto-start off (4.2).</summary>
    public IAsyncRelayCommand DisableConflictingAppsCommand =>
        _disableConflictingAppsCommand ??= new AsyncRelayCommand(() => CloseConflictingAppsAsync(disableAutostart: true));

    /// <summary>Short title for the blocking banner, e.g. "SignalRGB is controlling your lights".</summary>
    [ObservableProperty] private string _rgbConflictTitle = string.Empty;

    // ── PawnIO ───────────────────────────────────────────────────────────────

    [ObservableProperty] private bool _showPawnIoPrompt;
    [ObservableProperty] private string _pawnIoStatus =
        "Install it once so OpenRGB can reach RGB memory and onboard lighting (GPU lighting works without it).";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PawnIoButtonText))]
    private bool _isInstallingPawnIo;

    public string PawnIoButtonText => IsInstallingPawnIo ? "Installing…" : "Install PawnIO";

    private IAsyncRelayCommand? _installPawnIoCommand;
    public IAsyncRelayCommand InstallPawnIoCommand =>
        _installPawnIoCommand ??= new AsyncRelayCommand(InstallPawnIoAsync, () => !IsInstallingPawnIo);

    // ── Server compatibility ─────────────────────────────────────────────────

    private bool _compatRestartTried;

    /// <summary>Refreshes the conflict and PawnIO banners. Cheap; safe to call on every device refresh.</summary>
    internal void RefreshHardwareAdvisories()
    {
        if (!OperatingSystem.IsWindows()) return;

        var conflicts = RgbConflictDetector.Find();
        bool pawnIoMissing = !PawnIoInstaller.IsInstalled;

        // 4.7: Windows Dynamic Lighting state + follow-Windows colour.
        RefreshDynamicLighting();

        // 4.5: decide who drives SMBus lighting before anything is written to it.
        bool coexistenceChanged = EvaluateCoexistence(conflicts, out var decision);
        bool handsOff = _smbusHandsOffApplied;
        var banner = BuildCoexistenceBanner(conflicts, decision);
        string policyStatus = handsOff
            ? (decision.Owners.Count > 0
                ? $"RAM / onboard lighting is left to {string.Join(", ", decision.Owners)}. FANZi does not scan or write that bus."
                : "RAM / onboard lighting is left to the vendor app. FANZi does not scan or write that bus.")
            : decision.Risky
                ? $"FANZi drives RAM / onboard lighting while {string.Join(", ", decision.Owners)} is running — two writers on one bus."
                : "FANZi drives RAM and onboard lighting.";

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _conflicts = conflicts;
            SmbusHandsOff = handsOff;
            SmbusPolicyStatus = policyStatus;
            // The "left to the vendor app" choice with no vendor app running needs no banner.
            ConflictIsSharing = banner.Sharing;
            RgbConflictTitle = banner.Title;
            RgbConflictMessage = banner.Message;
            HasRgbConflicts = conflicts.Count > 0;
            OnPropertyChanged(nameof(ConnectionChipText));
            OnPropertyChanged(nameof(ConnectionDotColor));
            if (!IsInstallingPawnIo)
                ShowPawnIoPrompt = pawnIoMissing && !handsOff; // PawnIO is only needed for the bus FANZi is not touching
        });

        if (coexistenceChanged && _coexistencePrimed)
            _ = ApplyCoexistenceChangeAsync();
        _coexistencePrimed = true;

        // 4.6: lighting-only apps are closed without asking when "take over automatically" is on.
        try { MaybeAutoTakeOver(conflicts); }
        catch (Exception ex) { AppLog.Info("RGB automatic take-over check failed: " + ex.Message); }
    }

    private bool _coexistencePrimed;

    /// <summary>Banner body: what the other app does and which services keep relaunching it. Pure — unit-tested.</summary>
    internal static string BuildConflictMessage(IReadOnlyList<RgbConflictDetector.Conflict> conflicts)
    {
        var services = conflicts.SelectMany(c => c.ServiceNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string text = "It repaints the same RAM, GPU and USB lighting many times a second, so every colour FANZi sends is overwritten immediately. ";
        text += services.Length > 0
            ? $"Its background service ({string.Join(", ", services)}) relaunches it — use \"Stop & disable autostart\" to hand the lighting to FANZi for good."
            : "Close it to hand the lighting to FANZi.";
        return text;
    }

    private async Task CloseConflictingAppsAsync(bool disableAutostart)
    {
        var conflicts = RgbConflictDetector.Find();
        if (conflicts.Count == 0) conflicts = _conflicts;
        if (conflicts.Count == 0) return;

        ConnectionStatus = $"Stopping {RgbConflictDetector.Describe(conflicts)}…";
        int stopped = await Task.Run(() => RgbConflictDetector.Stop(conflicts, disableAutostart));
        // The user stopped the vendor app on purpose: take the decision again now, without the settle delay.
        _releaseStreak = 99;
        EvaluateCoexistence(RgbConflictDetector.Find(), out _);
        ConnectionStatus = $"Closed {stopped} process(es) — rescanning RGB devices…";

        // The devices those apps held only appear after OpenRGB detects again.
        await RestartServerForCompatibilityAsync(force: true);
        RefreshHardwareAdvisories();
    }

    private async Task InstallPawnIoAsync()
    {
        IsInstallingPawnIo = true;
        InstallPawnIoCommand.NotifyCanExecuteChanged();
        try
        {
            var progress = new Progress<string>(m => PawnIoStatus = m);
            var result = await PawnIoInstaller.InstallAsync(progress, _cts.Token);
            PawnIoStatus = result.Message;

            if (result.Success && !result.RebootRequired)
            {
                // OpenRGB only probes SMBus at start-up: restart it so RAM / motherboard RGB appear.
                await RestartServerForCompatibilityAsync(force: true);
            }
        }
        finally
        {
            IsInstallingPawnIo = false;
            InstallPawnIoCommand.NotifyCanExecuteChanged();
            ShowPawnIoPrompt = !PawnIoInstaller.IsInstalled || PawnIoStatus.Contains("restart", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// When the connected OpenRGB server refused FANZi's mode changes, restart it once with FANZi's
    /// compatible config, then reconnect. <paramref name="force"/> restarts regardless (after a driver
    /// install or closing conflicting apps). Returns true when reconnected.
    /// </summary>
    private async Task<bool> RestartServerForCompatibilityAsync(bool force = false)
    {
        // 4.1: never stop or relaunch OpenRGB for a remote endpoint — that PC owns its server.
        if (!EndpointIsLocal)
        {
            ConnectionStatus = $"AEDi: OpenRGB at {EndpointLabel} must be restarted on that PC";
            return false;
        }

        if (!force)
        {
            if (_compatRestartTried || !_rgbService.ModeChangesRejected) return false;
            _compatRestartTried = true;
        }

        ConnectionStatus = force
            ? "AEDi: Restarting OpenRGB to detect all RGB hardware…"
            : "AEDi: OpenRGB refused colour-mode changes — restarting it with FANZI's compatible settings…";
        AppLog.Info($"RGB: {ConnectionStatus}");

        _rgbService.Disconnect();
        bool started = await _serverManager.RestartForCompatibilityAsync(OpenRgbPort, _cts.Token);
        ServerStatus = _serverManager.Status;
        IsServerRunning = started;
        if (!started) return false;

        // OpenRGB opens its SDK socket only after device detection; retry for ~20 s.
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (await _rgbService.TryConnectAsync(OpenRgbHost, OpenRgbPort, _cts.Token))
            {
                IsConnected = true;
                ConnectionStatus = $"Connected — {_rgbService.ServerVersion}";
                if (force) await RefreshDevicesAsync();
                _ = FollowLateDevicesAsync(_cts.Token);
                return true;
            }
            await Task.Delay(1000, _cts.Token);
        }

        IsConnected = false;
        ConnectionStatus = _rgbService.ServerVersion;
        return false;
    }
}
