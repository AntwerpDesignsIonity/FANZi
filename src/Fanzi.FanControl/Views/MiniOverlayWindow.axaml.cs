using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.ViewModels;
using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.Versioning;

namespace Fanzi.FanControl.Views;

/// <summary>
/// Floating always-on-top mini overlay (v9.0 Overlay Studio + Floating Ball Form). Sizes itself to its content,
/// collapses into a circular glowing Ball Form (click to expand, drag to move), includes an inline Settings drawer,
/// and remembers its clamped screen position.
/// </summary>
[SupportedOSPlatform("windows")]
public partial class MiniOverlayWindow : Window
{
    private static readonly TimeSpan PositionSaveDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RgbSyncInterval = TimeSpan.FromMilliseconds(66);

    public static Thickness ShadowMargin { get; } = new(10);
    public const double CardWidth = 280;
    public const double BallSize = 82;
    public const double ExpandedHeight = 360;

    private static readonly Color SurfaceColor = Color.FromRgb(0x0A, 0x12, 0x20);

    private readonly DispatcherTimer _positionSaveTimer;
    private MainWindowViewModel? _vm;
    private RgbControlViewModel? _rgb;
    private bool _positionRestored;
    private bool _suppressPositionSave;
    private DateTime _lastRgbSync = DateTime.MinValue;

    // Smart Drag vs Single-Click Expand state for Floating Ball Form
    private bool _ballPointerDown;
    private bool _ballDragging;
    private PixelPoint _ballPressScreen;
    private PixelPoint _ballStartWindowPos;

    public MiniOverlayWindow()
    {
        InitializeComponent();

        _positionSaveTimer = new DispatcherTimer { Interval = PositionSaveDelay };
        _positionSaveTimer.Tick += OnPositionSaveTimerTick;

        DragRoot.PointerPressed += OnDragRootPointerPressed;
        BallRoot.PointerPressed += OnBallRootPointerPressed;
        BallRoot.PointerMoved += OnBallRootPointerMoved;
        BallRoot.PointerReleased += OnBallRootPointerReleased;

        PositionChanged += OnPositionChanged;
        DataContextChanged += OnDataContextChanged;
        Opened += OnOpened;
        Closed += OnClosed;
    }

    private void OnDragRootPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual v &&
            (v.FindAncestorOfType<Button>() is not null ||
             v.FindAncestorOfType<ToggleButton>() is not null ||
             v.FindAncestorOfType<Slider>() is not null ||
             v.FindAncestorOfType<ComboBox>() is not null))
        {
            return;
        }
        BeginMoveDrag(e);
    }

    private void OnBallRootPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _ballPointerDown = true;
            _ballDragging = false;
            _ballPressScreen = this.PointToScreen(e.GetPosition(this));
            _ballStartWindowPos = Position;
            e.Pointer.Capture(BallRoot);
            e.Handled = true;
        }
    }

    private void OnBallRootPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_ballPointerDown) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _ballPointerDown = false;
            _ballDragging = false;
            return;
        }
        var curScreen = this.PointToScreen(e.GetPosition(this));
        int dx = curScreen.X - _ballPressScreen.X;
        int dy = curScreen.Y - _ballPressScreen.Y;
        if (!_ballDragging && (dx * dx + dy * dy) > 25)
            _ballDragging = true;

        if (_ballDragging)
            Position = new PixelPoint(_ballStartWindowPos.X + dx, _ballStartWindowPos.Y + dy);
    }

    private void OnBallRootPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured == BallRoot)
            e.Pointer.Capture(null);

        bool wasClick = _ballPointerDown && !_ballDragging && e.InitialPressMouseButton == MouseButton.Left;
        bool wasDrag = _ballDragging;
        _ballPointerDown = false;
        _ballDragging = false;

        if (wasClick && _vm is not null)
        {
            _vm.OverlayBallMode = false;
            e.Handled = true;
        }
        else if (wasDrag)
        {
            KeepOnScreen();
            SavePosition();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
    }

    private void OnHideClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null) _vm.HideMiniOverlay();
        else Hide();
    }

    // ── View model wiring ─────────────────────────────────────────────────────

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        Unhook();

        _vm = DataContext as MainWindowViewModel;
        if (_vm is null) return;

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.OverlayLayoutChanged += OnOverlayLayoutChanged;
        _vm.OverlaySnapRequested += OnSnapRequested;
        _rgb = _vm.RgbControl;
        if (_rgb is not null) _rgb.PropertyChanged += OnRgbPropertyChanged;

        ApplyTransparency();
        ApplyScale();
        ApplyAccent();
        UpdateHealthPill();
        RestorePosition();
    }

    private void Unhook()
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.OverlayLayoutChanged -= OnOverlayLayoutChanged;
            _vm.OverlaySnapRequested -= OnSnapRequested;
        }
        if (_rgb is not null) _rgb.PropertyChanged -= OnRgbPropertyChanged;
        _vm = null;
        _rgb = null;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.OverlayTransparent):
            case nameof(MainWindowViewModel.OverlayOpacity):
                ApplyTransparency();
                break;
            case nameof(MainWindowViewModel.HealthScoreValue):
                UpdateHealthPill();
                break;
            case nameof(MainWindowViewModel.OverlayScale):
                ApplyScale();
                break;
            case nameof(MainWindowViewModel.OverlayAccent):
                ApplyAccent();
                break;
            case nameof(MainWindowViewModel.OverlayBallMode):
                Dispatcher.UIThread.Post(KeepOnScreen, DispatcherPriority.Loaded);
                break;
        }
    }

    private void OnRgbPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(RgbControlViewModel.PreviewColor) || _vm is null || !IsVisible) return;
        if (!OverlayAccent.ByName(_vm.OverlayAccent).IsRgbSync) return;

        var now = DateTime.UtcNow;
        if (now - _lastRgbSync < RgbSyncInterval) return;
        _lastRgbSync = now;
        Dispatcher.UIThread.Post(ApplyAccent, DispatcherPriority.Background);
    }

    private void OnOverlayLayoutChanged(object? sender, EventArgs e)
        => Dispatcher.UIThread.Post(KeepOnScreen, DispatcherPriority.Loaded);

    private void OnOpened(object? sender, EventArgs e)
    {
        _positionRestored = false;
        RestorePosition();
        Dispatcher.UIThread.Post(() => { _positionRestored = false; RestorePosition(); }, DispatcherPriority.Loaded);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_positionSaveTimer.IsEnabled)
        {
            _positionSaveTimer.Stop();
            SavePosition();
        }
        _positionSaveTimer.Tick -= OnPositionSaveTimerTick;
        Unhook();
    }

    public void BringIntoView()
    {
        if (_vm?.OverlayTopmost == true)
        {
            Topmost = false;
            Topmost = true;
        }
        Dispatcher.UIThread.Post(KeepOnScreen, DispatcherPriority.Loaded);
    }

    // ── Look ──────────────────────────────────────────────────────────────────

    private void ApplyTransparency()
    {
        if (_vm is null) return;

        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };

        var brush = _vm.OverlayTransparent
            ? new SolidColorBrush(TemperatureColorScale.WithAlpha(SurfaceColor, Math.Clamp(_vm.OverlayOpacity, 0.1, 1.0)))
            : new SolidColorBrush(SurfaceColor);
        DragRoot.Background = brush;
        BallRoot.Background = brush;
    }

    private void ApplyScale()
    {
        if (_vm is null) return;
        double s = Math.Clamp(_vm.OverlayScale, MainWindowViewModel.OverlayScaleMin, MainWindowViewModel.OverlayScaleMax);
        ScaleHost.LayoutTransform = new ScaleTransform(s, s);
        Dispatcher.UIThread.Post(KeepOnScreen, DispatcherPriority.Loaded);
    }

    private void ApplyAccent()
    {
        if (_vm is null) return;
        var accent = OverlayAccent.ByName(_vm.OverlayAccent);

        Color start = Color.Parse(accent.Start);
        Color end = Color.Parse(accent.End);
        Color glow = Color.Parse(accent.Glow);
        if (accent.IsRgbSync && _rgb is not null)
        {
            var live = _rgb.PreviewColor;
            start = Color.FromRgb(live.R, live.G, live.B);
            end = Color.FromRgb((byte)(255 - live.R / 2), (byte)(255 - live.G / 2), (byte)(255 - live.B / 2));
            glow = TemperatureColorScale.WithAlpha(start, 0.45);
        }

        var gradient = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(start, 0), new GradientStop(end, 1) },
        };
        DragRoot.BorderBrush = gradient;
        BallRoot.BorderBrush = gradient;
        OverlayTitle.Foreground = gradient;
        BallBrandText.Foreground = gradient;

        var shadows = new BoxShadows(
            new BoxShadow { Blur = 10, Color = glow },
            new[] { new BoxShadow { OffsetY = 1, Color = Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF), IsInset = true } });
        DragRoot.BoxShadow = shadows;
        BallRoot.BoxShadow = shadows;
    }

    private void UpdateHealthPill()
    {
        if (_vm is null) return;

        var color = TemperatureColorScale.ForHealth(_vm.HealthScoreValue);
        HealthPill.Background = new SolidColorBrush(TemperatureColorScale.WithAlpha(color, 0.16));
        HealthPill.BorderBrush = new SolidColorBrush(TemperatureColorScale.WithAlpha(color, 0.6));
        HealthText.Foreground = new SolidColorBrush(color);
    }

    // ── Position persistence ──────────────────────────────────────────────────

    private Size CurrentLogicalSize()
    {
        if (Content is Control root)
        {
            root.Measure(Size.Infinity);
            if (root.DesiredSize.Width > 1 && root.DesiredSize.Height > 1) return root.DesiredSize;
        }
        if (Bounds.Width > 1 && Bounds.Height > 1) return Bounds.Size;
        return new Size(CardWidth + ShadowMargin.Left + ShadowMargin.Right, 240);
    }

    private void RestorePosition()
    {
        if (_vm is null || _positionRestored) return;

        try
        {
            var screens = Screens;
            var primary = screens?.Primary ?? screens?.All.FirstOrDefault();
            if (screens is null || primary is null) return;

            var screenAreas = screens.All.Select(s => (s.WorkingArea, s.Scaling)).ToList();

            _suppressPositionSave = true;
            Position = OverlayPlacement.Resolve(_vm.OverlayX, _vm.OverlayY, CurrentLogicalSize(),
                screenAreas, primary.WorkingArea, primary.Scaling);
            _positionRestored = IsVisible;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Restoring the overlay position failed", ex);
        }
        finally
        {
            _suppressPositionSave = false;
        }
    }

    private void KeepOnScreen()
    {
        try
        {
            var screens = Screens;
            if (screens is null || !IsVisible) return;
            var screen = screens.ScreenFromWindow(this) ?? screens.Primary ?? screens.All.FirstOrDefault();
            if (screen is null) return;

            var size = PixelSize.FromSize(CurrentLogicalSize(), screen.Scaling);
            var clamped = OverlayPlacement.ClampInto(Position, size, screen.WorkingArea);
            if (clamped != Position) Position = clamped;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Keeping the overlay on screen failed", ex);
        }
    }

    private void OnSnapRequested(object? sender, string corner)
    {
        try
        {
            var screens = Screens;
            var screen = screens?.ScreenFromWindow(this) ?? screens?.Primary;
            if (screen is null) return;

            var area = screen.WorkingArea;
            var size = PixelSize.FromSize(CurrentLogicalSize(), screen.Scaling);
            int m = OverlayPlacement.DefaultMargin;
            int left = area.X + m, right = area.Right - size.Width - m;
            int top = area.Y + m, bottom = area.Bottom - size.Height - m;
            var target = corner switch
            {
                "TopLeft" => new PixelPoint(left, top),
                "BottomLeft" => new PixelPoint(left, bottom),
                "BottomRight" => new PixelPoint(right, bottom),
                _ => new PixelPoint(right, top),
            };
            Position = OverlayPlacement.ClampInto(target, size, area);
            SavePosition();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Snapping the overlay failed", ex);
        }
    }

    private void OnPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (_suppressPositionSave || _vm is null || !IsVisible) return;
        _positionSaveTimer.Stop();
        _positionSaveTimer.Start();
    }

    private void OnPositionSaveTimerTick(object? sender, EventArgs e)
    {
        _positionSaveTimer.Stop();
        SavePosition();
    }

    private void SavePosition()
    {
        try
        {
            _vm?.SaveOverlayPosition(Position.X, Position.Y);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Saving the overlay position failed", ex);
        }
    }
}
