using System;
using System.Collections.Generic;

namespace Fanzi.FanControl.Services.Rgb;

/// <summary>4.7: who lights one device.</summary>
public enum RgbDeviceOwner
{
    /// <summary>FANZi drives it (default).</summary>
    Fanzi,
    /// <summary>FANZi never writes it — its own app (Synapse, iCUE, G HUB, Windows Dynamic Lighting …) keeps it.</summary>
    Vendor,
    /// <summary>FANZi keeps it dark.</summary>
    Off,
}

/// <summary>
/// 4.7 per-device owner. The choice is stored per device key (name + vendor + location) so it survives restarts and
/// OpenRGB re-numbering. The RGB services consult <see cref="Resolve"/> right before every write: a Vendor device gets no
/// mode switch and no frames, an Off device gets black.
/// </summary>
public sealed class RgbDeviceOwnership
{
    private readonly object _lock = new();
    private Dictionary<string, RgbDeviceOwner> _owners = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Stable key for a device: name, vendor and bus location.</summary>
    public static string Key(string? name, string? vendor, string? location)
        => $"{(name ?? "").Trim()}|{(vendor ?? "").Trim()}|{NormaliseLocation(location)}";

    /// <summary>
    /// HID paths carry a per-boot instance suffix ("…#8&amp;2ef87a24&amp;0&amp;0000#{…}"); the VID/PID/interface part is stable.
    /// </summary>
    internal static string NormaliseLocation(string? location)
    {
        string l = (location ?? "").Trim();
        int vid = l.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
        if (vid >= 0)
        {
            int end = l.IndexOf('#', vid);
            return "USB:" + (end > vid ? l[vid..end] : l[vid..]).ToUpperInvariant();
        }
        return l;
    }

    public void Set(IReadOnlyDictionary<string, string>? stored)
    {
        var map = new Dictionary<string, RgbDeviceOwner>(StringComparer.OrdinalIgnoreCase);
        if (stored is not null)
            foreach (var (k, v) in stored)
            {
                var owner = Parse(v);
                if (owner != RgbDeviceOwner.Fanzi) map[k] = owner;
            }
        lock (_lock) _owners = map;
    }

    public RgbDeviceOwner Resolve(string key)
    {
        lock (_lock) return _owners.TryGetValue(key, out var o) ? o : RgbDeviceOwner.Fanzi;
    }

    public RgbDeviceOwner Resolve(string? name, string? vendor, string? location) => Resolve(Key(name, vendor, location));

    public static RgbDeviceOwner Parse(string? text) => text switch
    {
        "Vendor" => RgbDeviceOwner.Vendor,
        "Off" => RgbDeviceOwner.Off,
        _ => RgbDeviceOwner.Fanzi,
    };

    /// <summary>FANZi → its own app → off → FANZi.</summary>
    public static RgbDeviceOwner Next(RgbDeviceOwner owner) => owner switch
    {
        RgbDeviceOwner.Fanzi => RgbDeviceOwner.Vendor,
        RgbDeviceOwner.Vendor => RgbDeviceOwner.Off,
        _ => RgbDeviceOwner.Fanzi,
    };

    public static string Label(RgbDeviceOwner owner) => owner switch
    {
        RgbDeviceOwner.Vendor => "Its own app",
        RgbDeviceOwner.Off => "Off",
        _ => "FANZi",
    };
}
