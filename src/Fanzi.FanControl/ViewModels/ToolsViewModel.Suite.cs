using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Tools;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v4.9.0 IONITY Tools Power Suite partial for <see cref="ToolsViewModel"/>:
/// 1) OS Diagnostics &amp; Auto-Fix
/// 2) Folder-Tree (IONITY TreeSize Free Edition)
/// 3) 7-Zip &amp; Advanced Archive Studio (multi-archive batch unzip + advanced zip)
/// 4) Format Master (IONITY Rufus Edition)
/// 5) Capture &amp; Display Studio (Screenshot, Clipboard, Screen Recording, Wallpaper Rotate, Screensaver)
/// 6) BIOS, UEFI, TPM 2.0 &amp; Firmware Control Deck
/// </summary>
public sealed partial class ToolsViewModel
{
    private readonly OsDiagnosticsService _osDiag = new();
    private readonly FolderTreeService _folderTree = new();
    private readonly ArchiveStudioService _archive = new();
    private readonly FormatMasterService _formatMaster = new();
    private readonly CaptureDisplayService _captureDisplay = new();
    private readonly BiosFirmwareService _bios = new();
    private readonly UsbDebugService _usbDebug = new();
    private readonly SafeModeBootService _safeMode = new();
    private readonly SystemControlHubService _toolsSysHub = new();

    public IReadOnlyList<string> ToolsSectionDropdownOptions { get; } = new[]
    {
        "0 · Drivers & Disk Maintenance",
        "1 · OS Diagnostics & Auto-Fix",
        "2 · Folder-Tree (TreeSize)",
        "3 · 7-Zip Multi-Archive Studio",
        "4 · Format Master (USB / ISO)",
        "5 · Capture, Screenshots & Screens",
        "6 · BIOS, UEFI & TPM 2.0",
        "7 · USB Port Debugger",
        "8 · Safe Mode Boot Manager",
        "9 · Support Readout & Specs",
        "10 · BSOD & Crash Analyzer",
        "11 · App Master & Startup",
        "12 · Security & Battery Health",
        "13 · Native Clipboard & Live Viewer",
        "14 · Screen Resolution & Windows DPI Scale",
        "15 · Mobile, Safe Vault, BLE & Antivirus Hub"
    };

    private CancellationTokenSource? _suiteCts;
    private System.Timers.Timer? _wallpaperTimer;
    private List<string> _rotationImages = new();
    private int _rotationIndex;

    // ── Sub-Tab Navigation inside Tools ──────────────────────────────────────
    // 0=System & Drivers, 1=OS Diagnostics, 2=Folder-Tree, 3=7-Zip Studio,
    // 4=Format Master, 5=Capture & Display, 6=BIOS & Firmware
    [ObservableProperty] private int _toolsSectionIndex;

    public bool IsSystemSection => ToolsSectionIndex == 0;
    public bool IsDiagnosticsSection => ToolsSectionIndex == 1;
    public bool IsFolderTreeSection => ToolsSectionIndex == 2;
    public bool IsArchiveSection => ToolsSectionIndex == 3;
    public bool IsFormatMasterSection => ToolsSectionIndex == 4;
    public bool IsCaptureDisplaySection => ToolsSectionIndex == 5;
    public bool IsBiosSection => ToolsSectionIndex == 6;
    public bool IsUsbDebugSection => ToolsSectionIndex == 7;
    public bool IsSafeModeSection => ToolsSectionIndex == 8;
    public bool IsSupportReadoutSection => ToolsSectionIndex == 9;
    public bool IsBsodSection => ToolsSectionIndex == 10;
    public bool IsAppMasterSection => ToolsSectionIndex == 11;
    public bool IsSecurityBenchSection => ToolsSectionIndex == 12;
    public bool IsClipboardSection => ToolsSectionIndex == 13;
    public bool IsResolutionSection => ToolsSectionIndex == 14;
    public bool IsOmniHubSection => ToolsSectionIndex == 15;

    partial void OnToolsSectionIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsSystemSection));
        OnPropertyChanged(nameof(IsDiagnosticsSection));
        OnPropertyChanged(nameof(IsFolderTreeSection));
        OnPropertyChanged(nameof(IsArchiveSection));
        OnPropertyChanged(nameof(IsFormatMasterSection));
        OnPropertyChanged(nameof(IsCaptureDisplaySection));
        OnPropertyChanged(nameof(IsBiosSection));
        OnPropertyChanged(nameof(IsUsbDebugSection));
        OnPropertyChanged(nameof(IsSafeModeSection));
        OnPropertyChanged(nameof(IsSupportReadoutSection));
        OnPropertyChanged(nameof(IsBsodSection));
        OnPropertyChanged(nameof(IsAppMasterSection));
        OnPropertyChanged(nameof(IsSecurityBenchSection));
        OnPropertyChanged(nameof(IsClipboardSection));
        OnPropertyChanged(nameof(IsResolutionSection));
        OnPropertyChanged(nameof(IsOmniHubSection));

        if (value == 2 && FolderTreeDrives.Count == 0) InitFolderTreeDrives();
        if (value == 3) RefreshArchiveEnvironment();
        if (value == 4 && RemovableDrives.Count == 0) _ = RefreshRemovableDrivesAsync();
        if (value == 5 && Screensavers.Count == 0) LoadCaptureAndDisplayState();
        if (value == 6 && BiosSettings.Count == 0) _ = LoadBiosSnapshotAsync();
        if (value == 7 && UsbDevices.Count == 0) _ = ScanUsbDevicesAsync();
        if (value == 8) _ = RefreshSafeModeStatusAsync();
        if (value == 9 && SupportSpecRows.Count == 0) _ = CollectSupportReadoutAsync();
        if (value == 10 && CrashEntries.Count == 0) _ = AnalyzeBsodAndCrashesAsync();
        if (value == 11 && StartupEntries.Count == 0) RefreshAppMaster();
        if (value == 12 && SecurityChecks.Count == 0) { _ = InspectWindowsSecurityAsync(); _ = CheckBatteryAndHardwareFaultsAsync(); }
        if (value == 13) RefreshToolsClipboard();
        if (value == 14 && ToolsDisplayModes.Count == 0) LoadToolsDisplay();
    }

    [RelayCommand]
    private void SelectToolsSection(string indexStr)
    {
        if (int.TryParse(indexStr, out int idx))
            ToolsSectionIndex = idx;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 1. OS DIAGNOSTICS & AUTO-FIX STUDIO
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<OsDiagnosticIssue> DiagnosticIssues { get; } = new();
    [ObservableProperty] private bool _isDiagnosticsRunning;
    [ObservableProperty] private string _diagnosticsStatus = "Click 'Run Full OS Diagnostics' to scan Windows Event Logs, DISM, NTFS, services, BSOD dumps, and startup load.";
    [ObservableProperty] private string _osHealthGrade = "READY";
    [ObservableProperty] private string _osHealthColor = "#38BDF8";
    [ObservableProperty] private int _osHealthScore = 100;
    [ObservableProperty] private int _knownFixableCount;
    [ObservableProperty] private int _unknownManualCount;

    [RelayCommand]
    private async Task RunOsDiagnosticsAsync()
    {
        if (IsDiagnosticsRunning) return;
        IsDiagnosticsRunning = true;
        Log("");
        Log($"▶ OS Diagnostics Scan   {DateTime.Now:HH:mm:ss}");
        try
        {
            var progress = new Progress<string>(s => { DiagnosticsStatus = s; Log("  " + s); });
            var report = await _osDiag.RunFullDiagnosticsAsync(progress, _lifetime.Token);
            DiagnosticIssues.Clear();
            foreach (var issue in report.Issues) DiagnosticIssues.Add(issue);
            OsHealthScore = report.HealthScore;
            OsHealthGrade = $"{report.HealthGrade} ({report.HealthScore}/100)";
            OsHealthColor = report.HealthColor;
            KnownFixableCount = report.KnownAutoFixCount;
            UnknownManualCount = report.UnknownManualCount;
            DiagnosticsStatus = $"Scanned {report.Issues.Count} check(s) at {report.ScannedAt:HH:mm:ss} — {report.KnownAutoFixCount} known auto-fixable, {report.UnknownManualCount} manual review.";
            Log("  ✓ " + DiagnosticsStatus);
        }
        catch (Exception ex)
        {
            DiagnosticsStatus = $"Diagnostics failed: {ex.Message}";
            Log("  ✕ " + DiagnosticsStatus);
        }
        finally
        {
            IsDiagnosticsRunning = false;
        }
    }

    [RelayCommand]
    private async Task AutoFixSingleIssueAsync(OsDiagnosticIssue? issue)
    {
        if (issue is null || IsDiagnosticsRunning) return;
        IsDiagnosticsRunning = true;
        Log($"▶ Auto-Fix: {issue.Title}");
        try
        {
            if (issue.Id == "startup-bloat")
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("taskmgr.exe", "/0 /startup") { UseShellExecute = true }); } catch { }
            }
            var progress = new Progress<string>(s => { DiagnosticsStatus = s; Log("  " + s); });
            var res = await _osDiag.AutoFixIssueAsync(issue, progress, _lifetime.Token);
            DiagnosticsStatus = res.Summary;
            Log((res.Succeeded ? "  ✓ " : "  ⚠ ") + res.Summary);
            if (res.Succeeded) await Task.Delay(300);
        }
        finally
        {
            IsDiagnosticsRunning = false;
        }
    }

    [RelayCommand]
    private async Task AutoFixAllKnownIssuesAsync()
    {
        if (IsDiagnosticsRunning || DiagnosticIssues.Count == 0) return;
        IsDiagnosticsRunning = true;
        Log("▶ Auto-Fix All Known Windows Issues");
        try
        {
            var progress = new Progress<string>(s => { DiagnosticsStatus = s; Log("  " + s); });
            var res = await _osDiag.AutoFixAllKnownAsync(DiagnosticIssues.ToList(), progress, _lifetime.Token);
            DiagnosticsStatus = res.Summary;
            Log((res.Succeeded ? "  ✓ " : "  ⚠ ") + res.Summary);
        }
        finally
        {
            IsDiagnosticsRunning = false;
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 2. FOLDER-TREE (IONITY TREESIZE FREE EDITION)
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<string> FolderTreeDrives { get; } = new();
    public ObservableCollection<FolderTreeNode> FolderTreeEntries { get; } = new();
    public ObservableCollection<FolderTreeNode> LargestFiles { get; } = new();
    private readonly Stack<FolderTreeNode> _folderHistory = new();
    private FolderTreeNode? _currentFolderNode;

    [ObservableProperty] private string _folderTreePath = @"C:\Users";
    [ObservableProperty] private bool _isFolderTreeScanning;
    [ObservableProperty] private string _folderTreeStatus = "Select any drive or folder and click 'Scan Folder-Tree' to map exact storage usage.";
    [ObservableProperty] private string _folderTreeBreadcrumb = "—";
    [ObservableProperty] private string _folderTreeTotalSize = "0 B";
    [ObservableProperty] private bool _canNavigateFolderUp;

    private void InitFolderTreeDrives()
    {
        FolderTreeDrives.Clear();
        foreach (var d in _folderTree.GetAvailableDrives()) FolderTreeDrives.Add(d);
    }

    [RelayCommand]
    private void SelectFolderTreeDrive(string? drive)
    {
        if (!string.IsNullOrWhiteSpace(drive))
        {
            FolderTreePath = drive;
            _ = ScanFolderTreeAsync();
        }
    }

    [RelayCommand]
    private async Task BrowseFolderTreeAsync(Control? anchor)
    {
        if (TopLevel.GetTopLevel(anchor) is not { StorageProvider: { } sp }) return;
        var picked = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Select folder to scan in Folder-Tree", AllowMultiple = false });
        var path = picked.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            FolderTreePath = path;
            await ScanFolderTreeAsync();
        }
    }

    [RelayCommand]
    private async Task ScanFolderTreeAsync()
    {
        if (IsFolderTreeScanning) return;
        if (string.IsNullOrWhiteSpace(FolderTreePath) || !Directory.Exists(FolderTreePath))
        {
            FolderTreeStatus = "Enter or browse to an existing drive or folder path.";
            return;
        }

        IsFolderTreeScanning = true;
        _suiteCts?.Cancel();
        _suiteCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        Log($"▶ Folder-Tree Scan: {FolderTreePath}");
        try
        {
            var progress = new Progress<FolderScanProgress>(p =>
            {
                FolderTreeStatus = $"Scanning… {p.FoldersScanned:N0} folders · {p.FilesScanned:N0} files · {FolderTreeNode.FormatBytes(p.BytesFound)}";
            });
            var result = await _folderTree.ScanAsync(FolderTreePath, progress, _suiteCts.Token);
            _folderHistory.Clear();
            DisplayFolderNode(result.Root);

            LargestFiles.Clear();
            foreach (var f in result.LargestFiles) LargestFiles.Add(f);

            FolderTreeStatus = $"Scanned {result.Root.FullPath}: {result.Root.SizeDisplay} across {result.Root.FileCount:N0} files & {result.Root.FolderCount:N0} folders in {result.Elapsed.TotalSeconds:F1}s"
                + (result.AccessDeniedCount > 0 ? $" ({result.AccessDeniedCount} protected system folders skipped)" : "");
            Log("  ✓ " + FolderTreeStatus);
        }
        catch (OperationCanceledException)
        {
            FolderTreeStatus = "Folder-Tree scan cancelled.";
        }
        catch (Exception ex)
        {
            FolderTreeStatus = $"Scan failed: {ex.Message}";
            Log("  ✕ " + FolderTreeStatus);
        }
        finally
        {
            IsFolderTreeScanning = false;
        }
    }

    private void DisplayFolderNode(FolderTreeNode node)
    {
        _currentFolderNode = node;
        FolderTreeBreadcrumb = node.FullPath;
        FolderTreeTotalSize = $"{node.SizeDisplay} ({node.CountsText})";
        CanNavigateFolderUp = _folderHistory.Count > 0;

        FolderTreeEntries.Clear();
        foreach (var child in node.Children.Take(120))
            FolderTreeEntries.Add(child);
    }

    [RelayCommand]
    private void DrillDownFolder(FolderTreeNode? node)
    {
        if (node is null) return;
        if (node.IsFile)
        {
            FolderTreeService.OpenInExplorer(node.FullPath);
            return;
        }
        if (_currentFolderNode is not null) _folderHistory.Push(_currentFolderNode);
        DisplayFolderNode(node);
    }

    [RelayCommand]
    private void NavigateFolderUp()
    {
        if (_folderHistory.Count == 0) return;
        DisplayFolderNode(_folderHistory.Pop());
    }

    [RelayCommand]
    private void OpenFolderTreeItem(FolderTreeNode? node)
    {
        if (node is not null) FolderTreeService.OpenInExplorer(node.FullPath);
    }

    [RelayCommand]
    private void RecycleFolderTreeItem(FolderTreeNode? node)
    {
        if (node is null) return;
        var (ok, msg) = FolderTreeService.SendToRecycleBin(node.FullPath);
        FolderTreeStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
        if (ok)
        {
            FolderTreeEntries.Remove(node);
            LargestFiles.Remove(node);
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 3. 7-ZIP & ADVANCED ARCHIVE STUDIO
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<string> ArchiveCompressSources { get; } = new();
    public ObservableCollection<string> BatchUnzipArchives { get; } = new();
    public ObservableCollection<ArchiveEntryInfo> InspectedArchiveEntries { get; } = new();

    public IReadOnlyList<string> ArchiveFormats { get; } = new[] { "ZIP (Universal)", "7Z (LZMA2 Ultra)", "TAR.GZ (Linux/Web)" };
    public IReadOnlyList<string> ArchivePresets { get; } = new[] { "Store (Fastest)", "Fast", "Normal", "Optimal", "Ultra (Smallest)" };
    public IReadOnlyList<string> ArchiveSplitSizes { get; } = new[] { "None", "100M", "700M", "4096M" };

    [ObservableProperty] private string _archiveEngineStatus = "Native ZIP & TAR.GZ engine ready.";
    [ObservableProperty] private string _archiveSourceInput = "";
    [ObservableProperty] private string _archiveOutputPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "IONITY-Archive.zip");
    [ObservableProperty] private int _selectedArchiveFormatIndex;
    [ObservableProperty] private int _selectedArchivePresetIndex = 3; // Optimal
    [ObservableProperty] private int _selectedSplitSizeIndex;
    [ObservableProperty] private string _archivePassword = "";
    [ObservableProperty] private string _unzipDestinationDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "IONITY-Extracted");
    [ObservableProperty] private bool _unzipSubfolderPerArchive = true;
    [ObservableProperty] private bool _isArchiveBusy;
    [ObservableProperty] private double _archiveProgressPercent;
    [ObservableProperty] private string _archiveStatus = "Add HDD folders/files to compress, or queue multiple archives for 1-click batch unzip.";

    private void RefreshArchiveEnvironment()
    {
        var exe = _archive.FindSevenZipExecutable();
        ArchiveEngineStatus = exe is not null
            ? $"✓ 7-Zip Engine Detected ({exe}) — Full .7z LZMA2, AES-256, Split Volumes & Multi-Format Extract enabled."
            : "Native .NET ZIP / TAR.GZ engine active. (Install 7-Zip for .7z LZMA2, AES-256 password & .rar extraction.)";
    }

    [RelayCommand]
    private void AddArchiveSourcePath()
    {
        var p = ArchiveSourceInput.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(p) || (!File.Exists(p) && !Directory.Exists(p)))
        {
            ArchiveStatus = "Enter a valid existing file, folder, or HDD path.";
            return;
        }
        if (!ArchiveCompressSources.Contains(p, StringComparer.OrdinalIgnoreCase))
            ArchiveCompressSources.Add(p);
        ArchiveSourceInput = "";
        ArchiveStatus = $"{ArchiveCompressSources.Count} source(s) queued for compression.";
    }

    [RelayCommand]
    private async Task PickArchiveFolderAsync(Control? anchor)
    {
        if (TopLevel.GetTopLevel(anchor) is not { StorageProvider: { } sp }) return;
        var picked = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Add folder or HDD section to archive", AllowMultiple = true });
        foreach (var item in picked)
        {
            var p = item.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(p) && !ArchiveCompressSources.Contains(p, StringComparer.OrdinalIgnoreCase))
                ArchiveCompressSources.Add(p);
        }
        ArchiveStatus = $"{ArchiveCompressSources.Count} source(s) queued for compression.";
    }

    [RelayCommand]
    private void ClearArchiveSources()
    {
        ArchiveCompressSources.Clear();
        ArchiveStatus = "Compression queue cleared.";
    }

    [RelayCommand]
    private async Task CompressArchiveAsync()
    {
        if (IsArchiveBusy) return;
        if (ArchiveCompressSources.Count == 0 && !string.IsNullOrWhiteSpace(ArchiveSourceInput))
            AddArchiveSourcePath();

        if (ArchiveCompressSources.Count == 0)
        {
            ArchiveStatus = "Add at least one folder or file first.";
            return;
        }

        var fmt = SelectedArchiveFormatIndex switch { 1 => ArchiveFormat.SevenZip, 2 => ArchiveFormat.TarGz, _ => ArchiveFormat.Zip };
        var preset = SelectedArchivePresetIndex switch
        {
            0 => ArchiveCompressionPreset.Store,
            1 => ArchiveCompressionPreset.Fast,
            2 => ArchiveCompressionPreset.Normal,
            4 => ArchiveCompressionPreset.Ultra,
            _ => ArchiveCompressionPreset.Optimal
        };

        // Ensure extension matches chosen format
        var outPath = ArchiveOutputPath.Trim();
        var wantedExt = fmt switch { ArchiveFormat.SevenZip => ".7z", ArchiveFormat.TarGz => ".tar.gz", _ => ".zip" };
        if (!outPath.EndsWith(wantedExt, StringComparison.OrdinalIgnoreCase))
        {
            outPath = Path.ChangeExtension(outPath, null) + wantedExt;
            ArchiveOutputPath = outPath;
        }

        IsArchiveBusy = true;
        ArchiveProgressPercent = 0;
        Log($"▶ Archive Studio Compress → {outPath} ({fmt}, {preset})");
        try
        {
            var progress = new Progress<ArchiveProgress>(p => { ArchiveProgressPercent = p.Percent; ArchiveStatus = p.Status; });
            var split = ArchiveSplitSizes[Math.Clamp(SelectedSplitSizeIndex, 0, ArchiveSplitSizes.Count - 1)];
            var res = await _archive.CompressAsync(ArchiveCompressSources.ToList(), outPath, fmt, preset, ArchivePassword, split, progress, _lifetime.Token);
            ArchiveStatus = $"{res.Summary} ({res.SavedBadge})";
            Log((res.Succeeded ? "  ✓ " : "  ✕ ") + ArchiveStatus);
        }
        catch (Exception ex)
        {
            ArchiveStatus = $"Compression error: {ex.Message}";
            Log("  ✕ " + ArchiveStatus);
        }
        finally
        {
            IsArchiveBusy = false;
        }
    }

    [RelayCommand]
    private async Task PickMultipleArchivesToUnzipAsync(Control? anchor)
    {
        if (TopLevel.GetTopLevel(anchor) is not { StorageProvider: { } sp }) return;
        var picked = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select one or multiple archives to unzip",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Archives") { Patterns = new[] { "*.zip", "*.7z", "*.tar.gz", "*.tgz", "*.rar", "*.tar", "*.gz", "*.xz" } },
                FilePickerFileTypes.All
            }
        });

        foreach (var item in picked)
        {
            var p = item.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(p) && !BatchUnzipArchives.Contains(p, StringComparer.OrdinalIgnoreCase))
                BatchUnzipArchives.Add(p);
        }
        ArchiveStatus = $"{BatchUnzipArchives.Count} archive(s) queued for batch extraction.";

        if (BatchUnzipArchives.Count > 0)
        {
            var entries = await _archive.InspectArchiveAsync(BatchUnzipArchives[0], _lifetime.Token);
            InspectedArchiveEntries.Clear();
            foreach (var e in entries.Take(60)) InspectedArchiveEntries.Add(e);
        }
    }

    [RelayCommand]
    private void ClearBatchUnzipList()
    {
        BatchUnzipArchives.Clear();
        InspectedArchiveEntries.Clear();
    }

    [RelayCommand]
    private async Task ExtractMultipleArchivesAsync()
    {
        if (IsArchiveBusy) return;
        if (BatchUnzipArchives.Count == 0)
        {
            ArchiveStatus = "Pick one or more archives to extract first.";
            return;
        }

        IsArchiveBusy = true;
        ArchiveProgressPercent = 0;
        Log($"▶ Batch Unzip ({BatchUnzipArchives.Count} archive(s)) → {UnzipDestinationDir}");
        try
        {
            var progress = new Progress<ArchiveProgress>(p => { ArchiveProgressPercent = p.Percent; ArchiveStatus = p.Status; });
            var res = await _archive.ExtractMultipleAsync(BatchUnzipArchives.ToList(), UnzipDestinationDir, UnzipSubfolderPerArchive, ArchivePassword, progress, _lifetime.Token);
            ArchiveStatus = res.Summary;
            Log((res.Succeeded ? "  ✓ " : "  ✕ ") + res.Summary);
        }
        catch (Exception ex)
        {
            ArchiveStatus = $"Extraction error: {ex.Message}";
            Log("  ✕ " + ArchiveStatus);
        }
        finally
        {
            IsArchiveBusy = false;
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 4. FORMAT MASTER (IONITY RUFUS EDITION)
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<RemovableDriveInfo> RemovableDrives { get; } = new();
    public IReadOnlyList<string> FormatFileSystems { get; } = new[] { "NTFS", "FAT32", "exFAT" };
    public IReadOnlyList<string> FormatPartitionSchemes { get; } = new[] { "GPT (UEFI)", "MBR (BIOS or UEFI)" };
    public IReadOnlyList<string> FormatClusterSizes { get; } = new[] { "Default", "4096", "8192", "16384", "32768", "65536" };

    [ObservableProperty] private RemovableDriveInfo? _selectedRemovableDrive;
    [ObservableProperty] private string _formatVolumeLabel = "IONITY_BOOT";
    [ObservableProperty] private int _selectedFormatFsIndex;
    [ObservableProperty] private int _selectedPartitionSchemeIndex;
    [ObservableProperty] private int _selectedClusterSizeIndex;
    [ObservableProperty] private bool _formatQuick = true;
    [ObservableProperty] private string _formatIsoPath = "";
    [ObservableProperty] private bool _formatConfirmArmed;
    [ObservableProperty] private bool _isFormatBusy;
    [ObservableProperty] private double _formatProgressPercent;
    [ObservableProperty] private string _formatStatus = "Insert a removable USB flash drive. Internal & Windows OS disks are permanently locked out for safety.";

    [RelayCommand]
    private async Task RefreshRemovableDrivesAsync()
    {
        FormatStatus = "Scanning removable USB drives...";
        var drives = await _formatMaster.ListRemovableDrivesAsync(_lifetime.Token);
        RemovableDrives.Clear();
        foreach (var d in drives) RemovableDrives.Add(d);
        SelectedRemovableDrive = RemovableDrives.FirstOrDefault();
        FormatStatus = drives.Count > 0
            ? $"Found {drives.Count} removable USB drive(s). OS/internal disks are excluded for safety."
            : "No removable USB drives detected. Plug in a USB stick and click Refresh.";
    }

    [RelayCommand]
    private async Task PickFormatIsoAsync(Control? anchor)
    {
        if (TopLevel.GetTopLevel(anchor) is not { StorageProvider: { } sp }) return;
        var picked = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Bootable ISO Image (Optional)",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("ISO Images") { Patterns = new[] { "*.iso" } },
                FilePickerFileTypes.All
            }
        });
        var path = picked.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            FormatIsoPath = path;
            FormatStatus = $"ISO selected: {Path.GetFileName(path)} ({FolderTreeNode.FormatBytes(new FileInfo(path).Length)})";
        }
    }

    [RelayCommand]
    private void ClearFormatIso() => FormatIsoPath = "";

    [RelayCommand]
    private void RequestFormatMasterStart()
    {
        if (SelectedRemovableDrive is null)
        {
            FormatStatus = "Select a removable USB drive first.";
            return;
        }
        var req = BuildFormatRequest();
        var (valid, warn) = FormatMasterService.ValidateRequest(req);
        if (!valid)
        {
            FormatStatus = warn;
            return;
        }
        FormatConfirmArmed = true;
        FormatStatus = $"⚠ FINAL CONFIRMATION: ALL DATA on {SelectedRemovableDrive.DisplayLabel} will be permanently erased! " + warn;
    }

    [RelayCommand]
    private void CancelFormatMaster()
    {
        FormatConfirmArmed = false;
        FormatStatus = "Format cancelled — no disk was modified.";
    }

    [RelayCommand]
    private async Task ExecuteFormatMasterConfirmedAsync()
    {
        if (IsFormatBusy || SelectedRemovableDrive is null) return;
        FormatConfirmArmed = false;
        IsFormatBusy = true;
        FormatProgressPercent = 0;
        var req = BuildFormatRequest();
        Log($"▶ Format Master: {req.TargetDisk.DisplayLabel} → {req.FileSystem} ({req.PartitionScheme})");
        try
        {
            var progress = new Progress<FormatMasterProgress>(p => { FormatProgressPercent = p.Percent; FormatStatus = p.Status; Log("  " + p.Status); });
            var res = await _formatMaster.ExecuteFormatAsync(req, progress, _lifetime.Token);
            FormatStatus = res.Summary;
            Log((res.Succeeded ? "  ✓ " : "  ✕ ") + res.Summary);
            if (res.Succeeded) await RefreshRemovableDrivesAsync();
        }
        finally
        {
            IsFormatBusy = false;
        }
    }

    private FormatMasterRequest BuildFormatRequest()
    {
        string fs = FormatFileSystems[Math.Clamp(SelectedFormatFsIndex, 0, FormatFileSystems.Count - 1)];
        string scheme = SelectedPartitionSchemeIndex == 1 ? "MBR" : "GPT";
        string cluster = FormatClusterSizes[Math.Clamp(SelectedClusterSizeIndex, 0, FormatClusterSizes.Count - 1)];
        return new FormatMasterRequest(
            SelectedRemovableDrive!,
            FormatVolumeLabel,
            fs,
            scheme,
            cluster,
            FormatQuick,
            string.IsNullOrWhiteSpace(FormatIsoPath) ? null : FormatIsoPath.Trim());
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 5. CAPTURE, CLIPBOARD, SCREEN RECORDING, WALLPAPER & SCREENSAVER STUDIO
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<ScreensaverItem> Screensavers { get; } = new();
    public IReadOnlyList<string> WallpaperFitModes { get; } = new[] { "Fill", "Fit", "Stretch", "Tile", "Center", "Span" };

    [ObservableProperty] private string _screenshotsFolder = "";
    [ObservableProperty] private string _captureStatus = "Manage Windows Screenshots location, instant capture, clipboard, and screen recording.";
    [ObservableProperty] private string _capturesVideoFolder = "";
    [ObservableProperty] private bool _gameDvrEnabled = true;
    [ObservableProperty] private bool _recordAudioEnabled = true;
    [ObservableProperty] private bool _record60Fps = true;
    [ObservableProperty] private bool _recordHighBitrate = true;

    [ObservableProperty] private string _wallpaperImagePath = "";
    [ObservableProperty] private int _selectedWallpaperFitIndex;
    [ObservableProperty] private string _wallpaperRotateFolder = "";
    [ObservableProperty] private int _wallpaperRotateMinutes = 15;
    [ObservableProperty] private bool _isWallpaperRotating;
    [ObservableProperty] private string _displayStatus = "Pick a wallpaper, rotate backgrounds from a folder, or configure Windows screensavers.";

    [ObservableProperty] private ScreensaverItem? _selectedScreensaver;
    [ObservableProperty] private int _screensaverTimeoutMinutes = 10;
    [ObservableProperty] private bool _screensaverRequireLock;

    private void LoadCaptureAndDisplayState()
    {
        if (!OperatingSystem.IsWindows()) return;
        ScreenshotsFolder = _captureDisplay.GetScreenshotsFolder();
        var rec = _captureDisplay.GetScreenRecordingConfig();
        CapturesVideoFolder = rec.CapturesFolder;
        GameDvrEnabled = rec.GameDvrEnabled;
        RecordAudioEnabled = rec.CaptureAudio;
        Record60Fps = rec.HighFps60;
        RecordHighBitrate = rec.HighBitrate;

        WallpaperImagePath = _captureDisplay.GetCurrentWallpaper();
        if (string.IsNullOrWhiteSpace(WallpaperRotateFolder))
            WallpaperRotateFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

        Screensavers.Clear();
        foreach (var scr in _captureDisplay.ListInstalledScreensavers()) Screensavers.Add(scr);
        var scrCfg = _captureDisplay.GetScreensaverConfig();
        SelectedScreensaver = Screensavers.FirstOrDefault(s => s.FullPath.Equals(scrCfg.CurrentPath, StringComparison.OrdinalIgnoreCase)) ?? Screensavers.FirstOrDefault();
        ScreensaverTimeoutMinutes = scrCfg.TimeoutMinutes;
        ScreensaverRequireLock = scrCfg.RequirePasswordOnResume;
    }

    [RelayCommand]
    private void ClearClipboardNow()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (ok, msg) = _captureDisplay.ClearClipboard();
        CaptureStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
    }

    [RelayCommand]
    private void TakeInstantScreenshot()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (ok, msg, path) = _captureDisplay.CaptureScreenshot(ScreenshotsFolder);
        CaptureStatus = msg;
        Log((ok ? "  ✓ " : "  ✕ ") + msg);
    }

    [RelayCommand]
    private async Task BrowseScreenshotsFolderAsync(Control? anchor)
    {
        if (TopLevel.GetTopLevel(anchor) is not { StorageProvider: { } sp }) return;
        var picked = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose Windows Screenshots folder", AllowMultiple = false });
        var p = picked.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(p)) ScreenshotsFolder = p;
    }

    [RelayCommand]
    private void SaveScreenshotsFolder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (ok, msg) = _captureDisplay.SetScreenshotsFolder(ScreenshotsFolder);
        CaptureStatus = msg;
        Log((ok ? "  ✓ " : "  ✕ ") + msg);
    }

    [RelayCommand]
    private void OpenScreenshotsFolder()
    {
        if (!string.IsNullOrWhiteSpace(ScreenshotsFolder)) FolderTreeService.OpenInExplorer(ScreenshotsFolder);
    }

    [RelayCommand]
    private void SaveScreenRecordingSettings()
    {
        if (!OperatingSystem.IsWindows()) return;
        var cfg = new ScreenRecordingConfig(CapturesVideoFolder, GameDvrEnabled, RecordAudioEnabled, Record60Fps, RecordHighBitrate);
        var (ok, msg) = _captureDisplay.SaveScreenRecordingConfig(cfg);
        CaptureStatus = msg;
        Log((ok ? "  ✓ " : "  ✕ ") + msg);
    }

    [RelayCommand] private void LaunchSnippingTool() => CaptureDisplayService.LaunchSnippingTool();
    [RelayCommand] private void LaunchGameBarRecorder() => CaptureDisplayService.LaunchGameBarRecorder();
    [RelayCommand] private void OpenWindowsCaptureSettings() => CaptureDisplayService.OpenWindowsCaptureSettings();
    [RelayCommand] private void OpenWindowsDisplaySettings() => CaptureDisplayService.OpenWindowsDisplaySettings();
    [RelayCommand] private void OpenWindowsNightLight() => CaptureDisplayService.OpenWindowsNightLightSettings();

    [RelayCommand]
    private async Task PickWallpaperImageAsync(Control? anchor)
    {
        if (TopLevel.GetTopLevel(anchor) is not { StorageProvider: { } sp }) return;
        var picked = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose Desktop Wallpaper Image",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Images") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp" } }
            }
        });
        var p = picked.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(p)) WallpaperImagePath = p;
    }

    [RelayCommand]
    private void ApplyWallpaperNow()
    {
        if (!OperatingSystem.IsWindows()) return;
        var mode = (WallpaperFitMode)Math.Clamp(SelectedWallpaperFitIndex, 0, 5);
        var (ok, msg) = _captureDisplay.SetWallpaper(WallpaperImagePath, mode);
        DisplayStatus = msg;
        Log((ok ? "  ✓ " : "  ✕ ") + msg);
    }

    [RelayCommand]
    private async Task PickWallpaperRotateFolderAsync(Control? anchor)
    {
        if (TopLevel.GetTopLevel(anchor) is not { StorageProvider: { } sp }) return;
        var picked = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Select Wallpaper Rotation Folder", AllowMultiple = false });
        var p = picked.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(p)) WallpaperRotateFolder = p;
    }

    [RelayCommand]
    private void ToggleWallpaperRotation()
    {
        if (!OperatingSystem.IsWindows()) return;
        if (IsWallpaperRotating)
        {
            _wallpaperTimer?.Stop();
            _wallpaperTimer?.Dispose();
            _wallpaperTimer = null;
            IsWallpaperRotating = false;
            DisplayStatus = "Wallpaper folder auto-rotation stopped.";
            return;
        }

        _rotationImages = _captureDisplay.ListImagesInFolder(WallpaperRotateFolder).ToList();
        if (_rotationImages.Count == 0)
        {
            DisplayStatus = "No .png/.jpg/.bmp/.webp images found in that folder.";
            return;
        }

        _rotationIndex = 0;
        RotateNextWallpaper();

        int mins = Math.Clamp(WallpaperRotateMinutes, 1, 1440);
        _wallpaperTimer = new System.Timers.Timer(mins * 60_000.0) { AutoReset = true };
        _wallpaperTimer.Elapsed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(RotateNextWallpaper);
        _wallpaperTimer.Start();
        IsWallpaperRotating = true;
        DisplayStatus = $"Auto-rotating {_rotationImages.Count} wallpaper(s) every {mins} min from {WallpaperRotateFolder}.";
    }

    [RelayCommand]
    private void RotateNextWallpaper()
    {
        if (!OperatingSystem.IsWindows()) return;
        if (_rotationImages.Count == 0)
            _rotationImages = _captureDisplay.ListImagesInFolder(WallpaperRotateFolder).ToList();
        if (_rotationImages.Count == 0)
        {
            DisplayStatus = "No images found in rotation folder.";
            return;
        }

        var next = _rotationImages[_rotationIndex % _rotationImages.Count];
        _rotationIndex = (_rotationIndex + 1) % _rotationImages.Count;
        WallpaperImagePath = next;
        var mode = (WallpaperFitMode)Math.Clamp(SelectedWallpaperFitIndex, 0, 5);
        var (_, msg) = _captureDisplay.SetWallpaper(next, mode);
        DisplayStatus = msg;
    }

    [RelayCommand]
    private void ApplyScreensaverNow()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (ok, msg) = _captureDisplay.ApplyScreensaver(SelectedScreensaver?.FullPath, ScreensaverTimeoutMinutes, ScreensaverRequireLock);
        DisplayStatus = msg;
        Log((ok ? "  ✓ " : "  ✕ ") + msg);
    }

    [RelayCommand]
    private void PreviewScreensaverNow()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (_, msg) = CaptureDisplayService.PreviewScreensaver(SelectedScreensaver?.FullPath);
        DisplayStatus = msg;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 6. BIOS, UEFI, TPM 2.0 (TPU) & FIRMWARE CONTROL DECK
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<BiosSettingRow> BiosSettings { get; } = new();
    public IReadOnlyList<string> CpuBoostModes { get; } = new[]
    {
        "0 · Disabled (Coolest / Silent)",
        "1 · Enabled",
        "2 · Aggressive (Max Turbo)",
        "3 · Efficient Enabled",
        "4 · Efficient Aggressive"
    };
    public IReadOnlyList<string> PcieAspmModes { get; } = new[]
    {
        "0 · Off (Max Performance)",
        "1 · Moderate Power Savings",
        "2 · Maximum Power Savings"
    };

    [ObservableProperty] private bool _isBiosLoading;
    [ObservableProperty] private string _biosVendor = "—";
    [ObservableProperty] private string _biosVersion = "—";
    [ObservableProperty] private string _biosMotherboard = "—";
    [ObservableProperty] private string _biosFirmwareMode = "UEFI";
    [ObservableProperty] private string _biosSecureBoot = "—";
    [ObservableProperty] private string _biosTpmStatus = "—";
    [ObservableProperty] private string _biosRamSummary = "—";
    [ObservableProperty] private bool _biosFastStartup;
    [ObservableProperty] private bool _biosHags;
    [ObservableProperty] private bool _biosMemoryIntegrity;
    [ObservableProperty] private int _selectedCpuBoostIndex = 2;
    [ObservableProperty] private int _selectedPcieAspmIndex;
    [ObservableProperty] private bool _biosUsbSuspend;
    [ObservableProperty] private bool _rebootToUefiArmed;
    [ObservableProperty] private string _biosStatus = "Click 'Inspect BIOS & Firmware' to read UEFI, TPM 2.0 (TPU), Secure Boot, RAM XMP, and Windows-changeable firmware controls.";

    [RelayCommand]
    private async Task LoadBiosSnapshotAsync()
    {
        if (!OperatingSystem.IsWindows() || IsBiosLoading) return;
        IsBiosLoading = true;
        BiosStatus = "Reading SMBIOS, UEFI, TPM 2.0, Secure Boot & OEM WMI BIOS tables...";
        try
        {
            var snap = await _bios.LoadSnapshotAsync(_lifetime.Token);
            BiosVendor = $"{snap.BiosVendor} ({snap.BiosReleaseDate})";
            BiosVersion = snap.BiosVersion;
            BiosMotherboard = snap.Motherboard;
            BiosFirmwareMode = snap.FirmwareMode;
            BiosSecureBoot = snap.SecureBootState;
            BiosTpmStatus = snap.TpmStatus;
            BiosRamSummary = snap.RamXmpSummary;
            BiosFastStartup = snap.FastStartupEnabled;
            BiosHags = snap.HagsEnabled;
            BiosMemoryIntegrity = snap.MemoryIntegrityState.StartsWith("Enabled", StringComparison.OrdinalIgnoreCase);
            SelectedCpuBoostIndex = Math.Clamp(snap.CpuBoostMode, 0, 4);
            SelectedPcieAspmIndex = Math.Clamp(snap.PcieAspmMode, 0, 2);
            BiosUsbSuspend = snap.UsbSelectiveSuspend;

            BiosSettings.Clear();
            foreach (var row in snap.Settings) BiosSettings.Add(row);

            BiosStatus = $"Loaded {snap.FirmwareMode} firmware ({snap.BiosVersion}) · {snap.Settings.Count} BIOS/Hardware parameter(s).";
            Log("  ✓ " + BiosStatus);
        }
        catch (Exception ex)
        {
            BiosStatus = $"BIOS read error: {ex.Message}";
        }
        finally
        {
            IsBiosLoading = false;
        }
    }

    [RelayCommand]
    private async Task ApplyBiosWindowsControlsAsync()
    {
        if (!OperatingSystem.IsWindows()) return;
        var notes = new List<string>();
        var r1 = _bios.SetFastStartup(BiosFastStartup); notes.Add(r1.Message);
        var r2 = _bios.SetHags(BiosHags); notes.Add(r2.Message);
        var r3 = _bios.SetMemoryIntegrity(BiosMemoryIntegrity); notes.Add(r3.Message);
        var r4 = await _bios.SetCpuBoostModeAsync(SelectedCpuBoostIndex, _lifetime.Token); notes.Add(r4.Message);
        var r5 = await _bios.SetPcieAspmAsync(SelectedPcieAspmIndex, _lifetime.Token); notes.Add(r5.Message);
        var r6 = await _bios.SetUsbSelectiveSuspendAsync(BiosUsbSuspend, _lifetime.Token); notes.Add(r6.Message);

        BiosStatus = string.Join(" · ", notes.Take(3));
        foreach (var n in notes) Log("  • " + n);
        await LoadBiosSnapshotAsync();
    }

    [RelayCommand] private void ArmRebootToUefi() => RebootToUefiArmed = true;
    [RelayCommand] private void CancelRebootToUefi() => RebootToUefiArmed = false;

    [RelayCommand]
    private async Task ConfirmRebootToUefiAsync()
    {
        if (!OperatingSystem.IsWindows()) return;
        RebootToUefiArmed = false;
        var (ok, msg) = await _bios.RebootToUefiBiosAsync(_lifetime.Token);
        BiosStatus = msg;
        Log((ok ? "  ✓ " : "  ✕ ") + msg);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 7. USB PORT DEBUGGING STUDIO
    // ══════════════════════════════════════════════════════════════════════════

    public ObservableCollection<UsbDeviceDebugInfo> UsbDevices { get; } = new();
    [ObservableProperty] private bool _isUsbScanning;
    [ObservableProperty] private bool _usbIncludeDisconnected;
    [ObservableProperty] private int _usbTotalCount;
    [ObservableProperty] private int _usbFaultCount;
    [ObservableProperty] private string _usbDebugStatus = "Scan USB ports, root hubs, HID/AIO/RGB controllers, inspect VID/PID & Code 43 faults, or reset stuck ports.";

    [RelayCommand]
    private async Task ScanUsbDevicesAsync()
    {
        if (IsUsbScanning) return;
        IsUsbScanning = true;
        UsbDebugStatus = "Scanning USB controllers, root hubs & HID endpoints...";
        try
        {
            var list = await _usbDebug.ScanUsbDevicesAsync(UsbIncludeDisconnected, _lifetime.Token);
            UsbDevices.Clear();
            foreach (var d in list) UsbDevices.Add(d);
            UsbTotalCount = list.Count;
            UsbFaultCount = list.Count(d => d.HasFault);
            UsbDebugStatus = $"Detected {UsbTotalCount} USB/HID device(s) · {UsbFaultCount} fault(s) (Code 43/10/28).";
            Log("  ✓ " + UsbDebugStatus);
        }
        catch (Exception ex)
        {
            UsbDebugStatus = $"USB scan error: {ex.Message}";
        }
        finally { IsUsbScanning = false; }
    }

    [RelayCommand]
    private async Task RestartUsbDeviceAsync(UsbDeviceDebugInfo? dev)
    {
        if (dev is null) return;
        var (ok, msg) = await _usbDebug.RestartDeviceAsync(dev.InstanceId, _lifetime.Token);
        UsbDebugStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
        if (ok) await ScanUsbDevicesAsync();
    }

    [RelayCommand]
    private async Task DisableUsbDeviceAsync(UsbDeviceDebugInfo? dev)
    {
        if (dev is null) return;
        var (ok, msg) = await _usbDebug.SetDeviceEnabledAsync(dev.InstanceId, false, _lifetime.Token);
        UsbDebugStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
        if (ok) await ScanUsbDevicesAsync();
    }

    [RelayCommand]
    private async Task EnableUsbDeviceAsync(UsbDeviceDebugInfo? dev)
    {
        if (dev is null) return;
        var (ok, msg) = await _usbDebug.SetDeviceEnabledAsync(dev.InstanceId, true, _lifetime.Token);
        UsbDebugStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
        if (ok) await ScanUsbDevicesAsync();
    }

    [RelayCommand]
    private async Task RescanUsbBusAsync()
    {
        var (ok, msg) = await _usbDebug.RescanUsbBusAsync(_lifetime.Token);
        UsbDebugStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
        await ScanUsbDevicesAsync();
    }

    [RelayCommand]
    private async Task DisableUsbSelectiveSuspendQuickAsync()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (ok, msg) = await _bios.SetUsbSelectiveSuspendAsync(false, _lifetime.Token);
        UsbDebugStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 8. SAFE MODE BOOTING CONTROLLER
    // ══════════════════════════════════════════════════════════════════════════

    [ObservableProperty] private string _safeModeLabel = "NORMAL WINDOWS BOOT";
    [ObservableProperty] private string _safeModeColor = "#34D399";
    [ObservableProperty] private string _safeModeStatus = "Configure Windows to boot into Safe Mode (Minimal, Networking, or Command Prompt) or restore Normal Boot.";
    [ObservableProperty] private bool _safeModeRebootArmed;

    [RelayCommand]
    private async Task RefreshSafeModeStatusAsync()
    {
        var st = await _safeMode.GetStatusAsync(_lifetime.Token);
        SafeModeLabel = st.ModeLabel;
        SafeModeColor = st.ModeColor;
        SafeModeStatus = st.Summary;
    }

    [RelayCommand]
    private async Task SetSafeModeOptionAsync(string modeStr)
    {
        var mode = modeStr switch
        {
            "Minimal" => WindowsBootMode.SafeModeMinimal,
            "Network" => WindowsBootMode.SafeModeNetwork,
            "Cmd" => WindowsBootMode.SafeModeCommandPrompt,
            _ => WindowsBootMode.Normal
        };
        var (ok, msg) = await _safeMode.ConfigureBootModeAsync(mode, _lifetime.Token);
        SafeModeStatus = msg;
        Log((ok ? "  ✓ " : "  ⚠ ") + msg);
        await RefreshSafeModeStatusAsync();
    }

    [RelayCommand] private void ArmSafeModeReboot() => SafeModeRebootArmed = true;
    [RelayCommand] private void CancelSafeModeReboot() => SafeModeRebootArmed = false;

    [RelayCommand]
    private async Task ConfirmSafeModeRebootAsync()
    {
        SafeModeRebootArmed = false;
        var (ok, msg) = await _safeMode.RebootNowAsync(_lifetime.Token);
        SafeModeStatus = msg;
        Log((ok ? "  ✓ " : "  ✕ ") + msg);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 13 & 14. NATIVE AUTOMATED CLIPBOARD ENGINE & SCREEN RESOLUTION / DPI SCALE
    // ══════════════════════════════════════════════════════════════════════════
    private Avalonia.Threading.DispatcherTimer? _clipboardAutoTimer;
    private List<ClipboardHistoryEntry> _allClipboardHistoryCache = new();

    public ObservableCollection<ClipboardHistoryEntry> ToolsClipboardHistory { get; } = new();

    public IReadOnlyList<string> ToolsClipboardAutoRules { get; } = new[]
    {
        "⚡ On Copy: Auto-Capture Live (Keep Original)",
        "🧹 On Copy: Auto-Clean Spaces & Tracking URLs",
        "📊 On Copy: Auto-Convert Tabs/Table → Markdown",
        "• On Copy: Auto-Format Rows → Bullet Summary"
    };

    public IReadOnlyList<string> ToolsClipboardExpireOptions { get; } = new[]
    {
        "🕒 History: Keep Last 50 + Pinned",
        "⏱ Auto-Wipe Unpinned: 15 min",
        "⏱ Auto-Wipe Unpinned: 60 min",
        "📌 Pinned Only (Zero Unpinned History)"
    };

    public IReadOnlyList<string> ToolsClipboardTransformOptions { get; } = new[]
    {
        "🧹 Clean Extra Spaces & Tracking URLs",
        "📊 Convert Tabs / Table → Markdown Table",
        "📄 Convert Tabs / Table → CSV",
        "• Format Rows → Executive Bullet List",
        "{ } Pretty-Print / Format JSON",
        "🔗 Extract URLs, Emails & Figures"
    };

    [ObservableProperty] private bool _toolsClipboardAutoCapture = true;
    [ObservableProperty] private bool _toolsClipboardPrivacyGuard = true;
    [ObservableProperty] private int _toolsClipboardAutoRuleIndex;
    [ObservableProperty] private int _toolsClipboardExpireIndex;
    [ObservableProperty] private int _toolsClipboardTransformIndex = 1;
    [ObservableProperty] private string _toolsClipboardSearch = "";
    [ObservableProperty] private string _toolsClipboardFormat = "Auto-Watching";
    [ObservableProperty] private string _toolsClipboardPreview = "(Auto-Capture active — anything you Ctrl+C appears here automatically)";
    [ObservableProperty] private string _toolsClipboardInput = "";
    [ObservableProperty] private string _toolsClipboardStatus = "● AUTO-CAPTURE ON — Watching Windows Ctrl+C live (zero-lock Win32 sequence monitor).";

    public string ToolsClipboardAutoBadge => ToolsClipboardAutoCapture ? "● AUTO-SYNC LIVE" : "⏸ PAUSED";

    partial void OnToolsClipboardAutoCaptureChanged(bool value)
    {
        OnPropertyChanged(nameof(ToolsClipboardAutoBadge));
        if (_clipboardAutoTimer is not null)
        {
            if (value) _clipboardAutoTimer.Start();
            else _clipboardAutoTimer.Stop();
        }
        ToolsClipboardStatus = value
            ? "● AUTO-CAPTURE ON — Automatically capturing every Ctrl+C in the background."
            : "⏸ Auto-Capture paused — click '↻ Sync Now' or re-enable Auto-Capture.";
    }

    partial void OnToolsClipboardSearchChanged(string value) => RebuildFilteredToolsClipboardHistory();

    partial void OnToolsClipboardExpireIndexChanged(int value)
    {
        _toolsSysHub.PurgeExpiredUnpinned(GetAutoExpireMinutes());
        RefreshToolsClipboard();
    }

    private string GetSelectedAutoRuleCode() => ToolsClipboardAutoRuleIndex switch
    {
        1 => "CleanText",
        2 => "TsvToMarkdown",
        3 => "BulletSummary",
        _ => "AsIs"
    };

    private int GetAutoExpireMinutes() => ToolsClipboardExpireIndex switch
    {
        1 => 15,
        2 => 60,
        3 => -1,
        _ => 0
    };

    private string GetSelectedTransformMode() => ToolsClipboardTransformIndex switch
    {
        0 => "CleanText",
        1 => "TsvToMarkdown",
        2 => "TsvToCsv",
        3 => "BulletSummary",
        4 => "JsonPretty",
        5 => "ExtractEntities",
        _ => "CleanText"
    };

    private void EnsureClipboardAutomationWatcher()
    {
        if (_clipboardAutoTimer is not null) return;
        if (Environment.GetEnvironmentVariable("FANZI_RENDER_TESTS") == "1") return;

        // Initial seed of existing clipboard + saved persistent history
        try { RefreshToolsClipboard(); } catch { }

        _clipboardAutoTimer = new Avalonia.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(850)
        };
        _clipboardAutoTimer.Tick += (_, _) =>
        {
            if (!ToolsClipboardAutoCapture) return;
            try
            {
                if (_toolsSysHub.TryAutoPollClipboard(
                    GetSelectedAutoRuleCode(),
                    ToolsClipboardPrivacyGuard,
                    GetAutoExpireMinutes(),
                    out var snap,
                    out var autoNote))
                {
                    ApplyToolsClipboardSnapshot(snap, autoNote);
                }
            }
            catch { }
        };
        if (ToolsClipboardAutoCapture)
            _clipboardAutoTimer.Start();
    }

    private void ApplyToolsClipboardSnapshot(ClipboardSnapshot snap, string? customNote = null)
    {
        ToolsClipboardFormat = $"{snap.Category} · {snap.SizeChars:N0} chars";
        if (!string.IsNullOrEmpty(snap.CurrentText))
            ToolsClipboardPreview = snap.CurrentText;
        else if (snap.Format == "Empty" && _allClipboardHistoryCache.Count == 0)
            ToolsClipboardPreview = "(Clipboard is currently empty — press Ctrl+C anywhere to auto-capture)";

        _allClipboardHistoryCache = snap.History.ToList();
        RebuildFilteredToolsClipboardHistory();

        int pinnedCount = _allClipboardHistoryCache.Count(h => h.IsPinned);
        ToolsClipboardStatus = customNote
            ?? $"{(ToolsClipboardAutoCapture ? "● Auto-Sync Live" : "⏸ Manual")} · {snap.Category} | History: {_allClipboardHistoryCache.Count} item(s) ({pinnedCount} pinned).";
    }

    private void RebuildFilteredToolsClipboardHistory()
    {
        string q = (ToolsClipboardSearch ?? "").Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _allClipboardHistoryCache
            : _allClipboardHistoryCache.Where(h =>
                h.FullText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                h.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                h.CapturedAt.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        ToolsClipboardHistory.Clear();
        foreach (var h in filtered) ToolsClipboardHistory.Add(h);
    }

    [RelayCommand]
    private void RefreshToolsClipboard()
    {
        var snap = _toolsSysHub.PollClipboardSnapshot();
        ApplyToolsClipboardSnapshot(snap);
    }

    [RelayCommand]
    private void TransformToolsClipboard()
    {
        var (ok, transformed, msg, snap) = _toolsSysHub.TransformAndCopyClipboard(ToolsClipboardPreview, GetSelectedTransformMode(), copyToWindows: true);
        if (ok)
        {
            ToolsClipboardPreview = transformed;
            ApplyToolsClipboardSnapshot(snap, $"⚡ {msg} (Copied to Windows Clipboard)");
        }
        else
        {
            ToolsClipboardStatus = msg;
        }
    }

    [RelayCommand]
    private void CopyViewerToClipboard()
    {
        if (string.IsNullOrWhiteSpace(ToolsClipboardPreview) || ToolsClipboardPreview.StartsWith("(")) return;
        var snap = _toolsSysHub.AddCustomClip(ToolsClipboardPreview, copyToSystem: true, pin: false);
        ApplyToolsClipboardSnapshot(snap, "✓ Copied live viewer content to Windows Clipboard.");
    }

    [RelayCommand]
    private void ExportToolsClipboard()
    {
        var (_, _, msg) = _toolsSysHub.ExportHistoryMarkdown();
        ToolsClipboardStatus = "💾 " + msg;
    }

    [RelayCommand]
    private void ViewToolsClip(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var entry = _toolsSysHub.GetClipById(id);
        if (entry is null) return;
        ToolsClipboardPreview = entry.FullText;
        ToolsClipboardFormat = $"{entry.Category} · {entry.SizeChars:N0} chars";
        ToolsClipboardStatus = $"Viewing clip from {entry.CapturedAt} ({entry.Category}) — edit or transform above, or click Copy.";
    }

    [RelayCommand]
    private void SaveToolsClip(string? mode)
    {
        if (string.IsNullOrWhiteSpace(ToolsClipboardInput)) return;
        bool pin = string.Equals(mode, "pin", StringComparison.OrdinalIgnoreCase);
        var snap = _toolsSysHub.AddCustomClip(ToolsClipboardInput, copyToSystem: true, pin: pin);
        ToolsClipboardInput = "";
        ApplyToolsClipboardSnapshot(snap, pin ? "📌 Pinned & copied to Windows clipboard." : "✓ Copied to Windows clipboard.");
    }

    [RelayCommand]
    private void CopyToolsClip(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        string msg = _toolsSysHub.RestoreClipToWindows(id).Message;
        var snap = _toolsSysHub.PollClipboardSnapshot();
        ApplyToolsClipboardSnapshot(snap, msg);
    }

    [RelayCommand]
    private void PinToolsClip(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var snap = _toolsSysHub.TogglePinClip(id);
        _allClipboardHistoryCache = snap.History.ToList();
        RebuildFilteredToolsClipboardHistory();
        ToolsClipboardStatus = $"Updated pin state ({_allClipboardHistoryCache.Count(x => x.IsPinned)} pinned).";
    }

    [RelayCommand]
    private void DeleteToolsClip(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var snap = _toolsSysHub.DeleteClip(id);
        _allClipboardHistoryCache = snap.History.ToList();
        RebuildFilteredToolsClipboardHistory();
    }

    [RelayCommand]
    private void ClearToolsClipboard()
    {
        string msg = _toolsSysHub.ClearSystemAndHistoryClipboard(clearHistory: true).Message;
        var snap = _toolsSysHub.PollClipboardSnapshot();
        ApplyToolsClipboardSnapshot(snap, msg);
    }

    public ObservableCollection<DisplayModeEntry> ToolsDisplayModes { get; } = new();
    public IReadOnlyList<int> ToolsDpiPresets { get; } = new[] { 100, 125, 150, 175, 200 };
    [ObservableProperty] private string _toolsDisplaySummary = "Click 'Load Display Modes' to enumerate native screen resolutions and Windows DPI scaling.";
    [ObservableProperty] private DisplayModeEntry? _selectedToolsDisplayMode;
    [ObservableProperty] private int _selectedToolsDpi = 100;

    [RelayCommand]
    private void LoadToolsDisplay()
    {
        var ov = _toolsSysHub.GetDisplayOverview();
        ToolsDisplayModes.Clear();
        foreach (var m in ov.SupportedModes) ToolsDisplayModes.Add(m);
        SelectedToolsDisplayMode = ov.SupportedModes.FirstOrDefault(m => m.IsCurrent) ?? ov.SupportedModes.FirstOrDefault();
        SelectedToolsDpi = ov.WindowsDpiPercent;
        ToolsDisplaySummary = $"Active: {ov.CurrentMode.Label} | Windows DPI: {ov.WindowsDpiPercent}% | {ov.SupportedModes.Count} modes available.";
    }

    [RelayCommand]
    private void ApplyToolsResolution()
    {
        if (SelectedToolsDisplayMode is null) { ToolsDisplaySummary = "Load and select a resolution first."; return; }
        ToolsDisplaySummary = _toolsSysHub.SetScreenResolution(SelectedToolsDisplayMode.Width, SelectedToolsDisplayMode.Height, SelectedToolsDisplayMode.RefreshHz).Message;
    }

    [RelayCommand]
    private void ApplyToolsDpi()
    {
        ToolsDisplaySummary = _toolsSysHub.SetWindowsDpiScalePercent(SelectedToolsDpi).Message;
    }

    private void DisposeSuite()
    {
        try { _clipboardAutoTimer?.Stop(); _clipboardAutoTimer = null; } catch { }
        try { _wallpaperTimer?.Stop(); _wallpaperTimer?.Dispose(); } catch { }
        try { _suiteCts?.Cancel(); _suiteCts?.Dispose(); } catch { }
        try { _toolsSysHub.Dispose(); } catch { }
    }
}
