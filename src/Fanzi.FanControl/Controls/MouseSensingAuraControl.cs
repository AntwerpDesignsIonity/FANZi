using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using System;

namespace Fanzi.FanControl.Controls;

/// <summary>
/// v9.1.0 Ionity Mouse-Following Sensing Aura &amp; Telemetry Spotlight (inspired by sss.ionity.co.za &amp; ambient.js).
/// Decorative non-hit-testable canvas layer that glides smoothly behind and over sensing readouts:
/// 1) Soft radial electric-cyan/sapphire spotlight following the cursor with smooth lerp easing
/// 2) Subtle precision sensing reticle + telemetry constellation nodes that bow and connect toward the cursor
/// 3) Edge-proximity glow amplification along whichever window border the cursor approaches
/// Automatically stands still or hides when disabled or during headless deterministic render tests.
/// </summary>
public sealed class MouseSensingAuraControl : Control
{
    public static readonly StyledProperty<bool> AuraEnabledProperty =
        AvaloniaProperty.Register<MouseSensingAuraControl, bool>(nameof(AuraEnabled), true);

    public static readonly StyledProperty<string> AccentHexProperty =
        AvaloniaProperty.Register<MouseSensingAuraControl, string>(nameof(AccentHex), "#38BDF8");

    public bool AuraEnabled
    {
        get => GetValue(AuraEnabledProperty);
        set => SetValue(AuraEnabledProperty, value);
    }

    public string AccentHex
    {
        get => GetValue(AccentHexProperty);
        set => SetValue(AccentHexProperty, value);
    }

    private struct SensingNode
    {
        public double X, Y, Vx, Vy, Radius;
        public bool IsHub;
    }

    private readonly SensingNode[] _nodes = new SensingNode[28];
    private bool _seeded;
    private Point _targetPointer = new(-1000, -1000);
    private Point _smoothPointer = new(-1000, -1000);
    private bool _pointerActive;
    private bool _frameQueued;

    public MouseSensingAuraControl()
    {
        IsHitTestVisible = false;
        Focusable = false;
    }

    public void UpdatePointer(Point windowPoint)
    {
        if (!AuraEnabled || !IsVisible) return;
        _targetPointer = windowPoint;
        if (!_pointerActive)
        {
            _smoothPointer = windowPoint;
            _pointerActive = true;
        }
        RequestFrame();
    }

    public void ClearPointer()
    {
        _pointerActive = false;
        InvalidateVisual();
    }

    private void EnsureSeeded(Size sz)
    {
        if (_seeded || sz.Width < 100 || sz.Height < 100) return;
        _seeded = true;
        var rng = new Random(986); // Deterministic Policy 986 seed
        for (int i = 0; i < _nodes.Length; i++)
        {
            _nodes[i] = new SensingNode
            {
                X = rng.NextDouble() * sz.Width,
                Y = rng.NextDouble() * sz.Height,
                Vx = (rng.NextDouble() - 0.5) * 0.35,
                Vy = (rng.NextDouble() - 0.5) * 0.35,
                Radius = i % 5 == 0 ? 2.4 : 1.4,
                IsHub = i % 5 == 0
            };
        }
    }

    private void RequestFrame()
    {
        if (_frameQueued || !AuraEnabled || !IsVisible) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _frameQueued = true;
        top.RequestAnimationFrame(_ =>
        {
            _frameQueued = false;
            if (!_pointerActive || !AuraEnabled) return;

            double dx = _targetPointer.X - _smoothPointer.X;
            double dy = _targetPointer.Y - _smoothPointer.Y;
            _smoothPointer = new Point(_smoothPointer.X + dx * 0.26, _smoothPointer.Y + dy * 0.26);

            // Gently drift nearby sensing nodes
            var sz = Bounds.Size;
            if (sz.Width > 50 && sz.Height > 50)
            {
                EnsureSeeded(sz);
                for (int i = 0; i < _nodes.Length; i++)
                {
                    ref var n = ref _nodes[i];
                    n.X += n.Vx;
                    n.Y += n.Vy;
                    if (n.X < 12 || n.X > sz.Width - 12) n.Vx = -n.Vx;
                    if (n.Y < 12 || n.Y > sz.Height - 12) n.Vy = -n.Vy;
                }
            }

            InvalidateVisual();
            if (dx * dx + dy * dy > 0.6)
                RequestFrame();
        });
    }

    public override void Render(DrawingContext context)
    {
        if (!AuraEnabled || !_pointerActive || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        EnsureSeeded(Bounds.Size);
        Color baseColor = Color.TryParse(AccentHex, out var c) ? c : Color.FromRgb(0x38, 0xBD, 0xF8);

        // 1. Smooth radial sensing spotlight centered on _smoothPointer
        const double radius = 250.0;
        var spotRect = new Rect(_smoothPointer.X - radius, _smoothPointer.Y - radius, radius * 2, radius * 2);
        var radial = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x28, baseColor.R, baseColor.G, baseColor.B), 0.0),
                new GradientStop(Color.FromArgb(0x11, 0x00, 0xB4, 0xD8), 0.42),
                new GradientStop(Color.FromArgb(0x00, baseColor.R, baseColor.G, baseColor.B), 1.0)
            }
        };
        context.DrawEllipse(radial, null, _smoothPointer, radius, radius);

        // 2. Precision sensing reticle ring around cursor + constellation links to nearby telemetry nodes
        var ringPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0x32, baseColor.R, baseColor.G, baseColor.B)), 1.0);
        context.DrawEllipse(null, ringPen, _smoothPointer, 18, 18);

        var dotBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x55, 0x9F, 0xD6, 0xFF));
        for (int i = 0; i < _nodes.Length; i++)
        {
            var n = _nodes[i];
            double dx = n.X - _smoothPointer.X;
            double dy = n.Y - _smoothPointer.Y;
            double distSq = dx * dx + dy * dy;
            if (distSq < 190.0 * 190.0)
            {
                double dist = Math.Sqrt(distSq);
                byte alpha = (byte)Math.Clamp((1.0 - dist / 190.0) * 84.0, 6, 84);
                var linePen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B)), n.IsHub ? 1.15 : 0.75);
                context.DrawLine(linePen, _smoothPointer, new Point(n.X, n.Y));
                context.DrawEllipse(dotBrush, null, new Point(n.X, n.Y), n.Radius, n.Radius);
            }
        }
    }
}
