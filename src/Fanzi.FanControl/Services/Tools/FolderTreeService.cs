using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public sealed class FolderTreeNode
{
    public string Name { get; init; } = "";
    public string FullPath { get; init; } = "";
    public long SizeBytes { get; set; }
    public int FileCount { get; set; }
    public int FolderCount { get; set; }
    public DateTime LastModified { get; set; }
    public bool IsFile { get; init; }
    public double PercentOfParent { get; set; }
    public double PercentOfRoot { get; set; }
    public List<FolderTreeNode> Children { get; } = new();

    public string SizeDisplay => FormatBytes(SizeBytes);
    public string PercentText => string.Create(CultureInfo.InvariantCulture, $"{PercentOfParent:F1}%");
    public string CountsText => IsFile ? "File" : $"{FileCount:N0} files · {FolderCount:N0} folders";
    public string ModifiedText => LastModified == default ? "—" : LastModified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string BarColor => PercentOfParent switch
    {
        >= 50 => "#EF4444",
        >= 25 => "#F59E0B",
        >= 10 => "#38BDF8",
        _ => "#34D399"
    };

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F1} KB");
        if (bytes < 1024L * 1024 * 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):F1} MB");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024 * 1024):F2} GB");
    }
}

public sealed record FolderScanProgress(int FoldersScanned, int FilesScanned, long BytesFound, string CurrentPath);

public sealed record FolderTreeScanResult(
    FolderTreeNode Root,
    IReadOnlyList<FolderTreeNode> LargestFiles,
    TimeSpan Elapsed,
    int AccessDeniedCount);

/// <summary>
/// IONITY Folder-Tree (TreeSize Free Edition): fast multithreaded directory space analyzer with
/// hierarchical size bars, drill-down, largest-files leaderboard, and safe Recycle Bin cleanup.
/// </summary>
public sealed class FolderTreeService
{
    public IReadOnlyList<string> GetAvailableDrives()
    {
        try
        {
            return DriveInfo.GetDrives()
                .Where(d => d.IsReady)
                .Select(d => d.RootDirectory.FullName)
                .ToList();
        }
        catch
        {
            return new[] { @"C:\" };
        }
    }

    public async Task<FolderTreeScanResult> ScanAsync(
        string rootPath,
        IProgress<FolderScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            throw new DirectoryNotFoundException($"Directory not found: {rootPath}");

        var sw = Stopwatch.StartNew();
        int foldersScanned = 0;
        int filesScanned = 0;
        long bytesFound = 0;
        int accessDenied = 0;
        var largestFiles = new List<FolderTreeNode>(256);
        var largestLock = new object();
        long lastProgressTick = Environment.TickCount64;

        var root = await Task.Run(() => ScanDirectory(
            rootPath,
            depth: 0,
            maxTreeDepth: 6,
            ref foldersScanned,
            ref filesScanned,
            ref bytesFound,
            ref accessDenied,
            largestFiles,
            largestLock,
            () =>
            {
                long now = Environment.TickCount64;
                if (now - Volatile.Read(ref lastProgressTick) >= 120)
                {
                    Volatile.Write(ref lastProgressTick, now);
                    progress?.Report(new FolderScanProgress(foldersScanned, filesScanned, bytesFound, rootPath));
                }
            },
            ct), ct);

        ComputePercentages(root, root.SizeBytes, root.SizeBytes);

        var topFiles = largestFiles
            .OrderByDescending(f => f.SizeBytes)
            .Take(35)
            .ToList();
        foreach (var f in topFiles)
        {
            f.PercentOfRoot = root.SizeBytes > 0 ? Math.Min(100, f.SizeBytes * 100.0 / root.SizeBytes) : 0;
            f.PercentOfParent = f.PercentOfRoot;
        }

        sw.Stop();
        progress?.Report(new FolderScanProgress(foldersScanned, filesScanned, root.SizeBytes, rootPath));
        return new FolderTreeScanResult(root, topFiles, sw.Elapsed, accessDenied);
    }

    private FolderTreeNode ScanDirectory(
        string path,
        int depth,
        int maxTreeDepth,
        ref int foldersScanned,
        ref int filesScanned,
        ref long bytesFound,
        ref int accessDenied,
        List<FolderTreeNode> largestFiles,
        object largestLock,
        Action reportThrottle,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var dirInfo = new DirectoryInfo(path);
        var node = new FolderTreeNode
        {
            Name = string.IsNullOrEmpty(dirInfo.Name) ? path : dirInfo.Name,
            FullPath = path,
            LastModified = SafeGetLastWriteTime(dirInfo)
        };

        Interlocked.Increment(ref foldersScanned);
        long localBytes = 0;
        int localFiles = 0;
        int localFolders = 0;

        try
        {
            foreach (var file in dirInfo.EnumerateFiles())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    long len = file.Length;
                    localBytes += len;
                    localFiles++;
                    Interlocked.Increment(ref filesScanned);
                    Interlocked.Add(ref bytesFound, len);

                    if (len >= 5L * 1024 * 1024 || depth <= 1) // Track files >= 5 MB (or top-level files)
                    {
                        lock (largestLock)
                        {
                            if (largestFiles.Count < 150 || len > largestFiles[^1].SizeBytes)
                            {
                                largestFiles.Add(new FolderTreeNode
                                {
                                    Name = file.Name,
                                    FullPath = file.FullName,
                                    SizeBytes = len,
                                    LastModified = SafeGetLastWriteTime(file),
                                    IsFile = true
                                });
                                if (largestFiles.Count > 180)
                                {
                                    largestFiles.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
                                    largestFiles.RemoveRange(60, largestFiles.Count - 60);
                                }
                            }
                        }
                    }
                }
                catch { }
            }
        }
        catch (UnauthorizedAccessException) { Interlocked.Increment(ref accessDenied); }
        catch { }

        var subDirs = new List<DirectoryInfo>();
        try
        {
            foreach (var sub in dirInfo.EnumerateDirectories())
            {
                try
                {
                    if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue; // Prevent junction loops
                    subDirs.Add(sub);
                }
                catch { }
            }
        }
        catch (UnauthorizedAccessException) { Interlocked.Increment(ref accessDenied); }
        catch { }

        foreach (var sub in subDirs)
        {
            ct.ThrowIfCancellationRequested();
            var child = ScanDirectory(
                sub.FullName,
                depth + 1,
                maxTreeDepth,
                ref foldersScanned,
                ref filesScanned,
                ref bytesFound,
                ref accessDenied,
                largestFiles,
                largestLock,
                reportThrottle,
                ct);

            localBytes += child.SizeBytes;
            localFiles += child.FileCount;
            localFolders += 1 + child.FolderCount;
            if (depth < maxTreeDepth)
                node.Children.Add(child);
        }

        // Also keep large direct files visible inside immediate folder view
        if (depth < maxTreeDepth)
        {
            try
            {
                foreach (var file in dirInfo.EnumerateFiles().OrderByDescending(SafeLength).Take(12))
                {
                    long len = SafeLength(file);
                    if (len <= 0) continue;
                    node.Children.Add(new FolderTreeNode
                    {
                        Name = file.Name,
                        FullPath = file.FullName,
                        SizeBytes = len,
                        LastModified = SafeGetLastWriteTime(file),
                        IsFile = true
                    });
                }
            }
            catch { }
        }

        node.SizeBytes = localBytes;
        node.FileCount = localFiles;
        node.FolderCount = localFolders;
        node.Children.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));

        reportThrottle();
        return node;
    }

    private static void ComputePercentages(FolderTreeNode node, long parentBytes, long rootBytes)
    {
        node.PercentOfParent = parentBytes > 0 ? Math.Min(100.0, node.SizeBytes * 100.0 / parentBytes) : 0;
        node.PercentOfRoot = rootBytes > 0 ? Math.Min(100.0, node.SizeBytes * 100.0 / rootBytes) : 0;
        foreach (var child in node.Children)
            ComputePercentages(child, node.SizeBytes, rootBytes);
    }

    private static long SafeLength(FileInfo f)
    {
        try { return f.Length; } catch { return 0; }
    }

    private static DateTime SafeGetLastWriteTime(FileSystemInfo fsi)
    {
        try { return fsi.LastWriteTime; } catch { return default; }
    }

    public static void OpenInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    public static (bool Succeeded, string Message) SendToRecycleBin(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
            return (false, "Path does not exist.");

        // Protect drive roots and Windows system directory
        var full = Path.GetFullPath(path).TrimEnd('\\');
        if (full.Length <= 3 || full.Equals(@"C:\Windows", StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(@"C:\Windows\", StringComparison.OrdinalIgnoreCase))
            return (false, "Protected system path cannot be deleted from Folder-Tree.");

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var shf = new SHFILEOPSTRUCT
                {
                    wFunc = FO_DELETE,
                    pFrom = full + "\0\0",
                    fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT
                };
                int res = SHFileOperation(ref shf);
                return res == 0
                    ? (true, $"Moved '{Path.GetFileName(full)}' to Recycle Bin.")
                    : (false, $"Recycle Bin operation returned code {res}.");
            }
            return (false, "Recycle Bin requires Windows.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not recycle: {ex.Message}");
        }
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT fileOp);
}
