using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public enum ArchiveFormat
{
    Zip,
    SevenZip,
    TarGz
}

public enum ArchiveCompressionPreset
{
    Store,
    Fast,
    Normal,
    Optimal,
    Ultra
}

public sealed record ArchiveEntryInfo(string Path, long CompressedBytes, long UncompressedBytes, DateTime Modified)
{
    public string SizeDisplay => FormatBytes(UncompressedBytes);
    public string RatioDisplay => UncompressedBytes > 0
        ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, 100.0 - (CompressedBytes * 100.0 / UncompressedBytes)):F0}% saved")
        : "—";

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F1} KB");
        if (bytes < 1024L * 1024 * 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):F1} MB");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024 * 1024):F2} GB");
    }
}

public sealed record ArchiveOperationResult(
    bool Succeeded,
    string Summary,
    long InputBytes,
    long OutputBytes,
    int ItemsProcessed,
    string? OutputPath = null)
{
    public long SavedBytes => Math.Max(0, InputBytes - OutputBytes);
    public string SavedBadge => InputBytes > 0 && OutputBytes > 0 && OutputBytes < InputBytes
        ? string.Create(CultureInfo.InvariantCulture, $"Saved {ArchiveEntryInfo.FormatBytes(SavedBytes)} ({SavedBytes * 100.0 / InputBytes:F0}%)")
        : $"{ItemsProcessed} item(s)";
}

public sealed record ArchiveProgress(double Percent, string Status);

/// <summary>
/// IONITY 7-Zip &amp; Advanced Archive Studio service.
/// Supports native .zip / .tar.gz everywhere and upgrades automatically to 7z.exe (LZMA2, AES-256 encryption,
/// split volumes, .7z/.rar/.xz extraction) when 7-Zip is installed on the PC.
/// </summary>
public sealed class ArchiveStudioService
{
    private static readonly string[] SevenZipCandidates =
    {
        @"C:\Program Files\7-Zip\7z.exe",
        @"C:\Program Files (x86)\7-Zip\7z.exe",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "7-Zip", "7z.exe"),
    };

    public string? FindSevenZipExecutable()
    {
        foreach (var path in SevenZipCandidates)
        {
            if (File.Exists(path)) return path;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), "7z.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    public bool IsSevenZipInstalled => FindSevenZipExecutable() is not null;

    public async Task<ArchiveOperationResult> CompressAsync(
        IReadOnlyList<string> sourcePaths,
        string outputArchivePath,
        ArchiveFormat format,
        ArchiveCompressionPreset preset,
        string? password = null,
        string? splitVolumeSize = null,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken ct = default)
    {
        var validSources = sourcePaths.Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p))).ToList();
        if (validSources.Count == 0)
            return new ArchiveOperationResult(false, "Select at least one valid file or folder to archive.", 0, 0, 0);

        if (string.IsNullOrWhiteSpace(outputArchivePath))
            return new ArchiveOperationResult(false, "Choose a destination archive path.", 0, 0, 0);

        var parentDir = Path.GetDirectoryName(outputArchivePath);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        long totalInputBytes = await Task.Run(() => CalculateTotalBytes(validSources, ct), ct);
        progress?.Report(new ArchiveProgress(5, $"Scanning {validSources.Count} source(s) ({ArchiveEntryInfo.FormatBytes(totalInputBytes)})..."));

        var sevenZip = FindSevenZipExecutable();
        bool needsSevenZip = format == ArchiveFormat.SevenZip
            || !string.IsNullOrWhiteSpace(password)
            || (!string.IsNullOrWhiteSpace(splitVolumeSize) && !splitVolumeSize.Equals("None", StringComparison.OrdinalIgnoreCase));

        if (needsSevenZip)
        {
            if (sevenZip is null)
            {
                return new ArchiveOperationResult(
                    false,
                    "7-Zip (7z.exe) is required for .7z, AES-256 password encryption, or split volumes. Install 7-Zip or choose ZIP / TAR.GZ without password.",
                    totalInputBytes, 0, 0);
            }

            return await CompressWithSevenZipAsync(sevenZip, validSources, outputArchivePath, format, preset, password, splitVolumeSize, totalInputBytes, progress, ct);
        }

        if (format == ArchiveFormat.TarGz)
            return await CompressTarGzNativeAsync(validSources, outputArchivePath, preset, totalInputBytes, progress, ct);

        return await CompressZipNativeAsync(validSources, outputArchivePath, preset, totalInputBytes, progress, ct);
    }

    public async Task<ArchiveOperationResult> ExtractMultipleAsync(
        IReadOnlyList<string> archivePaths,
        string destinationRoot,
        bool subfolderPerArchive = true,
        string? password = null,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken ct = default)
    {
        var validArchives = archivePaths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).ToList();
        if (validArchives.Count == 0)
            return new ArchiveOperationResult(false, "Add one or more archive files (.zip, .7z, .tar.gz, .rar) to extract.", 0, 0, 0);

        if (string.IsNullOrWhiteSpace(destinationRoot))
            return new ArchiveOperationResult(false, "Choose an extraction folder.", 0, 0, 0);

        Directory.CreateDirectory(destinationRoot);

        long inputBytes = validArchives.Sum(p => new FileInfo(p).Length);
        long extractedBytes = 0;
        int succeededCount = 0;
        var errors = new List<string>();
        var sevenZip = FindSevenZipExecutable();

        for (int i = 0; i < validArchives.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var archive = validArchives[i];
            var nameNoExt = StripArchiveExtensions(Path.GetFileName(archive));
            var targetDir = subfolderPerArchive ? Path.Combine(destinationRoot, nameNoExt) : destinationRoot;
            Directory.CreateDirectory(targetDir);

            double basePct = (i * 100.0) / validArchives.Count;
            progress?.Report(new ArchiveProgress(basePct, $"Extracting ({i + 1}/{validArchives.Count}): {Path.GetFileName(archive)}..."));

            try
            {
                var lower = archive.ToLowerInvariant();
                if (lower.EndsWith(".zip", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(password))
                {
                    extractedBytes += await Task.Run(() => ExtractZipNative(archive, targetDir, ct), ct);
                    succeededCount++;
                }
                else if ((lower.EndsWith(".tar.gz", StringComparison.Ordinal) || lower.EndsWith(".tgz", StringComparison.Ordinal)) && string.IsNullOrWhiteSpace(password))
                {
                    extractedBytes += await Task.Run(() => ExtractTarGzNative(archive, targetDir, ct), ct);
                    succeededCount++;
                }
                else if (sevenZip is not null)
                {
                    var ok = await RunSevenZipExtractAsync(sevenZip, archive, targetDir, password, ct);
                    if (ok.Succeeded)
                    {
                        extractedBytes += CalculateTotalBytes(new[] { targetDir }, ct);
                        succeededCount++;
                    }
                    else
                    {
                        errors.Add($"{Path.GetFileName(archive)}: {ok.Error}");
                    }
                }
                else
                {
                    errors.Add($"{Path.GetFileName(archive)}: requires 7-Zip (7z.exe) installed.");
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(archive)}: {ex.Message}");
            }
        }

        progress?.Report(new ArchiveProgress(100, $"Extracted {succeededCount}/{validArchives.Count} archive(s)."));
        if (errors.Count == 0)
        {
            return new ArchiveOperationResult(
                true,
                $"Extracted {succeededCount} archive(s) ({ArchiveEntryInfo.FormatBytes(extractedBytes)}) into {destinationRoot}",
                inputBytes,
                extractedBytes,
                succeededCount,
                destinationRoot);
        }

        return new ArchiveOperationResult(
            succeededCount > 0,
            $"Extracted {succeededCount}/{validArchives.Count} archive(s). Errors: {string.Join(" | ", errors.Take(3))}",
            inputBytes,
            extractedBytes,
            succeededCount,
            destinationRoot);
    }

    public async Task<IReadOnlyList<ArchiveEntryInfo>> InspectArchiveAsync(string archivePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            return Array.Empty<ArchiveEntryInfo>();

        var lower = archivePath.ToLowerInvariant();
        if (lower.EndsWith(".zip", StringComparison.Ordinal))
        {
            return await Task.Run(() =>
            {
                var list = new List<ArchiveEntryInfo>();
                using var zip = ZipFile.OpenRead(archivePath);
                foreach (var entry in zip.Entries.Take(250))
                {
                    ct.ThrowIfCancellationRequested();
                    list.Add(new ArchiveEntryInfo(entry.FullName, entry.CompressedLength, entry.Length, entry.LastWriteTime.LocalDateTime));
                }
                return (IReadOnlyList<ArchiveEntryInfo>)list;
            }, ct);
        }

        return Array.Empty<ArchiveEntryInfo>();
    }

    public static CompressionLevel ToDotNetLevel(ArchiveCompressionPreset preset) => preset switch
    {
        ArchiveCompressionPreset.Store => CompressionLevel.NoCompression,
        ArchiveCompressionPreset.Fast => CompressionLevel.Fastest,
        ArchiveCompressionPreset.Normal => CompressionLevel.Optimal,
        ArchiveCompressionPreset.Optimal => CompressionLevel.Optimal,
        ArchiveCompressionPreset.Ultra => CompressionLevel.SmallestSize,
        _ => CompressionLevel.Optimal
    };

    public static int ToSevenZipLevel(ArchiveCompressionPreset preset) => preset switch
    {
        ArchiveCompressionPreset.Store => 0,
        ArchiveCompressionPreset.Fast => 3,
        ArchiveCompressionPreset.Normal => 5,
        ArchiveCompressionPreset.Optimal => 7,
        ArchiveCompressionPreset.Ultra => 9,
        _ => 5
    };

    private async Task<ArchiveOperationResult> CompressZipNativeAsync(
        List<string> sources,
        string outputPath,
        ArchiveCompressionPreset preset,
        long totalInputBytes,
        IProgress<ArchiveProgress>? progress,
        CancellationToken ct)
    {
        if (File.Exists(outputPath)) File.Delete(outputPath);
        var level = ToDotNetLevel(preset);
        int fileCount = 0;

        await Task.Run(() =>
        {
            var allFiles = EnumerateSourceFiles(sources, ct);
            int totalFiles = Math.Max(1, allFiles.Count);

            using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false);

            foreach (var (fullPath, entryName) in allFiles)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    archive.CreateEntryFromFile(fullPath, entryName, level);
                    fileCount++;
                    if (fileCount % 5 == 0 || fileCount == totalFiles)
                    {
                        double pct = 10 + (fileCount * 88.0 / totalFiles);
                        progress?.Report(new ArchiveProgress(pct, $"Compressing {fileCount}/{totalFiles}: {Path.GetFileName(fullPath)}"));
                    }
                }
                catch (IOException)
                {
                    // Skip locked files gracefully rather than aborting entire HDD backup
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }, ct);

        long outputBytes = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
        progress?.Report(new ArchiveProgress(100, $"Created {Path.GetFileName(outputPath)} ({ArchiveEntryInfo.FormatBytes(outputBytes)})"));
        return new ArchiveOperationResult(
            true,
            $"Archived {fileCount} file(s) to {outputPath} ({ArchiveEntryInfo.FormatBytes(totalInputBytes)} → {ArchiveEntryInfo.FormatBytes(outputBytes)})",
            totalInputBytes,
            outputBytes,
            fileCount,
            outputPath);
    }

    private async Task<ArchiveOperationResult> CompressTarGzNativeAsync(
        List<string> sources,
        string outputPath,
        ArchiveCompressionPreset preset,
        long totalInputBytes,
        IProgress<ArchiveProgress>? progress,
        CancellationToken ct)
    {
        if (File.Exists(outputPath)) File.Delete(outputPath);
        var level = ToDotNetLevel(preset);
        int fileCount = 0;

        await Task.Run(() =>
        {
            var allFiles = EnumerateSourceFiles(sources, ct);
            int totalFiles = Math.Max(1, allFiles.Count);

            using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
            using var gz = new GZipStream(fs, level);
            using var tar = new TarWriter(gz, TarEntryFormat.Pax, leaveOpen: false);

            foreach (var (fullPath, entryName) in allFiles)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    tar.WriteEntry(fullPath, entryName.Replace('\\', '/'));
                    fileCount++;
                    if (fileCount % 5 == 0 || fileCount == totalFiles)
                    {
                        double pct = 10 + (fileCount * 88.0 / totalFiles);
                        progress?.Report(new ArchiveProgress(pct, $"Packing TAR.GZ {fileCount}/{totalFiles}: {Path.GetFileName(fullPath)}"));
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }, ct);

        long outputBytes = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
        progress?.Report(new ArchiveProgress(100, $"Created {Path.GetFileName(outputPath)} ({ArchiveEntryInfo.FormatBytes(outputBytes)})"));
        return new ArchiveOperationResult(
            true,
            $"Packed {fileCount} file(s) into {outputPath} ({ArchiveEntryInfo.FormatBytes(totalInputBytes)} → {ArchiveEntryInfo.FormatBytes(outputBytes)})",
            totalInputBytes,
            outputBytes,
            fileCount,
            outputPath);
    }

    private async Task<ArchiveOperationResult> CompressWithSevenZipAsync(
        string sevenZipExe,
        List<string> sources,
        string outputPath,
        ArchiveFormat format,
        ArchiveCompressionPreset preset,
        string? password,
        string? splitVolumeSize,
        long totalInputBytes,
        IProgress<ArchiveProgress>? progress,
        CancellationToken ct)
    {
        var typeArg = format switch
        {
            ArchiveFormat.SevenZip => "-t7z",
            ArchiveFormat.TarGz => "-tgzip",
            _ => "-tzip"
        };

        var args = new StringBuilder();
        args.Append($"a {typeArg} -mx={ToSevenZipLevel(preset)} -mmt=on -y ");
        if (format == ArchiveFormat.SevenZip)
            args.Append("-m0=lzma2 ");
        if (!string.IsNullOrWhiteSpace(password))
        {
            var escapedPw = password.Replace("\"", "\\\"");
            args.Append($"\"-p{escapedPw}\" ");
            if (format == ArchiveFormat.SevenZip)
                args.Append("-mhe=on ");
        }
        if (!string.IsNullOrWhiteSpace(splitVolumeSize) && !splitVolumeSize.Equals("None", StringComparison.OrdinalIgnoreCase))
            args.Append($"-v{splitVolumeSize.Trim()} ");

        args.Append($"\"{outputPath}\" ");
        foreach (var src in sources)
            args.Append($"\"{src}\" ");

        progress?.Report(new ArchiveProgress(20, $"Running 7-Zip (level {preset})..."));

        var psi = new ProcessStartInfo(sevenZipExe, args.ToString())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi);
        if (proc is null)
            return new ArchiveOperationResult(false, "Failed to start 7z.exe.", totalInputBytes, 0, 0);

        var errTask = proc.StandardError.ReadToEndAsync(ct);
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        var stderr = await errTask;
        _ = await outTask;

        if (proc.ExitCode != 0)
            return new ArchiveOperationResult(false, $"7-Zip failed (exit {proc.ExitCode}): {stderr.Trim()}", totalInputBytes, 0, 0);

        long outputBytes = 0;
        if (File.Exists(outputPath))
            outputBytes = new FileInfo(outputPath).Length;
        else
        {
            // Split volumes (.001, .002, ...)
            var dir = Path.GetDirectoryName(outputPath) ?? ".";
            var prefix = Path.GetFileName(outputPath) + ".";
            outputBytes = Directory.EnumerateFiles(dir, prefix + "*").Sum(f => new FileInfo(f).Length);
        }

        progress?.Report(new ArchiveProgress(100, $"7-Zip finished ({ArchiveEntryInfo.FormatBytes(outputBytes)})"));
        return new ArchiveOperationResult(
            true,
            $"7-Zip compressed {sources.Count} source(s) ({ArchiveEntryInfo.FormatBytes(totalInputBytes)} → {ArchiveEntryInfo.FormatBytes(outputBytes)})",
            totalInputBytes,
            outputBytes,
            sources.Count,
            outputPath);
    }

    private static async Task<(bool Succeeded, string Error)> RunSevenZipExtractAsync(
        string sevenZipExe,
        string archivePath,
        string targetDir,
        string? password,
        CancellationToken ct)
    {
        var pwArg = !string.IsNullOrWhiteSpace(password) ? $"\"-p{password.Replace("\"", "\\\"")}\" " : "";
        var psi = new ProcessStartInfo(sevenZipExe, $"x -y {pwArg}\"-o{targetDir}\" \"{archivePath}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi);
        if (proc is null) return (false, "Could not start 7z.exe");
        var err = await proc.StandardError.ReadToEndAsync(ct);
        _ = await proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        return proc.ExitCode == 0 ? (true, "") : (false, string.IsNullOrWhiteSpace(err) ? $"exit code {proc.ExitCode}" : err.Trim());
    }

    private static long ExtractZipNative(string archivePath, string targetDir, CancellationToken ct)
    {
        long bytes = 0;
        string fullTargetRoot = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(archivePath);
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name)) continue; // Directory entry
            var destPath = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
            if (!destPath.StartsWith(fullTargetRoot, StringComparison.OrdinalIgnoreCase))
                continue; // Zip-slip protection
            var dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            entry.ExtractToFile(destPath, overwrite: true);
            bytes += entry.Length;
        }
        return bytes;
    }

    private static long ExtractTarGzNative(string archivePath, string targetDir, CancellationToken ct)
    {
        long bytes = 0;
        string fullTargetRoot = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var fs = File.OpenRead(archivePath);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var reader = new TarReader(gz);
        while (reader.GetNextEntry() is { } entry)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.EntryType is TarEntryType.Directory) continue;
            var destPath = Path.GetFullPath(Path.Combine(targetDir, entry.Name.TrimStart('/', '\\')));
            if (!destPath.StartsWith(fullTargetRoot, StringComparison.OrdinalIgnoreCase))
                continue;
            var dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            entry.ExtractToFile(destPath, overwrite: true);
            bytes += entry.Length;
        }
        return bytes;
    }

    private static List<(string FullPath, string EntryName)> EnumerateSourceFiles(IEnumerable<string> sources, CancellationToken ct)
    {
        var result = new List<(string, string)>();
        foreach (var src in sources)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(src))
            {
                result.Add((src, Path.GetFileName(src)));
            }
            else if (Directory.Exists(src))
            {
                var rootName = new DirectoryInfo(src).Name.TrimEnd('\\', ':');
                if (string.IsNullOrWhiteSpace(rootName)) rootName = "Drive";
                var stack = new Stack<string>();
                stack.Push(src);
                while (stack.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var current = stack.Pop();
                    try
                    {
                        foreach (var file in Directory.EnumerateFiles(current))
                        {
                            var rel = Path.GetRelativePath(src, file);
                            result.Add((file, Path.Combine(rootName, rel).Replace('\\', '/')));
                        }
                        foreach (var dir in Directory.EnumerateDirectories(current))
                        {
                            var attr = File.GetAttributes(dir);
                            if ((attr & FileAttributes.ReparsePoint) != 0) continue; // Avoid symlink cycles
                            stack.Push(dir);
                        }
                    }
                    catch { }
                }
            }
        }
        return result;
    }

    private static long CalculateTotalBytes(IEnumerable<string> sources, CancellationToken ct)
    {
        long total = 0;
        foreach (var (fullPath, _) in EnumerateSourceFiles(sources, ct))
        {
            try { total += new FileInfo(fullPath).Length; } catch { }
        }
        return total;
    }

    internal static string StripArchiveExtensions(string fileName)
    {
        if (fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
            return fileName[..^7];
        return Path.GetFileNameWithoutExtension(fileName);
    }
}
