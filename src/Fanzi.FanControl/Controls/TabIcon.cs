using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Fanzi.FanControl.Controls;

/// <summary>
/// Attached vector icon metadata for <see cref="TabItem"/> headers. Keeps <see cref="HeaderedContentControl.Header"/>
/// as a plain string (preserving automation names and header lookups) while <c>FanziTheme.axaml</c> renders the
/// crisp icon neatly beside the tab title.
/// </summary>
public static class TabIcon
{
    public static readonly AttachedProperty<Geometry?> GeometryProperty =
        AvaloniaProperty.RegisterAttached<TabItem, Geometry?>("Geometry", typeof(TabIcon));

    public static readonly AttachedProperty<IBrush?> TintProperty =
        AvaloniaProperty.RegisterAttached<TabItem, IBrush?>("Tint", typeof(TabIcon));

    public static readonly AttachedProperty<IImage?> ImageProperty =
        AvaloniaProperty.RegisterAttached<TabItem, IImage?>("Image", typeof(TabIcon));

    public static Geometry? GetGeometry(AvaloniaObject element) => element.GetValue(GeometryProperty);
    public static void SetGeometry(AvaloniaObject element, Geometry? value) => element.SetValue(GeometryProperty, value);

    public static IBrush? GetTint(AvaloniaObject element) => element.GetValue(TintProperty);
    public static void SetTint(AvaloniaObject element, IBrush? value) => element.SetValue(TintProperty, value);

    public static IImage? GetImage(AvaloniaObject element) => element.GetValue(ImageProperty);
    public static void SetImage(AvaloniaObject element, IImage? value) => element.SetValue(ImageProperty, value);
}
