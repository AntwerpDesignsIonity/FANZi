using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Fanzi.FanControl.Services.Tools;

public enum WallpaperFitMode
{
    Fill,
    Fit,
    Stretch,
    Tile,
    Center,
    Span
}

public sealed record ScreensaverItem(string Name, string FullPath);

public sealed record ScreensaverConfig(string CurrentPath, int TimeoutMinutes, bool RequirePasswordOnResume, bool IsEnabled);

public sealed record ScreenRecordingConfig(
    string CapturesFolder,
    bool GameDvrEnabled,
    bool CaptureAudio,
    bool HighFps60,
    bool HighBitrate);

/// <summary>
/// Screenshot, Clipboard, Windows Screen Recording (GameDVR), Wallpaper / Folder Rotation,
/// and Screensaver Studio backend service.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CaptureDisplayService
{
    private const string ScreenshotsGuid = "{B7BEDE81-DF94-4682-A7D8-57A52620B86F}";
    private const string CapturesGuid = "{EDC0FE71-98D8-4F4A-B920-C8DC133CB165}";
    private const string UserShellFoldersKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
    private const string ShellFoldersKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders";
    private const string GameDvrKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string DesktopKey = @"Control Panel\Desktop";

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp"
    };

    // ── Clipboard ────────────────────────────────────────────────────────────

    public (bool Succeeded, string Message) ClearClipboard()
    {
        try
        {
            if (!OpenClipboard(IntPtr.Zero))
                return (false, "Clipboard is busy with another app — try again.");
            try
            {
                bool ok = EmptyClipboard();
                return ok
                    ? (true, "Windows clipboard cleared completely (0 bytes remaining).")
                    : (false, "Could not empty clipboard.");
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch (Exception ex)
        {
            return (false, $"Clipboard clear failed: {ex.Message}");
        }
    }

    // ── Screenshots Folder & Instant Screen Capture ──────────────────────────

    public string GetScreenshotsFolder()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UserShellFoldersKey);
            if (key?.GetValue(ScreenshotsGuid) is string val && !string.IsNullOrWhiteSpace(val))
                return Environment.ExpandEnvironmentVariables(val);
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
    }

    public (bool Succeeded, string Message) SetScreenshotsFolder(string newFolder)
    {
        if (string.IsNullOrWhiteSpace(newFolder))
            return (false, "Enter a valid folder path.");

        try
        {
            var full = Path.GetFullPath(newFolder.Trim());
            Directory.CreateDirectory(full);

            using (var key = Registry.CurrentUser.CreateSubKey(UserShellFoldersKey))
                key?.SetValue(ScreenshotsGuid, full, RegistryValueKind.ExpandString);

            using (var key = Registry.CurrentUser.CreateSubKey(ShellFoldersKey))
                key?.SetValue(ScreenshotsGuid, full, RegistryValueKind.String);

            return (true, $"Windows Screenshots folder updated to: {full}");
        }
        catch (Exception ex)
        {
            return (false, $"Could not update screenshots folder: {ex.Message}");
        }
    }

    /// <summary>Captures the primary desktop natively via Win32 GDI BitBlt and writes a standards-compliant PNG.</summary>
    public (bool Succeeded, string Message, string? FilePath) CaptureScreenshot(string outputFolder)
    {
        try
        {
            var folder = string.IsNullOrWhiteSpace(outputFolder) ? GetScreenshotsFolder() : outputFolder.Trim();
            Directory.CreateDirectory(folder);
            var fileName = $"FANZi-Capture-{DateTime.Now:yyyyMMdd-HHmmss}.png";
            var filePath = Path.Combine(folder, fileName);

            int width = GetSystemMetrics(SM_CXSCREEN);
            int height = GetSystemMetrics(SM_CYSCREEN);
            if (width <= 0 || height <= 0)
                return (false, "No active desktop screen detected.", null);

            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
                return (false, "Failed to acquire screen device context.", null);

            IntPtr memDc = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBmp = IntPtr.Zero;
            try
            {
                memDc = CreateCompatibleDC(screenDc);
                hBitmap = CreateCompatibleBitmap(screenDc, width, height);
                oldBmp = SelectObject(memDc, hBitmap);
                BitBlt(memDc, 0, 0, width, height, screenDc, 0, 0, SRCCOPY | CAPTUREBLT);

                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = width,
                        biHeight = -height, // top-down DIB
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0 // BI_RGB
                    }
                };

                byte[] bgra = new byte[width * height * 4];
                int scanlines = GetDIBits(memDc, hBitmap, 0, (uint)height, bgra, ref bmi, 0);
                if (scanlines == 0)
                    return (false, "Could not read screen pixels.", null);

                WritePngFromBgra(filePath, width, height, bgra);
                return (true, $"Saved {width}×{height} screenshot: {fileName}", filePath);
            }
            finally
            {
                if (oldBmp != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldBmp);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
        catch (Exception ex)
        {
            return (false, $"Screenshot failed: {ex.Message}", null);
        }
    }

    // ── Windows Screen Recording / GameDVR Settings ──────────────────────────

    public ScreenRecordingConfig GetScreenRecordingConfig()
    {
        string captures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures");
        bool dvr = true, audio = true, fps60 = true, highBitrate = true;

        try
        {
            using var shell = Registry.CurrentUser.OpenSubKey(UserShellFoldersKey);
            if (shell?.GetValue(CapturesGuid) is string c && !string.IsNullOrWhiteSpace(c))
                captures = Environment.ExpandEnvironmentVariables(c);
        }
        catch { }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(GameDvrKey);
            if (key is not null)
            {
                dvr = Convert.ToInt32(key.GetValue("AppCaptureEnabled", 1), CultureInfo.InvariantCulture) != 0;
                audio = Convert.ToInt32(key.GetValue("AudioCaptureEnabled", 1), CultureInfo.InvariantCulture) != 0;
                fps60 = Convert.ToInt32(key.GetValue("VideoEncodingFrameRateMode", 1), CultureInfo.InvariantCulture) != 0;
                highBitrate = Convert.ToInt32(key.GetValue("VideoEncodingBitrateMode", 2), CultureInfo.InvariantCulture) >= 2;
            }
        }
        catch { }

        return new ScreenRecordingConfig(captures, dvr, audio, fps60, highBitrate);
    }

    public (bool Succeeded, string Message) SaveScreenRecordingConfig(ScreenRecordingConfig cfg)
    {
        try
        {
            var captures = Path.GetFullPath(cfg.CapturesFolder.Trim());
            Directory.CreateDirectory(captures);

            using (var key = Registry.CurrentUser.CreateSubKey(UserShellFoldersKey))
                key?.SetValue(CapturesGuid, captures, RegistryValueKind.ExpandString);
            using (var key = Registry.CurrentUser.CreateSubKey(ShellFoldersKey))
                key?.SetValue(CapturesGuid, captures, RegistryValueKind.String);

            using (var key = Registry.CurrentUser.CreateSubKey(GameDvrKey))
            {
                key?.SetValue("AppCaptureEnabled", cfg.GameDvrEnabled ? 1 : 0, RegistryValueKind.DWord);
                key?.SetValue("AudioCaptureEnabled", cfg.CaptureAudio ? 1 : 0, RegistryValueKind.DWord);
                key?.SetValue("VideoEncodingFrameRateMode", cfg.HighFps60 ? 1 : 0, RegistryValueKind.DWord);
                key?.SetValue("VideoEncodingBitrateMode", cfg.HighBitrate ? 2 : 1, RegistryValueKind.DWord);
            }

            return (true, $"Saved Windows Screen Recording settings ({(cfg.HighFps60 ? "60 FPS" : "30 FPS")}, {(cfg.HighBitrate ? "High" : "Standard")} bitrate, folder: {captures}).");
        }
        catch (Exception ex)
        {
            return (false, $"Could not save recording settings: {ex.Message}");
        }
    }

    public static void LaunchSnippingTool() => LaunchUri("ms-screenclip:");
    public static void LaunchGameBarRecorder() => LaunchUri("ms-gamebar:");
    public static void OpenWindowsCaptureSettings() => LaunchUri("ms-settings:gaming-gamedvr");
    public static void OpenWindowsDisplaySettings() => LaunchUri("ms-settings:display");
    public static void OpenWindowsNightLightSettings() => LaunchUri("ms-settings:nightlight");

    private static void LaunchUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
    }

    // ── Wallpaper & Folder Rotation ──────────────────────────────────────────

    public string GetCurrentWallpaper()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DesktopKey);
            return key?.GetValue("WallPaper") as string ?? "";
        }
        catch { return ""; }
    }

    public IReadOnlyList<string> ListImagesInFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return Array.Empty<string>();

        try
        {
            return Directory.EnumerateFiles(folderPath)
                .Where(f => ImageExtensions.Contains(Path.GetExtension(f)))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public (bool Succeeded, string Message) SetWallpaper(string imagePath, WallpaperFitMode fitMode)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return (false, "Wallpaper image file not found.");

        try
        {
            var (style, tile) = fitMode switch
            {
                WallpaperFitMode.Fill => ("10", "0"),
                WallpaperFitMode.Fit => ("6", "0"),
                WallpaperFitMode.Stretch => ("2", "0"),
                WallpaperFitMode.Tile => ("0", "1"),
                WallpaperFitMode.Center => ("0", "0"),
                WallpaperFitMode.Span => ("22", "0"),
                _ => ("10", "0")
            };

            using (var key = Registry.CurrentUser.CreateSubKey(DesktopKey))
            {
                key?.SetValue("WallpaperStyle", style, RegistryValueKind.String);
                key?.SetValue("TileWallpaper", tile, RegistryValueKind.String);
            }

            var full = Path.GetFullPath(imagePath);
            bool ok = SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, full, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
            return ok
                ? (true, $"Applied wallpaper: {Path.GetFileName(full)} ({fitMode})")
                : (false, "Windows refused wallpaper update.");
        }
        catch (Exception ex)
        {
            return (false, $"Wallpaper update failed: {ex.Message}");
        }
    }

    // ── Screensaver Studio ───────────────────────────────────────────────────

    public IReadOnlyList<ScreensaverItem> ListInstalledScreensavers()
    {
        var items = new List<ScreensaverItem> { new("(None — Disabled)", "") };
        try
        {
            var sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (Directory.Exists(sys32))
            {
                foreach (var scr in Directory.EnumerateFiles(sys32, "*.scr").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileNameWithoutExtension(scr);
                    items.Add(new ScreensaverItem(FriendlyScreensaverName(name), scr));
                }
            }
        }
        catch { }
        return items;
    }

    public ScreensaverConfig GetScreensaverConfig()
    {
        string path = "";
        int timeoutMin = 10;
        bool secure = false;
        bool active = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DesktopKey);
            if (key is not null)
            {
                path = key.GetValue("SCRNSAVE.EXE") as string ?? "";
                if (int.TryParse(key.GetValue("ScreenSaveTimeOut")?.ToString(), out int secs) && secs > 0)
                    timeoutMin = Math.Max(1, secs / 60);
                secure = key.GetValue("ScreenSaverIsSecure")?.ToString() == "1";
                active = key.GetValue("ScreenSaveActive")?.ToString() == "1" && !string.IsNullOrWhiteSpace(path);
            }
        }
        catch { }
        return new ScreensaverConfig(path, timeoutMin, secure, active);
    }

    public (bool Succeeded, string Message) ApplyScreensaver(string? scrPath, int timeoutMinutes, bool requirePasswordOnResume)
    {
        try
        {
            int clampedMin = Math.Clamp(timeoutMinutes, 1, 240);
            int timeoutSeconds = clampedMin * 60;
            bool enable = !string.IsNullOrWhiteSpace(scrPath) && File.Exists(scrPath);

            using (var key = Registry.CurrentUser.CreateSubKey(DesktopKey))
            {
                if (enable)
                {
                    key?.SetValue("SCRNSAVE.EXE", scrPath!, RegistryValueKind.String);
                    key?.SetValue("ScreenSaveActive", "1", RegistryValueKind.String);
                }
                else
                {
                    try { key?.DeleteValue("SCRNSAVE.EXE", false); } catch { }
                    key?.SetValue("ScreenSaveActive", "0", RegistryValueKind.String);
                }
                key?.SetValue("ScreenSaveTimeOut", timeoutSeconds.ToString(CultureInfo.InvariantCulture), RegistryValueKind.String);
                key?.SetValue("ScreenSaverIsSecure", requirePasswordOnResume ? "1" : "0", RegistryValueKind.String);
            }

            SystemParametersInfoInt(SPI_SETSCREENSAVEACTIVE, enable ? 1u : 0u, 0, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
            SystemParametersInfoInt(SPI_SETSCREENSAVETIMEOUT, (uint)timeoutSeconds, 0, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);

            return (true, enable
                ? $"Screensaver set to {Path.GetFileNameWithoutExtension(scrPath)} ({clampedMin} min timeout{(requirePasswordOnResume ? ", lock on resume" : "")})."
                : "Windows screensaver disabled.");
        }
        catch (Exception ex)
        {
            return (false, $"Screensaver update failed: {ex.Message}");
        }
    }

    public static (bool Succeeded, string Message) PreviewScreensaver(string? scrPath)
    {
        if (string.IsNullOrWhiteSpace(scrPath) || !File.Exists(scrPath))
            return (false, "Pick an installed screensaver first.");
        try
        {
            Process.Start(new ProcessStartInfo(scrPath, "/s") { UseShellExecute = true });
            return (true, $"Launching screensaver preview: {Path.GetFileName(scrPath)}");
        }
        catch (Exception ex)
        {
            return (false, $"Preview failed: {ex.Message}");
        }
    }

    private static string FriendlyScreensaverName(string baseName) => baseName.ToLowerInvariant() switch
    {
        "bubbles" => "Bubbles (Windows)",
        "mystify" => "Mystify Ribbons",
        "ribbons" => "3D Ribbons",
        "ssText3d" or "sstext3d" => "3D Text",
        "scrnsave" => "Blank (Power Save)",
        "photoscreensaver" => "Photos Slideshow",
        _ => baseName
    };

    // ── Lightweight Pure-C# PNG Encoder (zero extra NuGet dependencies) ──────

    internal static void WritePngFromBgra(string path, int width, int height, byte[] bgra)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        // PNG signature
        fs.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        // IHDR
        using (var ihdr = new MemoryStream())
        {
            WriteBigEndian(ihdr, width);
            WriteBigEndian(ihdr, height);
            ihdr.WriteByte(8); // bit depth
            ihdr.WriteByte(2); // truecolor RGB
            ihdr.WriteByte(0); // compression
            ihdr.WriteByte(0); // filter
            ihdr.WriteByte(0); // interlace
            WritePngChunk(fs, "IHDR", ihdr.ToArray());
        }

        // Raw scanlines (filter byte 0 + RGB per pixel)
        int stride = 1 + width * 3;
        byte[] raw = new byte[height * stride];
        for (int y = 0; y < height; y++)
        {
            int dstRow = y * stride;
            raw[dstRow] = 0; // None filter
            int srcRow = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int s = srcRow + x * 4;
                int d = dstRow + 1 + x * 3;
                raw[d] = bgra[s + 2];     // R
                raw[d + 1] = bgra[s + 1]; // G
                raw[d + 2] = bgra[s];     // B
            }
        }

        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var zlib = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(raw, 0, raw.Length);
            compressed = ms.ToArray();
        }
        WritePngChunk(fs, "IDAT", compressed);
        WritePngChunk(fs, "IEND", Array.Empty<byte>());
    }

    private static void WritePngChunk(Stream s, string type, byte[] data)
    {
        WriteBigEndian(s, data.Length);
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes, 0, 4);
        if (data.Length > 0) s.Write(data, 0, data.Length);
        uint crc = ComputeCrc32(typeBytes, data);
        WriteBigEndian(s, unchecked((int)crc));
    }

    private static void WriteBigEndian(Stream s, int value)
    {
        s.WriteByte((byte)((value >> 24) & 0xFF));
        s.WriteByte((byte)((value >> 16) & 0xFF));
        s.WriteByte((byte)((value >> 8) & 0xFF));
        s.WriteByte((byte)(value & 0xFF));
    }

    private static uint ComputeCrc32(byte[] a, byte[] b)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte x in a) crc = UpdateCrc(crc, x);
        foreach (byte x in b) crc = UpdateCrc(crc, x);
        return crc ^ 0xFFFFFFFF;
    }

    private static uint UpdateCrc(uint crc, byte b)
    {
        crc ^= b;
        for (int i = 0; i < 8; i++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        return crc;
    }

    // ── Win32 Interop ────────────────────────────────────────────────────────

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const int SRCCOPY = 0x00CC0020;
    private const int CAPTUREBLT = 0x40000000;
    private const uint SPI_SETSCREENSAVETIMEOUT = 0x000F;
    private const uint SPI_SETSCREENSAVEACTIVE = 0x0011;
    private const uint SPI_SETDESKWALLPAPER = 0x0014;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr ho);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int rop);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbmi, uint usage);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, string pvParam, uint fWinIni);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfoInt(uint uiAction, uint uiParam, uint pvParam, uint fWinIni);
}
