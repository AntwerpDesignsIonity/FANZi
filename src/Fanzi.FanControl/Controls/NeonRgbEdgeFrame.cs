using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using System;
using System.Collections.Generic;

namespace Fanzi.FanControl.Controls;

/// <summary>
/// v6.1.1 Continuously moving / chasing thin neon RGB perimeter edge frame around the entire window.
/// Uses the same ultra-low-overhead 4-edge dirty-rect architecture as <see cref="ThermalFrame"/>:
/// only the thin top/right/bottom/left perimeter strips redraw (50 FPS cap via RequestAnimationFrame),
/// automatically pauses when minimized or when Reduce Motion is enabled, and never blocks clicks.
/// </summary>
public sealed class NeonRgbEdgeFrame : Control
{
    public static readonly StyledProperty<bool> IsAnimatedProperty =
        AvaloniaProperty.Register<NeonRgbEdgeFrame, bool>(nameof(IsAnimated), true);

    public static readonly StyledProperty<double> FrameRadiusProperty =
        AvaloniaProperty.Register<NeonRgbEdgeFrame, double>(nameof(FrameRadius), 6);

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<NeonRgbEdgeFrame, double>(nameof(StrokeThickness), 1.65);

    public static readonly StyledProperty<double> GlowIntensityProperty =
        AvaloniaProperty.Register<NeonRgbEdgeFrame, double>(nameof(GlowIntensity), 0.72);

    public static readonly StyledProperty<double> LapsPerSecondProperty =
        AvaloniaProperty.Register<NeonRgbEdgeFrame, double>(nameof(LapsPerSecond), 0.09);

    public static readonly StyledProperty<string> ColorModeProperty =
        AvaloniaProperty.Register<NeonRgbEdgeFrame, string>(nameof(ColorMode), "LightBlue");

    public static readonly StyledProperty<string> CustomAccentHexProperty =
        AvaloniaProperty.Register<NeonRgbEdgeFrame, string>(nameof(CustomAccentHex), "#38BDF8");

    public const double GlowWidth = 22.0;
    public const double MaxFps = 50.0;
    private const double SampleSpacing = 10.0;

    public bool IsAnimated { get => GetValue(IsAnimatedProperty); set => SetValue(IsAnimatedProperty, value); }
    public double FrameRadius { get => GetValue(FrameRadiusProperty); set => SetValue(FrameRadiusProperty, value); }
    public double StrokeThickness { get => GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public double GlowIntensity { get => GetValue(GlowIntensityProperty); set => SetValue(GlowIntensityProperty, value); }
    public double LapsPerSecond { get => GetValue(LapsPerSecondProperty); set => SetValue(LapsPerSecondProperty, value); }
    public string ColorMode { get => GetValue(ColorModeProperty); set => SetValue(ColorModeProperty, value); }
    public string CustomAccentHex { get => GetValue(CustomAccentHexProperty); set => SetValue(CustomAccentHexProperty, value); }

    private static readonly Color[] Spectrum =
    {
        Color.FromRgb(0x00, 0xF5, 0xFF), // Neon Cyan
        Color.FromRgb(0x3B, 0x82, 0xF6), // Electric Sapphire
        Color.FromRgb(0xA8, 0x55, 0xF7), // Cyber Violet
        Color.FromRgb(0xFF, 0x2E, 0x93), // Neon Magenta
        Color.FromRgb(0x00, 0xFF, 0xA3), // Cyber Mint
    };

    private readonly Edge[] _edges;
    private Size _size;
    private double _radius, _thickness, _perimeter, _arcLength;
    private readonly double[] _lineLength = new double[4];
    private readonly double[] _lineStart = new double[4];
    private readonly double[] _arcStart = new double[4];
    private readonly Matrix[] _lineTransform = new Matrix[4];
    private readonly Geometry?[,] _arcGeometry = new Geometry?[4, 3];
    private readonly IBrush?[,] _lineBrush = new IBrush?[4, 3];
    private readonly IPen?[,] _arcPen = new IPen?[4, 3];

    private double _phase;
    private bool _frameRequested;
    private TimeSpan? _lastTick;
    private TimeSpan _sinceDraw;
    private Window? _window;

    public NeonRgbEdgeFrame()
    {
        IsHitTestVisible = false;
        Focusable = false;
        _edges = new Edge[4];
        for (int i = 0; i < 4; i++)
        {
            _edges[i] = new Edge(this);
            VisualChildren.Add(_edges[i]);
        }
    }

    internal double Phase => _phase;
    internal bool IsRunning => _frameRequested && ShouldAnimate;

    internal void Advance(double seconds)
    {
        double speed = Math.Clamp(LapsPerSecond, 0.0, 2.0);
        _phase = Frac(_phase + Math.Max(0, seconds) * speed);
        BuildFrame();
        foreach (var e in _edges) e.InvalidateVisual();
    }

    /// <summary>Samples the smoothly rotating RGB perimeter spectrum + twin bright comet highlights at normalized position [0..1).</summary>
    internal static Color SampleSpectrum(double normalizedPos, double phase)
    {
        double u = Frac(normalizedPos - phase);
        double scaled = u * Spectrum.Length;
        int i0 = (int)Math.Floor(scaled) % Spectrum.Length;
        int i1 = (i0 + 1) % Spectrum.Length;
        double t = scaled - Math.Floor(scaled);
        Color baseCol = Lerp(Spectrum[i0], Spectrum[i1], t);

        // Two opposing bright white-tinted comet crests riding the clockwise wave
        double d1 = CircularDist(normalizedPos, Frac(phase));
        double d2 = CircularDist(normalizedPos, Frac(phase + 0.5));
        double crest = Math.Max(CometFalloff(d1), CometFalloff(d2));
        if (crest > 0.001)
            baseCol = Lerp(baseCol, Colors.White, crest * 0.38);

        return baseCol;
    }

    /// <summary>
    /// v9.0: Samples the perimeter border tracer in the user's chosen mode:
    /// - "LightBlue": signature Ionity Light Blue (#38BDF8 → #7DD3FC → #E0F2FE) luminous tracer gliding on a deep sapphire rail
    /// - "CustomColor": any user-chosen RGB hex tracer gliding around a soft 35%-intensity tinted rail
    /// - "NeonRGB" (default fallback): full multi-hue rainbow spectrum + twin comets
    /// </summary>
    internal static Color SampleModeColor(double normalizedPos, double phase, string? mode, string? customHex)
    {
        string m = (mode ?? "NeonRGB").Trim();
        if (string.Equals(m, "LightBlue", StringComparison.OrdinalIgnoreCase))
        {
            Color rail = Color.FromRgb(0x16, 0x3D, 0x72);
            Color sky = Color.FromRgb(0x38, 0xBD, 0xF8);
            Color ice = Color.FromRgb(0xE0, 0xF2, 0xFE);
            double wave = 0.5 + 0.5 * Math.Cos(2.0 * Math.PI * Frac(normalizedPos - phase));
            Color col = Lerp(rail, sky, 0.35 + 0.65 * Math.Pow(wave, 2.2));
            double d1 = CircularDist(normalizedPos, Frac(phase));
            double d2 = CircularDist(normalizedPos, Frac(phase + 0.5));
            double crest = Math.Max(CometFalloffWide(d1), CometFalloffWide(d2) * 0.8);
            return crest > 0.001 ? Lerp(col, ice, crest * 0.78) : col;
        }

        if (string.Equals(m, "CustomColor", StringComparison.OrdinalIgnoreCase))
        {
            Color target = Color.TryParse(customHex ?? "#38BDF8", out var parsed) ? parsed : Color.FromRgb(0x38, 0xBD, 0xF8);
            Color dimRail = Color.FromRgb((byte)(target.R * 0.28), (byte)(target.G * 0.28), (byte)(target.B * 0.34));
            double wave = 0.5 + 0.5 * Math.Cos(2.0 * Math.PI * Frac(normalizedPos - phase));
            Color col = Lerp(dimRail, target, 0.32 + 0.68 * Math.Pow(wave, 2.0));
            double d1 = CircularDist(normalizedPos, Frac(phase));
            double d2 = CircularDist(normalizedPos, Frac(phase + 0.5));
            double crest = Math.Max(CometFalloffWide(d1), CometFalloffWide(d2) * 0.8);
            return crest > 0.001 ? Lerp(col, Colors.White, crest * 0.52) : col;
        }

        return SampleSpectrum(normalizedPos, phase);
    }

    private static double CometFalloffWide(double dist)
    {
        const double width = 0.085;
        if (dist >= width) return 0;
        double k = 1.0 - dist / width;
        return k * k;
    }

    private static double Frac(double x) => x - Math.Floor(x);

    private static double CircularDist(double a, double b)
    {
        double d = Math.Abs(Frac(a) - Frac(b));
        return d > 0.5 ? 1.0 - d : d;
    }

    private static double CometFalloff(double dist)
    {
        const double width = 0.045;
        if (dist >= width) return 0;
        double k = 1.0 - dist / width;
        return k * k;
    }

    private static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var e in _edges) e.Measure(availableSize);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _size = finalSize;
        double w = finalSize.Width, h = finalSize.Height;
        _thickness = Math.Max(0.75, StrokeThickness);
        _radius = Math.Clamp(FrameRadius, 0, Math.Min(w, h) / 2);
        double band = Math.Max(0, Math.Min(Math.Max(_radius, _thickness + GlowWidth) + 1, Math.Min(w, h) / 2));

        _edges[0].Arrange(new Rect(0, 0, w, band));
        _edges[1].Arrange(new Rect(Math.Max(0, w - band), band, band, Math.Max(0, h - 2 * band)));
        _edges[2].Arrange(new Rect(0, Math.Max(0, h - band), w, band));
        _edges[3].Arrange(new Rect(0, band, band, Math.Max(0, h - 2 * band)));

        BuildGeometry();
        BuildFrame();
        RequestTick();
        return finalSize;
    }

    private void BuildGeometry()
    {
        double w = _size.Width, h = _size.Height, r = _radius, t = _thickness;
        _lineLength[0] = _lineLength[2] = Math.Max(0, w - 2 * r);
        _lineLength[1] = _lineLength[3] = Math.Max(0, h - 2 * r);
        bool arcs = r > t + 0.5;
        _arcLength = arcs ? Math.PI / 2 * (r - t / 2) : 0;

        double s = 0;
        for (int i = 0; i < 4; i++)
        {
            _lineStart[i] = s;
            s += _lineLength[i];
            _arcStart[i] = s;
            s += _arcLength;
        }
        _perimeter = s;

        _lineTransform[0] = Matrix.CreateTranslation(r, 0);
        _lineTransform[1] = Matrix.CreateRotation(Math.PI / 2) * Matrix.CreateTranslation(w, r);
        _lineTransform[2] = Matrix.CreateRotation(Math.PI) * Matrix.CreateTranslation(w - r, h);
        _lineTransform[3] = Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(0, h - r);

        var centres = new[] { new Point(w - r, r), new Point(w - r, h - r), new Point(r, h - r), new Point(r, r) };
        double[] widths = { t, t + 3, t + GlowWidth };
        for (int c = 0; c < 4; c++)
        {
            for (int k = 0; k < 3; k++)
            {
                double radius = r - widths[k] / 2;
                _arcGeometry[c, k] = arcs && radius > 0.5 ? QuarterArc(centres[c], radius, -90 + 90 * c) : null;
            }
        }
    }

    private static Geometry QuarterArc(Point centre, double radius, double startDeg)
    {
        double a0 = startDeg * Math.PI / 180, a1 = (startDeg + 90) * Math.PI / 180;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(centre.X + radius * Math.Cos(a0), centre.Y + radius * Math.Sin(a0)), false);
            ctx.ArcTo(new Point(centre.X + radius * Math.Cos(a1), centre.Y + radius * Math.Sin(a1)),
                new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            ctx.EndFigure(false);
        }
        return geometry;
    }

    private void BuildFrame()
    {
        if (_perimeter <= 0) return;
        double glow = Math.Clamp(GlowIntensity, 0.0, 1.0);
        var stops = new List<ImmutableGradientStop>(128);

        for (int i = 0; i < 4; i++)
        {
            double len = _lineLength[i];
            if (len <= 0)
            {
                _lineBrush[i, 0] = _lineBrush[i, 1] = _lineBrush[i, 2] = null;
                continue;
            }

            stops.Clear();
            int n = Math.Max(2, (int)Math.Ceiling(len / SampleSpacing) + 1);
            for (int k = 0; k < n; k++)
            {
                double off = (double)k / (n - 1);
                double pos = Frac((_lineStart[i] + off * len) / _perimeter);
                stops.Add(new ImmutableGradientStop(off, SampleModeColor(pos, _phase, ColorMode, CustomAccentHex)));
            }

            var array = stops.ToArray();
            var start = new RelativePoint(0, 0.5, RelativeUnit.Relative);
            var end = new RelativePoint(1, 0.5, RelativeUnit.Relative);
            _lineBrush[i, 0] = new ImmutableLinearGradientBrush(array, 0.96, startPoint: start, endPoint: end);
            _lineBrush[i, 1] = new ImmutableLinearGradientBrush(array, 0.46 * glow, startPoint: start, endPoint: end);
            // shoutitnow.live / WISP inward blooming aura along the perimeter
            _lineBrush[i, 2] = new ImmutableLinearGradientBrush(array, 0.24 * glow, startPoint: start, endPoint: end);
        }

        double[] widths = { _thickness, _thickness + 4.5, _thickness + GlowWidth };
        double[] opacity = { 0.96, 0.44 * glow, 0.22 * glow };
        for (int c = 0; c < 4; c++)
        {
            var col = SampleModeColor(Frac((_arcStart[c] + _arcLength / 2) / _perimeter), _phase, ColorMode, CustomAccentHex);
            for (int k = 0; k < 3; k++)
                _arcPen[c, k] = _arcGeometry[c, k] is null ? null
                    : new ImmutablePen(new ImmutableSolidColorBrush(col, opacity[k]), widths[k]);
        }
    }

    private void RenderEdge(DrawingContext context, Rect edgeBounds)
    {
        if (_perimeter <= 0 || edgeBounds.Width <= 0 || edgeBounds.Height <= 0) return;
        using (context.PushClip(new Rect(edgeBounds.Size)))
        using (context.PushTransform(Matrix.CreateTranslation(-edgeBounds.X, -edgeBounds.Y)))
        {
            for (int i = 0; i < 4; i++)
            {
                if (_lineBrush[i, 0] is null) continue;
                using (context.PushTransform(_lineTransform[i]))
                {
                    double len = _lineLength[i];
                    context.DrawRectangle(_lineBrush[i, 2], null, new Rect(0, 0, len, _thickness + GlowWidth));
                    context.DrawRectangle(_lineBrush[i, 1], null, new Rect(0, 0, len, _thickness + 3));
                    context.DrawRectangle(_lineBrush[i, 0], null, new Rect(0, 0, len, _thickness));
                }
            }
            for (int c = 0; c < 4; c++)
            {
                for (int k = 2; k >= 0; k--)
                {
                    if (_arcGeometry[c, k] is { } g && _arcPen[c, k] is { } pen)
                        context.DrawGeometry(null, pen, g);
                }
            }
        }
    }

    private bool ShouldAnimate =>
        IsAnimated && IsVisible && LapsPerSecond > 0.001
        && _size.Width > 0 && _size.Height > 0
        && TopLevel.GetTopLevel(this) is { } top && top.IsVisible
        && _window?.WindowState != WindowState.Minimized;

    private void RequestTick()
    {
        if (_frameRequested || !ShouldAnimate) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _frameRequested = true;
        top.RequestAnimationFrame(OnAnimationFrame);
    }

    private void OnAnimationFrame(TimeSpan now)
    {
        _frameRequested = false;
        if (!ShouldAnimate)
        {
            _lastTick = null;
            return;
        }
        if (_lastTick is { } last)
        {
            var dt = now - last;
            if (dt < TimeSpan.Zero) dt = TimeSpan.Zero;
            _sinceDraw += dt;
        }
        _lastTick = now;

        if (_sinceDraw.TotalSeconds >= 1.0 / MaxFps)
        {
            Advance(Math.Min(_sinceDraw.TotalSeconds, 0.25));
            _sinceDraw = TimeSpan.Zero;
        }
        RequestTick();
    }

    private void Refresh()
    {
        if (ShouldAnimate) RequestTick();
        else
        {
            _lastTick = null;
            _sinceDraw = TimeSpan.Zero;
            BuildFrame();
            foreach (var e in _edges) e.InvalidateVisual();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsAnimatedProperty || change.Property == IsVisibleProperty
            || change.Property == GlowIntensityProperty || change.Property == LapsPerSecondProperty
            || change.Property == ColorModeProperty || change.Property == CustomAccentHexProperty)
        {
            Refresh();
        }
        else if (change.Property == FrameRadiusProperty || change.Property == StrokeThicknessProperty)
        {
            InvalidateArrange();
            foreach (var e in _edges) e.InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.PropertyChanged += OnWindowPropertyChanged;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null) _window.PropertyChanged -= OnWindowPropertyChanged;
        _window = null;
        _lastTick = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty)
        {
            _lastTick = null;
            _sinceDraw = TimeSpan.Zero;
            Refresh();
        }
    }

    private sealed class Edge : Control
    {
        private readonly NeonRgbEdgeFrame _owner;
        public Edge(NeonRgbEdgeFrame owner)
        {
            _owner = owner;
            IsHitTestVisible = false;
            ClipToBounds = true;
        }
        public override void Render(DrawingContext context) => _owner.RenderEdge(context, Bounds);
    }
}
