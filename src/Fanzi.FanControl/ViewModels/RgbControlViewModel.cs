using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Rgb;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// ViewModel for the RGB lighting control panel.
/// Drives the <see cref="RgbEffectsEngine"/> on a 30 fps timer loop,
/// forwards colours to <see cref="IRgbService"/>, and exposes all
/// user-configurable settings as observable properties.
/// </summary>
public sealed partial class RgbControlViewModel : ViewModelBase, IDisposable
{
    // ── Constants ─────────────────────────────────────────────────────────────
    private const int   FrameIntervalMs       = 33;   // ~30 fps
    private const int   HardwareSendEveryNth  = 3;    // send to OpenRGB every ~100 ms

    // ── Dependencies ──────────────────────────────────────────────────────────
    private readonly IRgbService             _rgbService;
    private readonly System.Timers.Timer     _timer;
    private readonly Stopwatch               _stopwatch = Stopwatch.StartNew();
    private readonly CancellationTokenSource _cts       = new();
    private readonly SemaphoreSlim           _autoStartLock = new(1, 1);
    private CancellationTokenSource?         _watchdogCts;
    private bool _autoStartInProgress;

    // ── Hardware data (set by MainWindowViewModel on each refresh) ────────────
    private double? _cpuTempC;
    private double? _gpuTempC;
    private double? _cpuLoadPct;
    private double? _pumpRpm;
    private double? _pumpLoadPct;   // pump RPM normalised to 0-100 for reactive effects

    // Assumed maximum AIO pump speed used to normalise RPM into a 0-100 reactive signal.
    private const double MaxPumpRpm = 5000.0;

    // Frame counter for throttling hardware sends.
    private int _frameCounter;

    // 1 while a hardware frame is being written (see OnTimerTick).
    private int _frameInFlight;

    // Current device list (populated after connect).
    private int _deviceCount = 1;

    // ── Observable properties ─────────────────────────────────────────────────

    [ObservableProperty]
    private string _connectionStatus = "Starting OpenRGB automatically…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionBadgeBackground))]
    [NotifyPropertyChangedFor(nameof(ConnectionBadgeBorderBrush))]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusLabel))]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusLabelColor))]
    [NotifyPropertyChangedFor(nameof(ConnectionDotColor))]
    private bool _isConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectButtonText))]
    [NotifyPropertyChangedFor(nameof(ConnectionDotColor))]
    private bool _isConnecting;

    /// <summary>Dashboard RGB chip dot: green connected, amber connecting/starting, red offline.</summary>
    public string ConnectionDotColor => HasRgbConflicts && !ConflictIsSharing ? "#EF4444" : DotColorFor(IsConnected, IsConnecting || _autoStartInProgress);

    internal static string DotColorFor(bool connected, bool connecting)
        => connected ? "#22C55E" : connecting ? "#FBBF24" : "#EF4444";

    // Auto-start reports progress through ConnectionStatus, so refresh the dot alongside it.
    partial void OnConnectionStatusChanged(string value)
    {
        OnPropertyChanged(nameof(ConnectionDotColor));
        OnPropertyChanged(nameof(ConnectionChipText));
    }

    partial void OnIsConnectedChanged(bool value) => OnPropertyChanged(nameof(ConnectionChipText));
    partial void OnIsConnectingChanged(bool value) => OnPropertyChanged(nameof(ConnectionChipText));
    partial void OnDeviceSummaryChanged(string value) => OnPropertyChanged(nameof(ConnectionChipText));

    /// <summary>Short dashboard chip label ("Connected · 3 devices"); the full <see cref="ConnectionStatus"/> is its tooltip.</summary>
    public string ConnectionChipText => HasRgbConflicts && ConflictIsSharing
        ? ChipTextFor(IsConnected, IsConnecting || _autoStartInProgress, Devices.Count) + " · RAM left to vendor app"
        : HasRgbConflicts && !string.IsNullOrEmpty(RgbConflictTitle)
        ? "Blocked · " + RgbConflictTitle.Replace(" is controlling your lights", "").Replace(" are controlling your lights", "") + " overrides FANZi"
        : ChipTextFor(IsConnected, IsConnecting || _autoStartInProgress, Devices.Count);

    partial void OnHasRgbConflictsChanged(bool value)
    {
        OnPropertyChanged(nameof(ConnectionDotColor));
        OnPropertyChanged(nameof(ConnectionChipText));
    }

    internal static string ChipTextFor(bool connected, bool connecting, int deviceCount)
    {
        if (connected)
            return deviceCount switch
            {
                <= 0 => "Connected · no devices",
                1 => "Connected · 1 device",
                _ => $"Connected · {deviceCount} devices",
            };
        return connecting ? "Connecting…" : "Offline";
    }

    // Computed UI properties – avoids BoolConverters.IsTrue in compiled bindings
    public string ConnectionBadgeBackground  => IsConnected ? "#0D291A" : "#1C0C0C";
    public string ConnectionBadgeBorderBrush => IsConnected ? "#22C55E" : "#EF4444";
    public string ConnectionStatusLabel      => IsConnected ? "● LIVE"  : "● OFFLINE";
    public string ConnectionStatusLabelColor => IsConnected ? "#22C55E" : "#EF4444";
    public string ConnectButtonText          => IsConnecting ? "Connecting…" : "Connect";

    [ObservableProperty]
    private string _openRgbHost = "127.0.0.1";

    [ObservableProperty]
    private int _openRgbPort = 6742;

    // ── Effect / theme settings ───────────────────────────────────────────────

    [ObservableProperty]
    private RgbEffectType _selectedEffect = RgbEffectType.Pulse;

    [ObservableProperty]
    private RgbColor _primaryColor = RgbColor.Blue;

    [ObservableProperty]
    private RgbColor _secondaryColor = RgbColor.Cyan;

    [ObservableProperty]
    private double _speedMultiplier = 1.0;

    [ObservableProperty]
    private double _brightness = 1.0;

    [ObservableProperty]
    private bool _hardwareReactiveEnabled = true;

    // ── Per-channel colour editors (R/G/B sliders + hex) ─────────────────────

    [ObservableProperty]
    private int _primaryR = 0;

    [ObservableProperty]
    private int _primaryG = 100;

    [ObservableProperty]
    private int _primaryB = 255;

    [ObservableProperty]
    private string _primaryHex = "#0064FF";

    [ObservableProperty]
    private int _secondaryR = 0;

    [ObservableProperty]
    private int _secondaryG = 200;

    [ObservableProperty]
    private int _secondaryB = 255;

    [ObservableProperty]
    private string _secondaryHex = "#00C8FF";

    // ── Live preview ──────────────────────────────────────────────────────────

    [ObservableProperty]
    private RgbColor _previewColor = RgbColor.Blue;

    [ObservableProperty]
    private string _previewHex = "#0064FF";

    // ── Device list ───────────────────────────────────────────────────────────

    public ObservableCollection<RgbDeviceInfo> Devices { get; } = new();

    [ObservableProperty]
    private string _deviceSummary = "No devices detected";

    // ── Live hardware readout (drives reactive effects) ───────────────────────

    [ObservableProperty]
    private string _cpuTempDisplay = "CPU —";

    [ObservableProperty]
    private string _gpuTempDisplay = "GPU —";

    [ObservableProperty]
    private string _pumpSpeedDisplay = "Pump —";

    /// <summary>True when the CPU cooler is a pump / AIO (liquid cooling).</summary>
    [ObservableProperty]
    private bool _isLiquidCooled;

    // ── Per-zone control ──────────────────────────────────────────────────────

    /// <summary>One entry per addressable zone across all connected devices.</summary>
    public ObservableCollection<ZoneEffectViewModel> ZoneControls { get; } = new();

    /// <summary>Signature of the current zone layout, so we only rebuild on real changes.</summary>
    private string _zoneSignature = "";

    /// <summary>
    /// Immutable snapshot of the zones the frame loop sends to. Swapped atomically when the
    /// layout changes so the timer thread never enumerates the live ObservableCollection.
    /// </summary>
    private ZoneEffectViewModel[] _zoneSendList = Array.Empty<ZoneEffectViewModel>();

    /// <summary>
    /// When on, each zone is driven independently by its own effect/colour/source and
    /// pushed per-zone to the hardware. When off, the single global effect lights everything.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoneModeText))]
    private bool _zoneModeEnabled;

    public string ZoneModeText => ZoneModeEnabled ? "Per-zone control ON" : "Global effect";

    [ObservableProperty]
    private bool _hasZones;

    // ── Effect display ────────────────────────────────────────────────────────

    public ObservableCollection<RgbEffectType> AvailableEffects { get; } =
    [
        RgbEffectType.Static,
        RgbEffectType.Pulse,
        RgbEffectType.Rainbow,
        RgbEffectType.ColorWave,
        RgbEffectType.TemperatureReactive,
        RgbEffectType.CpuLoadReactive,
        RgbEffectType.Performance,
        RgbEffectType.Strobe,
        RgbEffectType.DualColorFlash,
    ];

    // ── Theme presets ─────────────────────────────────────────────────────────

    public IReadOnlyList<RgbThemePreset> Themes => RgbThemePreset.All;

    [ObservableProperty]
    private RgbThemePreset? _activeTheme;

    // ── Server management ────────────────────────────────────────────────────

    private readonly OpenRgbServerManager _serverManager;

    internal const string OpenRgbDownloadPageUrl = "https://openrgb.org/releases.html";
    internal const string PawnIoUrl = "https://pawnio.eu";
    internal const string NoDevicesStatus =
        "Connected to OpenRGB but no devices found — RAM/motherboard RGB on OpenRGB 1.0 requires the PawnIO driver (pawnio.eu) and Administrator.";
    internal const string ProtocolErrorStatus = "OpenRGB protocol error — try updating OpenRGB/FANZI";

    /// <summary>Automatic (startup / watchdog) OpenRGB downloads happen at most once per this interval.</summary>
    internal static readonly TimeSpan AutoDownloadInterval = TimeSpan.FromMinutes(10);

    private readonly DownloadThrottle _downloadThrottle;

    /// <summary>Completed once MainWindowViewModel has applied the saved OpenRGB path.</summary>
    private readonly TaskCompletionSource _openRgbSettingsApplied =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Action<string?>? _persistOpenRgbPath;

    /// <summary>
    /// File picker supplied by the view (TopLevel.StorageProvider); returns the chosen
    /// OpenRGB.exe path or null when cancelled.
    /// </summary>
    public Func<Task<string?>>? PickOpenRgbExecutable { get; set; }

    /// <summary>Last OpenRGB problem shown in the banner (install, start, connect or protocol failure).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenRgbError))]
    [NotifyPropertyChangedFor(nameof(ShowOpenRgbBanner))]
    [NotifyPropertyChangedFor(nameof(OpenRgbBannerMessage))]
    private string? _lastOpenRgbError;

    public bool HasOpenRgbError => !string.IsNullOrEmpty(LastOpenRgbError);

    /// <summary>Banner stays visible whenever OpenRGB is missing or something failed.</summary>
    public bool ShowOpenRgbBanner => !IsInstallingOpenRgb && (!IsOpenRgbInstalled || HasOpenRgbError);

    public string OpenRgbBannerTitle => IsOpenRgbInstalled ? "OpenRGB Needs Attention" : "OpenRGB Not Installed";

    public string OpenRgbBannerMessage => HasOpenRgbError
        ? LastOpenRgbError!
        : "OpenRGB is required for RGB control. Click Install to download and set up automatically.";

    [ObservableProperty]
    private string _serverStatus = "Detecting OpenRGB...";

    [ObservableProperty]
    private bool _isServerRunning;

    [ObservableProperty]
    private bool _isStartingServer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInstallButton))]
    [NotifyPropertyChangedFor(nameof(ShowOpenRgbBanner))]
    private bool _isInstallingOpenRgb;

    [ObservableProperty]
    private string _installProgress = "";

    public bool IsOpenRgbInstalled => _serverManager.IsInstalled;
    public bool ShowInstallButton => !IsOpenRgbInstalled && !IsInstallingOpenRgb;

    public string StartServerButtonText => IsStartingServer ? "Starting..." : IsServerRunning ? "Server Running" : "Start Server";

    /// <summary>Master enable/disable for RGB. When off, the server is stopped and the engine pauses.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RgbToggleText))]
    private bool _rgbEnabled = true;

    public string RgbToggleText => RgbEnabled ? "RGB Enabled" : "RGB Disabled";

    // ��─ Commands ─────────────────��────────────────────────────────────────────

    public IAsyncRelayCommand ConnectCommand       { get; }
    public IRelayCommand      DisconnectCommand    { get; }
    public IRelayCommand<RgbThemePreset> ApplyThemeCommand { get; }
    public IAsyncRelayCommand StartServerCommand   { get; }
    public IRelayCommand      StopServerCommand    { get; }
    public IAsyncRelayCommand InstallOpenRgbCommand { get; }
    public IAsyncRelayCommand RescanDevicesCommand { get; }
    public IAsyncRelayCommand RestartServerCommand { get; }
    public IAsyncRelayCommand TestRgbCommand       { get; }
    public IRelayCommand      OpenOpenRgbDownloadPageCommand { get; }
    public IAsyncRelayCommand LocateOpenRgbCommand { get; }
    public IAsyncRelayCommand RetryOpenRgbCommand  { get; }
    public IRelayCommand      OpenPawnIoCommand    { get; }

    // ── Constructor ───────────────────────────────────────────────────────────

    /// <param name="rgbService">RGB bus (OpenRGB SDK client).</param>
    /// <param name="utcClock">Clock for the auto-download throttle (tests); defaults to UTC now.</param>
    public RgbControlViewModel(IRgbService rgbService, Func<DateTime>? utcClock = null)
        : this(rgbService, new OpenRgbServerManager(), utcClock, startBackgroundWork: true)
    {
    }

    /// <param name="serverManager">OpenRGB process/install manager (tests pass one with fake detection).</param>
    /// <param name="startBackgroundWork">False (tests) skips the frame timer and the OpenRGB auto-start.</param>
    internal RgbControlViewModel(
        IRgbService rgbService,
        OpenRgbServerManager serverManager,
        Func<DateTime>? utcClock,
        bool startBackgroundWork)
    {
        _rgbService = rgbService;
        _serverManager = serverManager;
        _downloadThrottle = new DownloadThrottle(AutoDownloadInterval, utcClock);

        ConnectCommand    = new AsyncRelayCommand(ConnectAsync);
        DisconnectCommand = new RelayCommand(DisconnectFromServer);
        ApplyThemeCommand = new RelayCommand<RgbThemePreset>(p => { TakeManualControl(); ApplyTheme(p); });
        StartServerCommand = new AsyncRelayCommand(StartServerAsync);
        StopServerCommand  = new RelayCommand(StopServer);
        InstallOpenRgbCommand = new AsyncRelayCommand(InstallOpenRgbAsync);
        RescanDevicesCommand = new AsyncRelayCommand(RescanDevicesAsync);
        RestartServerCommand = new AsyncRelayCommand(RestartServerAsync);
        TestRgbCommand = new AsyncRelayCommand(TestRgbAsync);
        OpenOpenRgbDownloadPageCommand = new RelayCommand(() => OpenUrl(OpenRgbDownloadPageUrl));
        LocateOpenRgbCommand = new AsyncRelayCommand(LocateOpenRgbAsync);
        RetryOpenRgbCommand = new AsyncRelayCommand(RetryOpenRgbAsync);
        OpenPawnIoCommand = new RelayCommand(() => OpenUrl(PawnIoUrl));
        InitializeStudio();

        _serverManager.DetectInstallation();
        ServerStatus = _serverManager.Status;
        NotifyInstallStateChanged();

        // Sync slider sets from initial color constants.
        SyncPrimarySliders();
        SyncSecondarySliders();

        // Start the frame loop.
        _timer = new System.Timers.Timer(FrameIntervalMs);
        _timer.Elapsed += OnTimerTick;
        _timer.AutoReset = true;
        if (!startBackgroundWork) return;
        _timer.Start();

        // Auto-start OpenRGB server in the background and auto-connect.
        // No user action needed — server boots silently with FANZI.
        _ = AutoStartOpenRgbAsync();
    }

    /// <summary>
    /// Detects / installs / starts OpenRGB and connects. Always ends by starting the
    /// connection watchdog — also on failure — so OpenRGB is picked up once it becomes
    /// available. Automatic downloads are throttled to one per <see cref="AutoDownloadInterval"/>;
    /// <paramref name="userInitiated"/> (Retry / Locate) bypasses the throttle.
    /// </summary>
    private async Task AutoStartOpenRgbAsync(bool userInitiated = false)
    {
        if (!await _autoStartLock.WaitAsync(0, _cts.Token)) return;
        _autoStartInProgress = true;
        CancellationToken watchdogToken = default;

        try
        {
            // Cancel any existing watchdog before starting a new auto-start cycle
            _watchdogCts?.Cancel();
            _watchdogCts?.Dispose();
            _watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            watchdogToken = _watchdogCts.Token;

            // Give MainWindowViewModel a moment to hand over the saved OpenRGB path so we
            // don't download a copy the user already pointed us at.
            await Task.WhenAny(_openRgbSettingsApplied.Task, Task.Delay(TimeSpan.FromSeconds(5), _cts.Token));
            _cts.Token.ThrowIfCancellationRequested();

            var progress = new Progress<string>(msg =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    ServerStatus = msg;
                }));

            // 4.1: a remote SDK endpoint is only connected to — never installed, launched or restarted from here.
            if (!EndpointIsLocal)
            {
                ConnectionStatus = $"AEDi: Connecting to the OpenRGB SDK server at {EndpointLabel}...";
                await ConnectRemoteAsync();
                return;
            }

            // 4.5: decide who owns SMBus lighting BEFORE OpenRGB scans the bus.
            await Task.Run(PrimeCoexistence);
            _coexistencePrimed = true;

            ConnectionStatus = "AEDi: Starting OpenRGB server...";
            bool serverOk = await _serverManager.EnsureRunningAsync(
                OpenRgbPort, progress, _cts.Token, allowInstall: () => AllowDownload(userInitiated));

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                IsServerRunning = serverOk;
                ServerStatus = _serverManager.Status;
                NotifyInstallStateChanged();
                OnPropertyChanged(nameof(StartServerButtonText));
            });

            if (!serverOk)
            {
                LastOpenRgbError = DescribeServerFailure();
                ConnectionStatus = "AEDi: OpenRGB not available — RGB effects run in preview mode only";
                return;
            }

            ConnectionStatus = "AEDi: Server running — connecting to RGB devices...";
            bool connectedWithoutDevices = false;
            // v4: wait up to 60 s for the SDK port before counting connect attempts — OpenRGB opens it only
            // after its hardware detection, which takes far longer than the old 18 s with PawnIO SMBus scans.
            for (int wait = 1; wait <= 40 && !IsEndpointReachable() && !_cts.Token.IsCancellationRequested; wait++)
            {
                ConnectionStatus = $"AEDi: OpenRGB is detecting hardware… ({wait * 1.5:F0} s)";
                await Task.Delay(1500, _cts.Token);
            }

            for (int attempt = 1; attempt <= 12 && !_cts.Token.IsCancellationRequested; attempt++)
            {
                if (!IsEndpointReachable())
                {
                    ConnectionStatus = $"AEDi: Waiting for server port... ({attempt}/12)";
                    await Task.Delay(1500, _cts.Token);
                    continue;
                }

                await ConnectAsync();
                if (IsConnected)
                {
                    await Task.Delay(1000, _cts.Token);
                    int count = await RefreshDevicesAsync();

                    if (count > 0)
                    {
                        ConnectionStatus = $"AEDi: Connected — {count} device(s) live";
                        break;
                    }
                    else if (_rgbService.LastDeviceQueryError is null)
                    {
                        connectedWithoutDevices = true;
                        ConnectionStatus = $"AEDi: Connected but no devices yet — scanning hardware... ({attempt}/12)";
                        IsConnected = false;
                    }
                }
                else
                {
                    ConnectionStatus = $"AEDi: Connection attempt {attempt}/12 — retrying...";
                }

                await Task.Delay(2000, _cts.Token);
            }

            if (!IsConnected)
            {
                if (_rgbService.LastDeviceQueryError is not null)
                {
                    ConnectionStatus = ProtocolErrorStatus;
                }
                else if (connectedWithoutDevices && _rgbService.IsConnected)
                {
                    // The SDK connection is fine — OpenRGB just doesn't see any hardware.
                    IsConnected = true;
                    ApplyNoDevicesStatus();
                }
                else
                {
                    ConnectionStatus = "AEDi: Could not connect — ensure OpenRGB SDK Server is enabled in Settings";
                    LastOpenRgbError =
                        $"Could not connect to the OpenRGB SDK server on {OpenRgbHost}:{OpenRgbPort} ({_rgbService.ServerVersion}).";
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Error("OpenRGB: auto-start failed", ex);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                ConnectionStatus = $"AEDi: Auto-start error: {ex.Message}";
                LastOpenRgbError = $"OpenRGB auto-start error: {ex.GetType().Name}: {ex.Message}";
            });
        }
        finally
        {
            _autoStartInProgress = false;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                OnPropertyChanged(nameof(ConnectionDotColor));
                OnPropertyChanged(nameof(ConnectionChipText));
            });
            _autoStartLock.Release();

            // Keep watching even after a failure so a later install/start is picked up.
            if (RgbEnabled && !watchdogToken.IsCancellationRequested && watchdogToken.CanBeCanceled)
                _ = ConnectionWatchdogAsync(watchdogToken);
        }
    }

    // True once a throttled (skipped) automatic download has been logged for the current window.
    private bool _throttleSkipLogged;

    /// <summary>Throttle gate for automatic downloads; user actions always pass (and reset the window).</summary>
    internal bool AllowDownload(bool userInitiated)
    {
        if (userInitiated)
        {
            _downloadThrottle.RecordAttempt();
            _throttleSkipLogged = false;
            return true;
        }

        bool allowed = _downloadThrottle.TryAcquire();
        if (allowed)
        {
            _throttleSkipLogged = false;
        }
        else if (!_throttleSkipLogged)
        {
            // The watchdog asks every 15 s — log the skip once per window, not every tick.
            _throttleSkipLogged = true;
            AppLog.Info($"OpenRGB: automatic download skipped (next allowed in {_downloadThrottle.Remaining:mm\\:ss})");
        }
        return allowed;
    }

    /// <summary>Separates the install error from the changing "automatic retry in N min" countdown.</summary>
    internal const string RetryCountdownMarker = " — automatic retry in ";

    /// <summary>Precise reason the server isn't available, for the banner.</summary>
    private string DescribeServerFailure()
    {
        if (!_serverManager.IsInstalled && _serverManager.LastInstallError is { } installError)
        {
            TimeSpan wait = _downloadThrottle.Remaining;
            return wait > TimeSpan.Zero
                ? $"{installError}{RetryCountdownMarker}{Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes))} min, or use Retry / Locate OpenRGB.exe… / Open download page."
                : installError;
        }
        return _serverManager.Status;
    }

    /// <summary>
    /// The part of a banner message that identifies the underlying problem — the retry
    /// countdown is stripped so the log only records real changes, not the ticking minutes.
    /// </summary>
    internal static string? OpenRgbErrorLogKey(string? message)
    {
        if (string.IsNullOrEmpty(message)) return null;
        int marker = message.IndexOf(RetryCountdownMarker, StringComparison.Ordinal);
        return marker >= 0 ? message.Substring(0, marker) : message;
    }

    /// <summary>
    /// Banner text after a device query on a live connection: the protocol-error message when
    /// controller data could not be parsed, the PawnIO hint when OpenRGB reports no devices,
    /// and null (clear the banner) when devices were found.
    /// </summary>
    internal static string? DeviceQueryBannerError(int deviceCount, string? queryError) =>
        queryError is not null ? $"{ProtocolErrorStatus} ({queryError})"
        : deviceCount == 0 ? NoDevicesStatus
        : null;

    private void ApplyNoDevicesStatus()
    {
        ConnectionStatus = NoDevicesStatus;
        LastOpenRgbError = DeviceQueryBannerError(0, null);
    }

    private void NotifyInstallStateChanged()
    {
        OnPropertyChanged(nameof(IsOpenRgbInstalled));
        OnPropertyChanged(nameof(ShowInstallButton));
        OnPropertyChanged(nameof(ShowOpenRgbBanner));
        OnPropertyChanged(nameof(OpenRgbBannerTitle));
    }

    private string? _lastLoggedOpenRgbError;

    partial void OnLastOpenRgbErrorChanged(string? value)
    {
        string? key = OpenRgbErrorLogKey(value);
        if (key is not null && key != _lastLoggedOpenRgbError)
            AppLog.Warn($"OpenRGB banner: {value}");
        _lastLoggedOpenRgbError = key;
    }

    /// <summary>
    /// Called by <see cref="MainWindowViewModel"/> once settings are loaded: applies the saved
    /// OpenRGB.exe path and provides the callback that persists a newly located path.
    /// </summary>
    public void ApplyOpenRgbSettings(string? savedPath, Action<string?> persistPath)
    {
        _persistOpenRgbPath = persistPath;
        if (!string.IsNullOrWhiteSpace(savedPath))
        {
            if (_serverManager.SetCustomPath(savedPath))
            {
                ServerStatus = _serverManager.Status;
                NotifyInstallStateChanged();
            }
            else
            {
                AppLog.Warn($"OpenRGB: saved path is no longer valid ({savedPath}) — falling back to auto-detect");
            }
        }
        _openRgbSettingsApplied.TrySetResult();
    }

    private async Task RetryOpenRgbAsync()
    {
        if (!RgbEnabled)
        {
            RgbEnabled = true; // OnRgbEnabledChanged starts the auto-start cycle
            return;
        }

        LastOpenRgbError = null;
        ConnectionStatus = "AEDi: Retrying OpenRGB...";
        await AutoStartOpenRgbAsync(userInitiated: true);
    }

    private async Task LocateOpenRgbAsync()
    {
        if (PickOpenRgbExecutable is null) return;

        string? path;
        try
        {
            path = await PickOpenRgbExecutable();
        }
        catch (Exception ex)
        {
            AppLog.Warn("OpenRGB: file picker failed", ex);
            LastOpenRgbError = $"Could not open the file picker: {ex.Message}";
            return;
        }
        if (string.IsNullOrWhiteSpace(path)) return;

        if (!_serverManager.SetCustomPath(path))
        {
            LastOpenRgbError = _serverManager.Status;
            return;
        }

        _persistOpenRgbPath?.Invoke(_serverManager.CustomPath);
        ServerStatus = _serverManager.Status;
        NotifyInstallStateChanged();

        // Restart with the chosen executable.
        DisconnectFromServer();
        _serverManager.StopServer();
        IsServerRunning = false;
        await RetryOpenRgbAsync();
    }

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open {url}", ex);
            ServerStatus = $"Could not open browser — visit {url}";
        }
    }

    /// <summary>
    /// Background loop that re-establishes the OpenRGB connection if it ever drops.
    /// Runs every 5 seconds while RGB is enabled. Properly cancelled when RGB is toggled off
    /// or a new auto-start cycle begins.
    /// </summary>
    private async Task ConnectionWatchdogAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(15000, token);
                if (!RgbEnabled || _autoStartInProgress) continue;

                // 4.2: another RGB app (SignalRGB, iCUE, …) can start at any time and silently take the
                // lighting back — keep the conflict banner current instead of only checking at connect.
                RefreshHardwareAdvisories();

                if (!_rgbService.IsConnected && IsEndpointReachable())
                {
                    // Properly dispose the old client BEFORE reconnecting —
                    // prevents socket leak and TIME_WAIT accumulation.
                    _rgbService.Disconnect();
                    ConnectionStatus = "AEDi: Reconnecting...";
                    await ConnectAsync();
                    if (IsConnected)
                        ConnectionStatus = $"AEDi: Reconnected — {Devices.Count} device(s)";
                }
                else if (!IsEndpointReachable() && !EndpointIsLocal)
                {
                    ConnectionStatus = $"AEDi: {EndpointLabel} is not reachable — retrying every 15 s";
                }
                else if (!IsEndpointReachable())
                {
                    bool ok = await _serverManager.EnsureRunningAsync(
                        OpenRgbPort, null, token, allowInstall: () => AllowDownload(userInitiated: false));
                    IsServerRunning = ok;
                    ServerStatus = _serverManager.Status;
                    NotifyInstallStateChanged();
                    OnPropertyChanged(nameof(StartServerButtonText));

                    if (!ok)
                    {
                        LastOpenRgbError = DescribeServerFailure();
                    }
                    else if (IsEndpointReachable())
                    {
                        ConnectionStatus = "AEDi: Server restarted — reconnecting...";
                        await ConnectAsync();
                    }
                }
                else if (_rgbService.IsConnected && Devices.Count > 0
                         && await _rgbService.GetDeviceCountAsync(token) is int n && n != Devices.Count)
                {
                    // Hot-plugged / late-detected devices (USB hubs, keyboards, a restarted OpenRGB).
                    await RefreshDevicesAsync();
                }
                else if (_rgbService.IsConnected && Devices.Count == 0)
                {
                    int count = await RefreshDevicesAsync();
                    if (count == 0 && _rgbService.LastDeviceQueryError is null)
                        ApplyNoDevicesStatus();
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                // Keep the watchdog alive, but leave a trace.
                AppLog.Warn("OpenRGB watchdog iteration failed", ex);
            }
        }
    }

    /// <summary>Toggle handler: when user flips RGB on/off, start or stop the engine + server.</summary>
    partial void OnRgbEnabledChanged(bool value)
    {
        if (value)
        {
            // Explicit user action — allowed to download even inside the throttle window.
            _ = AutoStartOpenRgbAsync(userInitiated: true);
        }
        else
        {
            _watchdogCts?.Cancel();
            _watchdogCts?.Dispose();
            _watchdogCts = null;
            DisconnectFromServer();
            _serverManager.StopServer();
            IsServerRunning = false;
            ServerStatus = "RGB disabled";
            ConnectionStatus = "AEDi: RGB disabled";
            OnPropertyChanged(nameof(StartServerButtonText));
        }
    }

    // ── Hardware data update (called by MainWindowViewModel) ──────────────────

    /// <summary>
    /// Called by <see cref="MainWindowViewModel"/> each time new hardware
    /// data is available.  Thread-safe (plain field writes).
    /// </summary>
    public void UpdateHardwareData(
        double? cpuTempC,
        double? gpuTempC,
        double? cpuLoadPct,
        double? pumpRpm        = null,
        bool    isLiquidCooled = false)
    {
        _cpuTempC   = cpuTempC;
        _gpuTempC   = gpuTempC;
        _cpuLoadPct = cpuLoadPct;
        _pumpRpm    = pumpRpm;
        _pumpLoadPct = pumpRpm is double rpm
            ? Math.Clamp(rpm / MaxPumpRpm * 100.0, 0, 100)
            : null;

        // Push the human-readable readout to the UI (effects use the raw fields above).
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            CpuTempDisplay = cpuTempC is double ct ? $"CPU {ct:F0}°C" : "CPU —";
            GpuTempDisplay = gpuTempC is double gt ? $"GPU {gt:F0}°C" : "GPU —";
            IsLiquidCooled = isLiquidCooled;
            PumpSpeedDisplay = isLiquidCooled
                ? (pumpRpm is double pr ? $"Pump {pr:F0} RPM" : "Pump — RPM")
                : "Air cooled";
        });

        ReevaluateAi();
    }

    // ── Timer tick (frame loop) ───────────────────────────────────────────────

    private void OnTimerTick(object? sender, ElapsedEventArgs e)
    {
        double elapsed = _stopwatch.Elapsed.TotalSeconds;

        // Use hardware-reactive data only when the toggle is on (AI scenes always see the sensors).
        bool reactive = HardwareReactiveEnabled || _aiOverride is not null;
        double? cpuTemp = reactive ? _cpuTempC : null;
        double? gpuTemp = reactive ? _gpuTempC : null;
        double? cpuLoad = reactive ? _cpuLoadPct : null;

        // v4: AEDi Smart Ambient / Thermal Guardian / Night dimming can override the user's effect.
        var frame = FrameParameters();

        RgbColor color = TickLook(elapsed, 0, Math.Max(1, _deviceCount), cpuTemp, gpuTemp, cpuLoad);

        // Update UI preview (Avalonia requires Dispatcher for property changes).
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            PreviewColor = color;
            PreviewHex   = color.ToHex();
        });

        // 4.3 Typing FX: while keystroke effects are alive, every frame (33 ms) goes to the hardware — rings and
        // beams need the full rate on USB/HID devices; SMBus RAM is rate-limited inside the service.
        _frameCounter++;
        if (TypingFxActive(elapsed))
        {
            if (RgbEnabled && _rgbService.IsConnected && _identifyingDevice < 0
                && Interlocked.CompareExchange(ref _frameInFlight, 1, 0) == 0)
            {
                _ = SendTypingFxFrameAsync(elapsed, color)
                    .ContinueWith(_ => Interlocked.Exchange(ref _frameInFlight, 0), TaskScheduler.Default);
            }
            return;
        }

        // Send to hardware every Nth frame to avoid overwhelming OpenRGB.
        // Gated on RgbEnabled — when user toggles off, frames stop reaching hardware.
        if (_frameCounter >= HardwareSendEveryNth)
        {
            _frameCounter = 0;
            // v4: one frame in flight at most. v3 queued a new frame task every 100 ms even when OpenRGB was
            // slow; they piled up on the service lock, starved the thread pool and lagged the whole app.
            if (RgbEnabled && _rgbService.IsConnected && Interlocked.CompareExchange(ref _frameInFlight, 1, 0) == 0)
            {
                // Fire-and-forget; errors are swallowed inside the service.
                // An active AEDi scene (e.g. the Thermal Guardian alert) paints every device the same way.
                var send = ZoneModeEnabled && HasZones && _aiOverride is null
                    ? SendZoneFrameToHardwareAsync(elapsed)
                    : SendFrameToHardwareAsync(elapsed, color);
                _ = send.ContinueWith(_ => Interlocked.Exchange(ref _frameInFlight, 0), TaskScheduler.Default);
            }
        }
    }

    private async Task SendFrameToHardwareAsync(double elapsed, RgbColor masterColor)
    {
        try
        {
            int identifying = _identifyingDevice;
            if (_deviceCount <= 1 && identifying < 0)
            {
                await _rgbService.SetAllDevicesColorAsync(masterColor, _cts.Token);
            }
            else
            {
                var frame = FrameParameters();
                bool reactive = HardwareReactiveEnabled || _aiOverride is not null;
                // Each device gets a phase-shifted colour for wave effects.
                for (int i = 0; i < _deviceCount; i++)
                {
                    if (i == identifying) continue; // "Identify" is flashing this one

                    RgbColor deviceColor = TickLook(elapsed, i, _deviceCount,
                        reactive ? _cpuTempC : null, reactive ? _gpuTempC : null, reactive ? _cpuLoadPct : null);

                    await _rgbService.SetDeviceColorAsync(i, deviceColor, _cts.Token);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { LogFrameFailure(ex); /* connection may have dropped; the watchdog reconnects */ }
    }

    /// <summary>
    /// Per-zone frame: each zone computes its own colour (from its own effect + reactive
    /// source) and every device receives a single update painting all its zones at once.
    /// </summary>
    private async Task SendZoneFrameToHardwareAsync(double elapsed)
    {
        try
        {
            var zones = _zoneSendList;            // atomic snapshot — safe off the UI thread
            if (zones.Length == 0) return;

            double? cpuTemp  = HardwareReactiveEnabled ? _cpuTempC    : null;
            double? gpuTemp  = HardwareReactiveEnabled ? _gpuTempC    : null;
            double? cpuLoad  = HardwareReactiveEnabled ? _cpuLoadPct  : null;
            double? pumpLoad = HardwareReactiveEnabled ? _pumpLoadPct : null;

            // Group zones by device so each device gets one consolidated update.
            var byDevice = new Dictionary<int, List<ZoneEffectViewModel>>();
            foreach (var z in zones)
            {
                if (!byDevice.TryGetValue(z.DeviceIndex, out var list))
                    byDevice[z.DeviceIndex] = list = new List<ZoneEffectViewModel>();
                list.Add(z);
            }

            var look = FrameParameters();
            foreach (var (deviceIndex, deviceZones) in byDevice)
            {
                deviceZones.Sort((x, y) => x.ZoneIndex.CompareTo(y.ZoneIndex));
                int maxZone = deviceZones[^1].ZoneIndex;

                var colors = new RgbColor[maxZone + 1];
                var rendered = new List<(int LedCount, RgbColor A, RgbColor B, ZoneRender Render)>(deviceZones.Count);
                foreach (var z in deviceZones)
                {
                    var c = z.Compute(
                        elapsed, look.Speed, look.Brightness,
                        cpuTemp, gpuTemp, cpuLoad, pumpLoad,
                        deviceZones.Count);
                    colors[z.ZoneIndex] = c;
                    z.LastComputed = c;
                    var render = z.AppliedRender;
                    rendered.Add((z.LedCount, c, z.AppliedSecondary.Scale(look.Brightness * render.Brightness), render));
                }

                // 4.5 segments: any zone that is split, patterned or switched off needs the per-LED update.
                var leds = BuildDeviceLeds(rendered, elapsed * look.Speed);
                if (leds is not null)
                    await _rgbService.SetDeviceColorsAsync(deviceIndex, leds, _cts.Token);
                else
                    await _rgbService.SetDeviceZoneColorsAsync(deviceIndex, colors, _cts.Token);
            }

            // Reflect each zone's colour into its preview swatch.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                foreach (var z in zones) z.PreviewColor = z.LastComputed;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { LogFrameFailure(ex); /* connection may have dropped; the watchdog reconnects */ }
    }

    // ── Commands ──────────────────────────────────────────────────────────────

    private bool _autoDeepScanDone;
    private int _followingLateDevices;

    /// <summary>How long after connecting FANZi keeps checking for devices OpenRGB detects late.</summary>
    internal static readonly TimeSpan LateDeviceWindow = TimeSpan.FromSeconds(60);

    private async Task FollowLateDevicesAsync(CancellationToken token)
    {
        if (Interlocked.Exchange(ref _followingLateDevices, 1) == 1) return;
        try
        {
            var until = DateTime.UtcNow + LateDeviceWindow;
            int stable = 0;
            while (DateTime.UtcNow < until && !token.IsCancellationRequested && _rgbService.IsConnected)
            {
                await Task.Delay(2500, token);
                int? count = await _rgbService.GetDeviceCountAsync(token);
                if (count is null) return;              // service cannot tell — nothing to follow
                // A per-LED device that still reports 0 LEDs (OpenRGB sized its zones late) gets no colour:
                // re-read the layout until every device has its LEDs.
                bool emptyDevice = Devices.Any(d => !d.IsMirror && d.LedCount == 0 && d.Category == RgbDeviceCategory.Ram);
                if (count.Value != Devices.Count || emptyDevice)
                {
                    stable = 0;
                    int got = await RefreshDevicesAsync();
                    AppLog.Info($"RGB: OpenRGB detected more hardware — now {got} device(s)");
                    try { await _rgbService.SetAllDevicesColorAsync(PrimaryColor, token); } catch { }
                }
                else if (count.Value > 0 && ++stable >= 6)
                {
                    // Unchanged for ~15 s: detection finished. One last full re-read picks up late zone sizes.
                    await RefreshDevicesAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppLog.Warn("RGB: late-device follow failed", ex); }
        finally { Interlocked.Exchange(ref _followingLateDevices, 0); }
    }

    private async Task ConnectAsync()
    {
        if (IsConnecting) return;
        IsConnecting     = true;
        ConnectionStatus = $"Connecting to {OpenRgbHost}:{OpenRgbPort}…";

        bool ok = await _rgbService.TryConnectAsync(
            OpenRgbHost, OpenRgbPort, _cts.Token);

        if (ok)
        {
            IsConnected      = true;
            ConnectionStatus = $"Connected — {_rgbService.ServerVersion}";
            await RefreshDevicesAsync();
            // 4.2: OpenRGB opens its SDK port before detection finishes and keeps adding devices (RAM, GPU,
            // USB) for up to ~30 s. v4.1 kept the first, partial list forever, so on many PCs some or all
            // devices never received colours. Follow the count until it settles.
            _ = FollowLateDevicesAsync(_cts.Token);
            // 4.2: run the hardware scan once per session so detection results are there without a click.
            if (!_autoDeepScanDone && OperatingSystem.IsWindows())
            {
                _autoDeepScanDone = true;
                _ = DeepScanCommand.ExecuteAsync(null);
            }
        }
        else
        {
            IsConnected      = false;
            ConnectionStatus = _rgbService.ServerVersion; // contains the error message
        }

        IsConnecting = false;
    }

    private void DisconnectFromServer()
    {
        _rgbService.Disconnect();
        IsConnected      = false;
        ConnectionStatus = "Disconnected";
        Devices.Clear();
        _deviceCount     = 1;
        DeviceSummary    = "No devices detected";
    }

    /// <summary>Re-reads the device list; returns the number of devices OpenRGB reported.</summary>
    private async Task<int> RefreshDevicesAsync()
    {
        var list = await _rgbService.GetDevicesAsync(_cts.Token);

        // An OpenRGB 1.0 server without legacy_workaround drops FANZi's mode changes (single-colour
        // devices such as GPUs never change). Restart it once with FANZi's config and re-read.
        if (_rgbService.ModeChangesRejected && await RestartServerForCompatibilityAsync())
            list = await _rgbService.GetDevicesAsync(_cts.Token);

        RefreshHardwareAdvisories();
        string? queryError = _rgbService.LastDeviceQueryError;
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (queryError is not null)
            {
                // GetAllControllerData could not be parsed — almost always a protocol mismatch.
                IsConnected = false;
                ConnectionStatus = ProtocolErrorStatus;
                LastOpenRgbError = DeviceQueryBannerError(list.Count, queryError);
            }
            else if (list.Count > 0)
            {
                LastOpenRgbError = DeviceQueryBannerError(list.Count, null); // null — clears the banner
            }

            // v4: in-place sync — watchdog refreshes no longer flash the device list.
            SyncDevices(list);
            RefreshRamStatus();
            _deviceCount  = Math.Max(1, Devices.Count);
            DeviceSummary = Devices.Count == 0
                ? "No RGB devices found in OpenRGB"
                : $"{Devices.Count} device{(Devices.Count == 1 ? "" : "s")} connected";

            // Rebuild per-zone controls only when the layout actually changes, so user
            // edits survive the periodic watchdog refreshes.
            var sig = string.Join("|", list.Select(d => $"{d.DeviceIndex}:{d.Name}:{string.Join(",", d.Zones.Select(z => z.LedCount))}"));
            if (sig != _zoneSignature)
            {
                _zoneSignature = sig;
                ZoneControls.Clear();
                foreach (var d in list)
                    foreach (var z in d.Zones)
                    {
                        var zone = new ZoneEffectViewModel(z, d.Name);
                        AttachZone(zone); // 4.5: saved segments / pattern / colours + Apply mode
                        ZoneControls.Add(zone);
                    }

                _zoneSendList = ZoneControls.ToArray();
                HasZones = _zoneSendList.Length > 0;
            }
        });
        return list.Count;
    }

    private void ApplyTheme(RgbThemePreset? preset)
    {
        if (preset is null) return;
        ActiveTheme      = preset;
        SelectedEffect   = preset.Effect;
        SpeedMultiplier  = preset.SpeedMultiplier;
        Brightness       = preset.Brightness;
        PrimaryColor     = preset.PrimaryColor;
        SecondaryColor   = preset.SecondaryColor;
        SyncPrimarySliders();
        SyncSecondarySliders();
    }

    [RelayCommand]
    private void ApplyStudioScene(string? scene)
    {
        if (string.IsNullOrWhiteSpace(scene)) return;
        switch (scene)
        {
            case "IonityCyan":
                SelectedEffect = RgbEffectType.Pulse;
                PrimaryColor = new RgbColor(56, 189, 248);
                SecondaryColor = new RgbColor(37, 99, 235);
                Brightness = 1.0;
                SpeedMultiplier = 1.1;
                break;
            case "CyberViolet":
                SelectedEffect = RgbEffectType.ColorWave;
                PrimaryColor = new RgbColor(139, 92, 246);
                SecondaryColor = new RgbColor(236, 72, 153);
                Brightness = 1.0;
                SpeedMultiplier = 1.3;
                break;
            case "HyperRainbow":
                SelectedEffect = RgbEffectType.Rainbow;
                Brightness = 1.0;
                SpeedMultiplier = 1.4;
                break;
            case "ThermalSync":
                SelectedEffect = RgbEffectType.TemperatureReactive;
                Brightness = 1.0;
                SpeedMultiplier = 1.0;
                break;
            case "StealthOff":
                SelectedEffect = RgbEffectType.Static;
                PrimaryColor = new RgbColor(0, 0, 0);
                SecondaryColor = new RgbColor(0, 0, 0);
                Brightness = 0.0;
                break;
        }
        SyncPrimarySliders();
        SyncSecondarySliders();
        AiLightingStatus = $"Studio Scene active: {scene} — pushed live to all connected RGB devices.";
    }

    // ── Slider ↔ colour sync ──────────────────────────────────────────────────

    private bool _updatingPrimary;
    private bool _updatingSecondary;

    /// <summary>Called when any primary RGB slider changes.</summary>
    public void OnPrimarySliderChanged()
    {
        if (_updatingPrimary) return;
        _updatingPrimary = true;
        PrimaryColor     = new RgbColor((byte)PrimaryR, (byte)PrimaryG, (byte)PrimaryB);
        PrimaryHex       = PrimaryColor.ToHex();
        _updatingPrimary = false;
    }

    /// <summary>Called when the primary hex text box loses focus.</summary>
    public void HandlePrimaryHexInput(string hex)
    {
        if (_updatingPrimary) return;
        if (RgbColor.TryParseHex(hex, out var c))
        {
            if (c != PrimaryColor) TakeManualControl();
            _updatingPrimary = true;
            PrimaryColor     = c;
            PrimaryR         = c.R;
            PrimaryG         = c.G;
            PrimaryB         = c.B;
            _updatingPrimary = false;
        }
    }

    /// <summary>Called when any secondary RGB slider changes.</summary>
    public void OnSecondarySliderChanged()
    {
        if (_updatingSecondary) return;
        _updatingSecondary = true;
        SecondaryColor     = new RgbColor((byte)SecondaryR, (byte)SecondaryG, (byte)SecondaryB);
        SecondaryHex       = SecondaryColor.ToHex();
        _updatingSecondary = false;
    }

    /// <summary>Called when the secondary hex text box loses focus.</summary>
    public void HandleSecondaryHexInput(string hex)
    {
        if (_updatingSecondary) return;
        if (RgbColor.TryParseHex(hex, out var c))
        {
            _updatingSecondary = true;
            SecondaryColor     = c;
            SecondaryR         = c.R;
            SecondaryG         = c.G;
            SecondaryB         = c.B;
            _updatingSecondary = false;
        }
    }

    private void SyncPrimarySliders()
    {
        _updatingPrimary = true;
        PrimaryR         = PrimaryColor.R;
        PrimaryG         = PrimaryColor.G;
        PrimaryB         = PrimaryColor.B;
        PrimaryHex       = PrimaryColor.ToHex();
        _updatingPrimary = false;
    }

    private void SyncSecondarySliders()
    {
        _updatingSecondary = true;
        SecondaryR         = SecondaryColor.R;
        SecondaryG         = SecondaryColor.G;
        SecondaryB         = SecondaryColor.B;
        SecondaryHex       = SecondaryColor.ToHex();
        _updatingSecondary = false;
    }

    // ── Server management commands ────────────────────────────────────────────

    private async Task StartServerAsync()
    {
        if (IsStartingServer || IsServerRunning) return;
        IsStartingServer = true;
        OnPropertyChanged(nameof(StartServerButtonText));

        bool ok = await _serverManager.StartServerAsync(OpenRgbPort, _cts.Token);
        IsServerRunning = ok;
        ServerStatus = _serverManager.Status;
        IsStartingServer = false;
        OnPropertyChanged(nameof(StartServerButtonText));

        if (ok && !IsConnected)
        {
            await Task.Delay(500, _cts.Token);
            await ConnectAsync();
        }
    }

    private void StopServer()
    {
        _serverManager.StopServer();
        IsServerRunning = false;
        ServerStatus = _serverManager.Status;
        OnPropertyChanged(nameof(StartServerButtonText));
    }

    private async Task RescanDevicesAsync()
    {
        if (!_rgbService.IsConnected)
        {
            ServerStatus = "Not connected — flip RGB toggle ON first";
            return;
        }
        ServerStatus = "Rescanning OpenRGB devices...";
        int count = await RefreshDevicesAsync();
        ServerStatus = $"Rescan complete — {count} device(s) detected";
        if (count == 0 && _rgbService.LastDeviceQueryError is null)
            ApplyNoDevicesStatus();
    }

    private async Task RestartServerAsync()
    {
        ServerStatus = "Restarting OpenRGB server...";
        LastOpenRgbError = null;
        DisconnectFromServer();
        // v4: stop *every* OpenRGB instance (zombies from an older FANZi included), relaunch FANZi's own
        // server and wait for its SDK port — OpenRGB only opens it after device detection.
        bool ok = await RestartServerForCompatibilityAsync(force: true);
        if (!ok) await AutoStartOpenRgbAsync(userInitiated: true);
        else if (_watchdogCts is null || _watchdogCts.IsCancellationRequested)
        {
            _watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            _ = ConnectionWatchdogAsync(_watchdogCts.Token);
        }
    }

    private async Task InstallOpenRgbAsync()
    {
        if (IsInstallingOpenRgb) return;
        IsInstallingOpenRgb = true;
        InstallProgress = "Starting download...";
        ServerStatus = "Installing OpenRGB...";

        var progress = new Progress<string>(msg =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => InstallProgress = msg);
        });

        _downloadThrottle.RecordAttempt();
        bool ok = await _serverManager.InstallOpenRgbAsync(progress, _cts.Token);

        IsInstallingOpenRgb = false;
        ServerStatus = _serverManager.Status;
        NotifyInstallStateChanged();
        InstallProgress = ok ? "Installed! Ready to start." : "Install failed.";

        if (ok)
        {
            LastOpenRgbError = null;
            await Task.Delay(500, _cts.Token);
            await StartServerAsync();
            if (!IsServerRunning)
                LastOpenRgbError = _serverManager.Status;
        }
        else
        {
            LastOpenRgbError = _serverManager.LastInstallError ?? _serverManager.Status;
        }
    }

    // ── IDisposable ─────────���────────────────────────���────────────────────────

    // ── Test RGB (cycles colours to verify hardware output) ──────────────────

    private async Task TestRgbAsync()
    {
        if (!_rgbService.IsConnected)
        {
            ConnectionStatus = "AEDi: Cannot test — not connected to OpenRGB";
            return;
        }

        ConnectionStatus = "AEDi: Testing RGB — cycling colours on all devices...";
        RgbColor[] testColors = [RgbColor.Red, RgbColor.Green, RgbColor.Blue, RgbColor.White, RgbColor.Black];

        foreach (var color in testColors)
        {
            try
            {
                await _rgbService.SetAllDevicesColorAsync(color, _cts.Token);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    PreviewColor = color;
                    PreviewHex = color.ToHex();
                });
                await Task.Delay(600, _cts.Token);
            }
            catch (OperationCanceledException) { return; }
            catch { break; }
        }

        ConnectionStatus = $"AEDi: RGB test complete — {Devices.Count} device(s)";
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
        DisposeTypingFx();
        _watchdogCts?.Cancel();
        _watchdogCts?.Dispose();
        _cts.Cancel();
        _cts.Dispose();
        _autoStartLock.Dispose();
        _serverManager.Dispose();
        _rgbService.Dispose();
    }
}
