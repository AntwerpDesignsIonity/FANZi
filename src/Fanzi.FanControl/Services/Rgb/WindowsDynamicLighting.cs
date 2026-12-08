using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Fanzi.FanControl.Models;

namespace Fanzi.FanControl.Services.Rgb;

/// <summary>One device Windows Dynamic Lighting knows about.</summary>
public sealed record DynamicLightingDevice(string RegistryName, string VidPid, bool Enabled)
{
    /// <summary>Windows' own virtual lighting device (HID_DEVICE_SYSTEM_VHF) — not real hardware.</summary>
    public bool IsVirtual => VidPid.Length == 0;
}

/// <summary>What Windows Dynamic Lighting is doing right now.</summary>
public sealed record DynamicLightingState(
    bool Present,
    bool GlobalEnabled,
    IReadOnlyList<DynamicLightingDevice> Devices,
    RgbColor? Color,
    bool UsesAccentColor)
{
    public static readonly DynamicLightingState None = new(false, false, Array.Empty<DynamicLightingDevice>(), null, false);

    /// <summary>Real devices Windows is lighting now (Dynamic Lighting on for them and globally).</summary>
    public IReadOnlyList<DynamicLightingDevice> ActiveDevices =>
        GlobalEnabled ? Devices.Where(d => d.Enabled && !d.IsVirtual).ToArray() : Array.Empty<DynamicLightingDevice>();
}

/// <summary>
/// 4.7 Windows Dynamic Lighting (Windows 11 23H2+, HID LampArray). Windows lights compatible keyboards, mice and hubs
/// itself; when it is on for a device that OpenRGB also drives, the two overwrite each other. FANZi reads the user's
/// Dynamic Lighting settings (HKCU\Software\Microsoft\Lighting — global and per device), shows which devices Windows
/// owns, can hand them to FANZi (per-device "Use Dynamic Lighting" off) and back, and can follow Windows' lighting
/// colour on the devices it lights itself. FANZi does not drive LampArray devices through the Windows API.
/// </summary>
public static class WindowsDynamicLighting
{
    internal const string RootKey = @"Software\Microsoft\Lighting";
    private static readonly Regex VidPidRegex = new(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>"HID#VID_0416&amp;PID_5020&amp;MI_01#…" → "0416:5020"; "" for Windows' virtual device. Pure.</summary>
    public static string VidPidOf(string registryName)
    {
        var m = VidPidRegex.Match(registryName ?? "");
        return m.Success ? $"{m.Groups[1].Value.ToUpperInvariant()}:{m.Groups[2].Value.ToUpperInvariant()}" : "";
    }

    /// <summary>Dynamic Lighting colours are stored as 0xAARRGGBB. Pure.</summary>
    public static RgbColor FromArgb(uint value) => new((byte)(value >> 16), (byte)(value >> 8), (byte)value);

    /// <summary>The Windows accent colour (DWM AccentColor) is stored as 0xAABBGGRR. Pure.</summary>
    public static RgbColor FromAbgr(uint value) => new((byte)value, (byte)(value >> 8), (byte)(value >> 16));

    /// <summary>True when an OpenRGB device location (HID path) is one of the devices Windows lights. Pure.</summary>
    public static bool SharesDevice(string? openRgbLocation, IEnumerable<DynamicLightingDevice> devices)
    {
        string vp = VidPidOf(openRgbLocation ?? "");
        return vp.Length > 0 && devices.Any(d => string.Equals(d.VidPid, vp, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Reads the current state. Never throws; <see cref="DynamicLightingState.None"/> off Windows or when absent.</summary>
    public static DynamicLightingState Read()
    {
        if (!OperatingSystem.IsWindows()) return DynamicLightingState.None;
        try
        {
            using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RootKey);
            if (root is null) return DynamicLightingState.None;

            bool global = Convert.ToInt32(root.GetValue("AmbientLightingEnabled", 0)) != 0;
            bool accent = Convert.ToInt32(root.GetValue("UseSystemAccentColor", 0)) != 0;
            RgbColor? color = null;
            if (accent)
            {
                using var dwm = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                if (dwm?.GetValue("AccentColor") is int a) color = FromAbgr(unchecked((uint)a));
            }
            else if (root.GetValue("Color") is int c)
            {
                color = FromArgb(unchecked((uint)c));
            }

            var devices = new List<DynamicLightingDevice>();
            using var devKey = root.OpenSubKey("Devices");
            if (devKey is not null)
                foreach (string name in devKey.GetSubKeyNames())
                {
                    using var d = devKey.OpenSubKey(name);
                    bool enabled = Convert.ToInt32(d?.GetValue("AmbientLightingEnabled", 0) ?? 0) != 0;
                    devices.Add(new DynamicLightingDevice(name, VidPidOf(name), enabled));
                }
            return new DynamicLightingState(true, global, devices, color, accent);
        }
        catch (Exception ex)
        {
            AppLog.Info("Dynamic Lighting: could not read settings — " + ex.Message);
            return DynamicLightingState.None;
        }
    }

    /// <summary>
    /// Switches "Use Dynamic Lighting on this device" for the given devices (per-user setting, same as Settings →
    /// Personalisation → Dynamic Lighting → device). Returns how many were changed. Never throws.
    /// </summary>
    public static int SetDevicesEnabled(IEnumerable<string> registryNames, bool enabled)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        int changed = 0;
        try
        {
            using var devKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RootKey + @"\Devices", writable: true);
            if (devKey is null) return 0;
            foreach (string name in registryNames)
            {
                using var d = devKey.OpenSubKey(name, writable: true);
                if (d is null) continue;
                d.SetValue("AmbientLightingEnabled", enabled ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
                changed++;
            }
            AppLog.Info($"Dynamic Lighting: {(enabled ? "gave back" : "took over")} {changed} device(s).");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Dynamic Lighting: changing device settings failed", ex);
        }
        return changed;
    }
}
