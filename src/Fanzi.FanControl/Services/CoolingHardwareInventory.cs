using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

/// <summary>How FANZi can work with a liquid cooler / pump controller.</summary>
public enum CoolerSupport
{
    /// <summary>FANZi reads it and (when unlocked) can set pump / fan speed — LibreHardwareMonitor has a driver.</summary>
    Driven,
    /// <summary>Plugged into a motherboard header: FANZi sees it as a board channel (pump protection applies).</summary>
    BoardHeader,
    /// <summary>Detected, but FANZi has no driver — its own app must stay installed to run the pump curve.</summary>
    VendorAppNeeded,
}

public sealed record CoolerEntry(string Name, string Maker, string VidPid, CoolerSupport Support, string Note);

/// <summary>
/// 4.7: which AIO / pump controllers are in the PC and whether FANZi can drive them. USB coolers with a
/// LibreHardwareMonitor driver (NZXT Kraken X3 / Z3 / 2023 / Elite, Aqua Computer D5 Next / Octo / Quadro / High Flow
/// Next / Aquastream, Heatmaster, MSI MEG CoreLiquid) are read and protected by FANZi. Others (Corsair iCUE H-series and
/// Commander, Lian Li Galahad, Thermaltake, DeepCool, ASUS ROG Ryujin, Arctic) run their pump from their own firmware
/// and app; FANZi never sends them commands and says so.
/// </summary>
public static class CoolingHardwareInventory
{
    private static readonly Regex VidPidRegex = new(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Exact VID:PID entries for USB AIO pump / LCD controllers whose HID name is generic ("HID-compliant device").</summary>
    internal static readonly IReadOnlyDictionary<string, (string Name, string Maker, bool Driven)> KnownCoolerVidPids =
        new Dictionary<string, (string, string, bool)>(StringComparer.OrdinalIgnoreCase)
        {
            ["0416:5020"] = ("USB AIO / Pump Controller (Nuvoton)", "AIO / Nuvoton", false),
            ["0416:5021"] = ("USB AIO / Pump Controller (Nuvoton)", "AIO / Nuvoton", false),
            ["0416:5302"] = ("Thermalright Frozen AIO Controller", "Thermalright", false),
            ["048D:8910"] = ("Gigabyte AORUS Waterforce AIO", "Gigabyte", false),
            ["1462:7D42"] = ("MSI CoreLiquid AIO", "MSI", true),
            ["0B05:1988"] = ("ASUS ROG Ryujin AIO", "ASUS", false),
        };

    /// <summary>USB vendor IDs of liquid-cooler makers, with whether FANZi has a driver for the vendor's coolers.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Maker, bool Driven)> CoolerVendors =
        new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase)
        {
            ["1E71"] = ("NZXT", true),
            ["0C70"] = ("Aqua Computer", true),
            ["1B1C"] = ("Corsair", false),
            ["0CF2"] = ("Lian Li", false),
            ["264A"] = ("Thermaltake", false),
            ["3633"] = ("DeepCool", false),
            ["34D3"] = ("DeepCool", false),
            ["2516"] = ("Cooler Master", false),
            ["1D50"] = ("Arctic / open hardware", false),
        };

    /// <summary>Names that mark a USB device as a cooler / pump controller rather than a keyboard or mouse.</summary>
    private static readonly Regex CoolerName = new(
        @"kraken|hydro|h1\d\di|h\d{2,3}i|capellix|elite\s*lcd|icue\s*link|commander|galahad|ryujin|ryuo|floe|toughliquid|lt\d{3}|ls\d{3}|assassin|liquid|\baio\b|cooler|pump|d5\s*next|octo|quadro|high\s*flow|aquastream|aquaero|coreliquid",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Classifies USB devices (PnP name + device id) plus the cooler names LibreHardwareMonitor opened. Pure — unit-tested.
    /// </summary>
    public static IReadOnlyList<CoolerEntry> Classify(
        IEnumerable<(string Name, string DeviceId)> usbDevices,
        IEnumerable<string> lhmCoolerNames,
        IEnumerable<string> boardPumpChannels)
    {
        var lhm = lhmCoolerNames.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        var result = new List<CoolerEntry>();

        foreach (string name in lhm.Distinct(StringComparer.OrdinalIgnoreCase))
            result.Add(new CoolerEntry(name, MakerFromName(name), "", CoolerSupport.Driven,
                "Read by FANZi; pump speed is protected (read-only unless you unlock it on the Fans tab)."));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, id) in usbDevices)
        {
            var m = VidPidRegex.Match(id ?? "");
            if (!m.Success) continue;
            string vid = m.Groups[1].Value.ToUpperInvariant(), pid = m.Groups[2].Value.ToUpperInvariant();
            string vp = $"{vid}:{pid}";
            if (KnownCoolerVidPids.TryGetValue(vp, out var knownVp))
            {
                if (!seen.Add(vp)) continue;
                result.Add(knownVp.Driven
                    ? new CoolerEntry(knownVp.Name, knownVp.Maker, vp, CoolerSupport.Driven,
                        "Detected via USB HID — if its pump is wired to a motherboard header (e.g. Fan #2 / CPU_OPT), mark that header as Pump below.")
                    : new CoolerEntry(knownVp.Name, knownVp.Maker, vp, CoolerSupport.VendorAppNeeded,
                        $"USB AIO controller detected ({vp}). If the pump tachometer is plugged into a motherboard header (e.g. Fan #2), set its Role to Pump below to protect it."));
                continue;
            }
            if (!CoolerVendors.TryGetValue(vid, out var vendor)) continue;
            // Corsair / Cooler Master also make keyboards and mice: only names that look like a cooler count.
            if (!CoolerName.IsMatch(name ?? "") && vid is not ("1E71" or "0C70")) continue;
            if (!seen.Add(vp)) continue;
            // Already listed through LibreHardwareMonitor under its own name.
            if (vendor.Driven && lhm.Any(n => n.Contains(vendor.Maker, StringComparison.OrdinalIgnoreCase) || MakerFromName(n) == vendor.Maker)) continue;

            result.Add(vendor.Driven
                ? new CoolerEntry(Clean(name, vendor.Maker), vendor.Maker, vp, CoolerSupport.Driven,
                    "Supported model family, but not opened yet — run FANZi as Administrator, then Rescan.")
                : new CoolerEntry(Clean(name, vendor.Maker), vendor.Maker, vp, CoolerSupport.VendorAppNeeded,
                    $"No FANZi driver: keep {VendorApp(vendor.Maker)} installed so the pump follows its curve. FANZi never sends it commands."));
        }

        foreach (string ch in boardPumpChannels.Distinct(StringComparer.OrdinalIgnoreCase))
            result.Add(new CoolerEntry(ch, "Motherboard", "", CoolerSupport.BoardHeader,
                "Pump on a motherboard header — follows the BIOS curve; read-only in FANZi unless you unlock it."));

        return result;
    }

    internal static string MakerFromName(string name) =>
        name.Contains("Kraken", StringComparison.OrdinalIgnoreCase) || name.Contains("NZXT", StringComparison.OrdinalIgnoreCase) ? "NZXT"
        : Regex.IsMatch(name, "aqua|octo|quadro|d5 ?next|high ?flow|farbwerk", RegexOptions.IgnoreCase) ? "Aqua Computer"
        : name.Contains("MSI", StringComparison.OrdinalIgnoreCase) || name.Contains("CoreLiquid", StringComparison.OrdinalIgnoreCase) ? "MSI"
        : name.Contains("Heatmaster", StringComparison.OrdinalIgnoreCase) ? "Heatmaster"
        : name.Contains("Razer", StringComparison.OrdinalIgnoreCase) ? "Razer"
        : "";

    private static string VendorApp(string maker) => maker switch
    {
        "Corsair" => "Corsair iCUE",
        "Lian Li" => "L-Connect",
        "Thermaltake" => "TT RGB Plus",
        "DeepCool" => "DeepCool's app",
        "Cooler Master" => "MasterPlus",
        _ => "the maker's app",
    };

    private static string Clean(string? name, string maker)
    {
        string n = (name ?? "").Replace("USB Input Device", "").Replace("HID-compliant vendor-defined device", "").Trim();
        return n.Length == 0 ? $"{maker} liquid cooler" : n;
    }

    /// <summary>Reads USB / HID devices through WMI (Windows). Never throws.</summary>
    public static Task<IReadOnlyList<(string Name, string DeviceId)>> ReadUsbAsync(CancellationToken token = default) => Task.Run<IReadOnlyList<(string, string)>>(() =>
    {
        var list = new List<(string, string)>();
        if (!OperatingSystem.IsWindows()) return list;
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT DeviceID, Name FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\\\VID_%' OR DeviceID LIKE 'HID\\\\VID_%'");
            foreach (var o in searcher.Get())
            {
                token.ThrowIfCancellationRequested();
                list.Add((o["Name"]?.ToString() ?? "", o["DeviceID"]?.ToString() ?? ""));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { AppLog.Info("Cooling inventory: USB scan failed — " + ex.Message); }
        return list;
    }, token);
}
