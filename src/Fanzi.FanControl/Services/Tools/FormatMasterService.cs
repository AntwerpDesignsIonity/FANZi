using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public sealed record RemovableDriveInfo(
    int DiskNumber,
    string FriendlyName,
    long SizeBytes,
    string BusType,
    string PartitionStyle,
    string DriveLetters,
    bool IsSystemOrBoot)
{
    public string SizeDisplay => string.Create(CultureInfo.InvariantCulture, $"{SizeBytes / (1024.0 * 1024 * 1024):F1} GB");
    public string DisplayLabel => $"Disk {DiskNumber}: {FriendlyName} ({SizeDisplay}) [{(string.IsNullOrWhiteSpace(DriveLetters) ? "Unmounted" : DriveLetters)}] · {BusType}";
}

public sealed record FormatMasterRequest(
    RemovableDriveInfo TargetDisk,
    string VolumeLabel,
    string FileSystem,        // "FAT32", "NTFS", "exFAT"
    string PartitionScheme,   // "GPT" or "MBR"
    string ClusterSize,       // "Default", "4096", "8192", "16384", "32768", "65536"
    bool QuickFormat,
    string? IsoPath);

public sealed record FormatMasterProgress(double Percent, string Status);

public sealed record FormatMasterResult(bool Succeeded, string Summary, string? AssignedDriveLetter = null);

/// <summary>
/// Format Master — IONITY Rufus-style removable USB formatter and bootable ISO creator.
/// Enforces strict removable-USB-only guardrails so OS/internal disks can never be formatted.
/// </summary>
public sealed class FormatMasterService
{
    public static bool IsSafeRemovableTarget(RemovableDriveInfo? disk)
    {
        if (disk is null) return false;
        if (disk.IsSystemOrBoot) return false;
        if (disk.DiskNumber < 0) return false;
        if (disk.DriveLetters.Contains("C:", StringComparison.OrdinalIgnoreCase)) return false;
        return disk.BusType.Equals("USB", StringComparison.OrdinalIgnoreCase)
            || disk.BusType.Equals("SD", StringComparison.OrdinalIgnoreCase)
            || disk.BusType.Equals("MMC", StringComparison.OrdinalIgnoreCase);
    }

    public static string SanitizeVolumeLabel(string? label, string fileSystem)
    {
        var raw = new string((label ?? "IONITY_USB")
            .Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == ' ')
            .ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(raw)) raw = "IONITY_USB";
        int maxLen = fileSystem.Equals("FAT32", StringComparison.OrdinalIgnoreCase) ? 11 : 32;
        return raw.Length > maxLen ? raw[..maxLen] : raw;
    }

    public static string BuildDiskpartScript(FormatMasterRequest req)
    {
        if (!IsSafeRemovableTarget(req.TargetDisk))
            throw new InvalidOperationException("Refusing to generate diskpart script for non-removable or system disk.");

        string fs = req.FileSystem.ToUpperInvariant() switch
        {
            "FAT32" => "fat32",
            "EXFAT" => "exfat",
            _ => "ntfs"
        };
        string label = SanitizeVolumeLabel(req.VolumeLabel, req.FileSystem);
        string scheme = req.PartitionScheme.Equals("MBR", StringComparison.OrdinalIgnoreCase) ? "mbr" : "gpt";
        string quick = req.QuickFormat ? "quick" : "";
        string unit = int.TryParse(req.ClusterSize, out int u) && u >= 512 ? $" unit={u}" : "";

        var sb = new StringBuilder();
        sb.AppendLine($"select disk {req.TargetDisk.DiskNumber}");
        sb.AppendLine("clean");
        sb.AppendLine($"convert {scheme}");
        sb.AppendLine("create partition primary");
        if (scheme == "mbr")
            sb.AppendLine("active");
        sb.AppendLine($"format fs={fs} label=\"{label}\"{unit} {quick}".TrimEnd());
        sb.AppendLine("assign");
        sb.AppendLine("exit");
        return sb.ToString();
    }

    public static (bool Valid, string Warning) ValidateRequest(FormatMasterRequest req)
    {
        if (!IsSafeRemovableTarget(req.TargetDisk))
            return (false, "Blocked: Only removable USB/SD drives can be formatted in Format Master (internal & OS disks are locked).");

        if (!string.IsNullOrWhiteSpace(req.IsoPath))
        {
            if (!File.Exists(req.IsoPath))
                return (false, "Selected ISO file does not exist.");

            var isoBytes = new FileInfo(req.IsoPath).Length;
            if (isoBytes > req.TargetDisk.SizeBytes)
                return (false, "ISO image is larger than the selected USB drive.");

            if (req.FileSystem.Equals("FAT32", StringComparison.OrdinalIgnoreCase) && isoBytes > 4_200_000_000L)
                return (true, "Note: ISO is >4 GB. If install.wim exceeds 4 GB, choose NTFS or exFAT for Windows 10/11 ISOs.");
        }

        return (true, "");
    }

    public async Task<IReadOnlyList<RemovableDriveInfo>> ListRemovableDrivesAsync(CancellationToken ct = default)
    {
        const string ps = """
            $disks = Get-Disk | Where-Object { $_.BusType -in @('USB','SD','MMC') -and -not $_.IsSystem -and -not $_.IsBoot }
            $result = foreach ($d in $disks) {
                $letters = (Get-Partition -DiskNumber $d.Number -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter } | ForEach-Object { "$($_.DriveLetter):" }) -join ', '
                [PSCustomObject]@{
                    DiskNumber = [int]$d.Number
                    FriendlyName = [string]$d.FriendlyName
                    SizeBytes = [long]$d.Size
                    BusType = [string]$d.BusType
                    PartitionStyle = [string]$d.PartitionStyle
                    DriveLetters = [string]$letters
                    IsSystemOrBoot = [bool]($d.IsSystem -or $d.IsBoot)
                }
            }
            @($result) | ConvertTo-Json -Compress
            """;

        try
        {
            var (exit, output, _) = await RunPowerShellAsync(ps, ct);
            if (exit != 0 || string.IsNullOrWhiteSpace(output))
                return Array.Empty<RemovableDriveInfo>();

            using var doc = JsonDocument.Parse(output.Trim());
            var list = new List<RemovableDriveInfo>();
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                    if (ParseDisk(el) is { } d && IsSafeRemovableTarget(d)) list.Add(d);
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (ParseDisk(doc.RootElement) is { } d && IsSafeRemovableTarget(d)) list.Add(d);
            }
            return list;
        }
        catch
        {
            return Array.Empty<RemovableDriveInfo>();
        }
    }

    public async Task<FormatMasterResult> ExecuteFormatAsync(
        FormatMasterRequest req,
        IProgress<FormatMasterProgress>? progress = null,
        CancellationToken ct = default)
    {
        var (valid, warning) = ValidateRequest(req);
        if (!valid)
            return new FormatMasterResult(false, warning);

        string scriptPath = Path.Combine(Path.GetTempPath(), $"fanzi-diskpart-{Guid.NewGuid():N}.txt");
        try
        {
            progress?.Report(new FormatMasterProgress(10, $"Partitioning & formatting Disk {req.TargetDisk.DiskNumber} ({req.PartitionScheme} / {req.FileSystem})..."));
            await File.WriteAllTextAsync(scriptPath, BuildDiskpartScript(req), Encoding.ASCII, ct);

            var psi = new ProcessStartInfo("diskpart.exe", $"/s \"{scriptPath}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using (var proc = Process.Start(psi))
            {
                if (proc is null)
                    return new FormatMasterResult(false, "Could not start diskpart.exe (run FANZi as Administrator).");
                var stdOut = await proc.StandardOutput.ReadToEndAsync(ct);
                var stdErr = await proc.StandardError.ReadToEndAsync(ct);
                await proc.WaitForExitAsync(ct);

                if (proc.ExitCode != 0)
                    return new FormatMasterResult(false, $"diskpart failed (exit {proc.ExitCode}): {(string.IsNullOrWhiteSpace(stdErr) ? stdOut : stdErr).Trim()}");
            }

            progress?.Report(new FormatMasterProgress(40, "Detecting formatted volume letter..."));
            await Task.Delay(900, ct);
            var refreshed = await ListRemovableDrivesAsync(ct);
            var updatedDisk = refreshed.FirstOrDefault(d => d.DiskNumber == req.TargetDisk.DiskNumber);
            var driveLetter = updatedDisk?.DriveLetters.Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();

            if (string.IsNullOrWhiteSpace(req.IsoPath))
            {
                progress?.Report(new FormatMasterProgress(100, $"USB drive formatted ({req.FileSystem} · {req.PartitionScheme})."));
                return new FormatMasterResult(true, $"Formatted Disk {req.TargetDisk.DiskNumber} as {req.FileSystem} ({req.PartitionScheme}, label '{SanitizeVolumeLabel(req.VolumeLabel, req.FileSystem)}') → {driveLetter ?? "mounted"}.", driveLetter);
            }

            if (string.IsNullOrWhiteSpace(driveLetter))
                return new FormatMasterResult(false, "Drive formatted, but Windows did not assign a drive letter for ISO copy.");

            return await CopyIsoToUsbAsync(req.IsoPath, driveLetter, req.PartitionScheme, progress, ct);
        }
        catch (Exception ex)
        {
            return new FormatMasterResult(false, $"Format Master error: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
        }
    }

    private static async Task<FormatMasterResult> CopyIsoToUsbAsync(
        string isoPath,
        string usbDriveLetter,
        string partitionScheme,
        IProgress<FormatMasterProgress>? progress,
        CancellationToken ct)
    {
        string escapedIso = isoPath.Replace("'", "''");
        progress?.Report(new FormatMasterProgress(48, $"Mounting ISO: {Path.GetFileName(isoPath)}..."));

        var mountScript = $"$img = Mount-DiskImage -ImagePath '{escapedIso}' -PassThru; ($img | Get-Volume).DriveLetter";
        var (mountExit, mountOut, mountErr) = await RunPowerShellAsync(mountScript, ct);
        var isoLetter = mountOut.Trim().TrimEnd(':');
        if (mountExit != 0 || string.IsNullOrWhiteSpace(isoLetter))
            return new FormatMasterResult(false, $"Could not mount ISO: {mountErr.Trim()}");

        try
        {
            string srcRoot = $"{isoLetter}:\\";
            string dstRoot = $"{usbDriveLetter.TrimEnd('\\')}\\";

            var files = Directory.EnumerateFiles(srcRoot, "*", SearchOption.AllDirectories).ToList();
            long totalBytes = files.Sum(f => new FileInfo(f).Length);
            long copiedBytes = 0;

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var srcFile = files[i];
                var rel = Path.GetRelativePath(srcRoot, srcFile);
                var dstFile = Path.Combine(dstRoot, rel);
                var dstDir = Path.GetDirectoryName(dstFile);
                if (!string.IsNullOrEmpty(dstDir)) Directory.CreateDirectory(dstDir);

                await CopyFileAsync(srcFile, dstFile, ct);
                copiedBytes += new FileInfo(srcFile).Length;

                double pct = 50 + (totalBytes > 0 ? copiedBytes * 46.0 / totalBytes : (i + 1) * 46.0 / Math.Max(1, files.Count));
                if (i % 4 == 0 || i == files.Count - 1)
                    progress?.Report(new FormatMasterProgress(pct, $"Copying boot files ({i + 1}/{files.Count}): {Path.GetFileName(srcFile)}"));
            }

            if (partitionScheme.Equals("MBR", StringComparison.OrdinalIgnoreCase))
            {
                var bootsect = Path.Combine(srcRoot, "boot", "bootsect.exe");
                if (File.Exists(bootsect))
                {
                    progress?.Report(new FormatMasterProgress(97, $"Writing MBR boot sector to {usbDriveLetter}..."));
                    using var bs = Process.Start(new ProcessStartInfo(bootsect, $"/nt60 {usbDriveLetter}")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    if (bs is not null) await bs.WaitForExitAsync(ct);
                }
            }

            progress?.Report(new FormatMasterProgress(100, $"Bootable USB ready on {usbDriveLetter}!"));
            return new FormatMasterResult(true, $"Created bootable USB on {usbDriveLetter} from {Path.GetFileName(isoPath)} ({files.Count} files copied).", usbDriveLetter);
        }
        finally
        {
            await RunPowerShellAsync($"Dismount-DiskImage -ImagePath '{escapedIso}' -ErrorAction SilentlyContinue", CancellationToken.None);
        }
    }

    private static async Task CopyFileAsync(string src, string dst, CancellationToken ct)
    {
        await using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 256, true);
        await using var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 256, true);
        await input.CopyToAsync(output, 1024 * 256, ct);
    }

    private static RemovableDriveInfo? ParseDisk(JsonElement el)
    {
        if (!el.TryGetProperty("DiskNumber", out var num)) return null;
        return new RemovableDriveInfo(
            num.GetInt32(),
            el.TryGetProperty("FriendlyName", out var fn) ? fn.GetString() ?? "USB Drive" : "USB Drive",
            el.TryGetProperty("SizeBytes", out var sz) ? sz.GetInt64() : 0,
            el.TryGetProperty("BusType", out var bus) ? bus.GetString() ?? "" : "",
            el.TryGetProperty("PartitionStyle", out var ps) ? ps.GetString() ?? "" : "",
            el.TryGetProperty("DriveLetters", out var dl) ? dl.GetString() ?? "" : "",
            el.TryGetProperty("IsSystemOrBoot", out var sb) && sb.GetBoolean());
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunPowerShellAsync(string script, CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        if (proc is null) return (-1, "", "Failed to start PowerShell");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        return (proc.ExitCode, await outTask, await errTask);
    }
}
