using System;
using System.IO;
using System.Linq;
using Fanzi.FanControl.Models;

namespace Fanzi.FanControl.Services.Rgb;

/// <summary>
/// v7.3.0 Universal Any-Board Global RGB Engine:
/// Unifies OpenRGB (SMBus / I2C / USB HID motherboards, RAM, GPUs, ARGB headers) +
/// Windows 11 Native Dynamic Lighting (HID LampArray boards, keyboards, mice, hubs) +
/// Automatic Vendor Bus Unlock (Gigabyte Control Center / RGB Fusion, ASUS Armoury Crate / Aura,
/// MSI Mystic Light / Center, ASRock Polychrome, SignalRGB, iCUE) so global lighting works on ANY board.
/// </summary>
public static class UniversalRgbGlobalService
{
    /// <summary>Packs an <see cref="RgbColor"/> + brightness (0..1) into Windows Dynamic Lighting 0xAARRGGBB DWORD.</summary>
    public static int ToDynamicLightingArgbDword(RgbColor color, double brightness = 1.0)
    {
        double scale = Math.Clamp(brightness, 0.0, 1.0);
        byte r = (byte)Math.Clamp((int)Math.Round(color.R * scale), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round(color.G * scale), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round(color.B * scale), 0, 255);
        uint argb = 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b;
        return unchecked((int)argb);
    }

    /// <summary>
    /// Writes a global RGB color &amp; brightness directly to Windows 11 Native Dynamic Lighting
    /// (<c>HKCU\Software\Microsoft\Lighting</c>) so any LampArray-compatible motherboard, keyboard, mouse or hub
    /// immediately adopts FANZi's global color even without third-party vendor bloatware.
    /// </summary>
    public static bool WriteWindowsDynamicLightingGlobalColor(RgbColor color, double brightness = 1.0)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var root = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(WindowsDynamicLighting.RootKey, writable: true);
            if (root is null) return false;

            int argb = ToDynamicLightingArgbDword(color, brightness);
            int brightPct = (int)Math.Clamp(Math.Round(brightness * 100.0), 0, 100);

            root.SetValue("AmbientLightingEnabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
            root.SetValue("UseSystemAccentColor", 0, Microsoft.Win32.RegistryValueKind.DWord);
            root.SetValue("Color", argb, Microsoft.Win32.RegistryValueKind.DWord);
            root.SetValue("Brightness", brightPct, Microsoft.Win32.RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Info("UniversalRGB: Dynamic Lighting registry sync skipped — " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Re-enables 100% of OpenRGB SMBus / motherboard / RAM / GPU detectors in both FANZi's private config
    /// and the user's shared <c>%APPDATA%\OpenRGB\OpenRGB.json</c> so Gigabyte, ASUS, MSI, ASRock, Biostar &amp; Maxsun
    /// boards are never hidden behind a stale <c>false</c> detector entry.
    /// </summary>
    public static string UnlockAllBoardDetectors(int port = 6742)
    {
        string privateDir = OpenRgbConfigWriter.EnsurePrivateConfig(port, smbusHandsOff: false);
        try
        {
            string sharedPath = OpenRgbConfigWriter.SharedConfigPath;
            if (File.Exists(sharedPath))
            {
                string existing = File.ReadAllText(sharedPath);
                string updated = OpenRgbConfigWriter.ApplyServerSettings(existing, port);
                updated = OpenRgbConfigWriter.ApplySmbusDetectors(updated, RgbCoexistence.SmbusDetectors, enabled: true);
                if (updated != existing)
                    File.WriteAllText(sharedPath, updated);
            }
        }
        catch (Exception ex)
        {
            AppLog.Info("UniversalRGB: shared OpenRGB config unlock skipped — " + ex.Message);
        }
        return privateDir;
    }

    /// <summary>Stops conflicting vendor RGB hijackers (GCC, RGB Fusion, Armoury Crate, MSI Center, SignalRGB, etc.).</summary>
    public static (int StoppedCount, string Summary) StopAllConflictingVendorApps(bool disableAutostart = false)
    {
        if (!OperatingSystem.IsWindows())
            return (0, "No conflicting RGB apps running.");

        try
        {
            var conflicts = RgbConflictDetector.Find();
            if (conflicts.Count == 0)
                return (0, "SMBus & USB HID buses clear — zero conflicting RGB apps.");

            string names = RgbConflictDetector.Describe(conflicts);
            int stopped = RgbConflictDetector.Stop(conflicts, disableAutostart);
            return stopped > 0
                ? (stopped, $"Released {names} ({stopped} process/service handle(s)) — FANZi owns all board & RAM RGB.")
                : (0, $"Requested handover from {names} (run FANZi as Administrator if an elevated vendor service persists).");
        }
        catch (Exception ex)
        {
            return (0, $"Conflict release note: {ex.Message}");
        }
    }

    /// <summary>Reads the motherboard manufacturer &amp; model from BIOS registry so any board is clearly identified.</summary>
    public static string DetectInstalledBoardVendor()
    {
        if (!OperatingSystem.IsWindows())
            return "Universal SMBus · I2C · USB HID · Dynamic Lighting";

        try
        {
            using var bios = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string mfg = (bios?.GetValue("BaseBoardManufacturer") as string ?? "").Trim();
            string prod = (bios?.GetValue("BaseBoardProduct") as string ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(mfg) || !string.IsNullOrWhiteSpace(prod))
            {
                string combined = $"{mfg} {prod}".Trim();
                return combined.Length > 54 ? combined[..54] : combined;
            }
        }
        catch { }
        return "Any-Board Universal SMBus + HID + Dynamic Lighting";
    }
}
