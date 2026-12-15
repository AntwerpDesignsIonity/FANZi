using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

public sealed record SmartCleanupItem(
    string Category,
    string FileName,
    string FullPath,
    long SizeBytes,
    string SizeText,
    string Reason);

public sealed record SmartCleanupCard(
    string Category,
    string Title,
    string Description,
    int ItemCount,
    long TotalBytes,
    string TotalSizeText,
    IReadOnlyList<SmartCleanupItem> Items);

public sealed record UnusedAppEntry(
    string Name,
    string Publisher,
    string Platform,
    string InstallDate,
    double EstimatedSizeMb,
    string UninstallTarget);

public sealed record FileManagerEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    long SizeBytes,
    string SizeText,
    string ModifiedText,
    string Category);

public sealed record SafeVaultItem(
    string Id,
    string OriginalFileName,
    long OriginalSizeBytes,
    string SizeText,
    string AddedUtc);

public sealed record QuickShareStatus(
    bool IsRunning,
    string LocalUrl,
    string PinCode,
    int SharedFileCount,
    string Instructions);

/// <summary>
/// v6.0.0 Smart Storage Cleanup Cards (Duplicates/Blurry/Screenshots/Memes/Large Videos),
/// Unused App Finder, Full File Manager, AES-256-GCM PIN-Locked Safe Folder Vault,
/// and Offline LAN / Wi-Fi Direct Peer-to-Peer Quick Share Server (zero internet required).
/// </summary>
public sealed class VaultFileShareService : IDisposable
{
    private readonly string _vaultRoot;
    private readonly string _metaPath;
    private byte[]? _unlockedKey;
    private string? _unlockedPin;

    // Offline Quick Share state
    private TcpListener? _quickShareListener;
    private CancellationTokenSource? _quickShareCts;
    private string _quickSharePin = "";
    private string _quickShareUrl = "";
    private readonly List<string> _quickShareFiles = new();
    private readonly string _quickShareInboxDir;

    public VaultFileShareService(string? customVaultRoot = null)
    {
        string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FANZI");
        _vaultRoot = string.IsNullOrWhiteSpace(customVaultRoot) ? Path.Combine(appData, "SafeVault") : customVaultRoot;
        _metaPath = Path.Combine(_vaultRoot, "vault.meta.json");
        _quickShareInboxDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "FANZi-QuickShare");
    }

    public bool IsVaultInitialized => File.Exists(_metaPath);
    public bool IsVaultUnlocked => _unlockedKey != null;
    public string VaultDirectory => _vaultRoot;
    public IReadOnlyList<string> StagedQuickShareFiles => _quickShareFiles;

    // ══════════════════════════════════════════════════════════════════════════
    // 1. SMART JUNK, DUPLICATE, BLURRY, SCREENSHOT, MEME & LARGE VIDEO CARDS
    // ══════════════════════════════════════════════════════════════════════════

    public Task<IReadOnlyList<SmartCleanupCard>> ScanSmartCleanupCardsAsync(string? customRoot = null, CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<SmartCleanupCard>>(() =>
        {
            var roots = new List<string>();
            if (!string.IsNullOrWhiteSpace(customRoot) && Directory.Exists(customRoot))
            {
                roots.Add(customRoot);
            }
            else
            {
                string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string[] defaults =
                {
                    Path.Combine(user, "Downloads"),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
                };
                roots.AddRange(defaults.Where(Directory.Exists));
            }

            var files = new List<FileInfo>();
            foreach (string r in roots)
            {
                CollectFilesSafe(r, files, maxFiles: 2200, ct);
                if (files.Count >= 2200) break;
            }

            var duplicates = new List<SmartCleanupItem>();
            var blurryOrTiny = new List<SmartCleanupItem>();
            var oldScreenshots = new List<SmartCleanupItem>();
            var memes = new List<SmartCleanupItem>();
            var largeVideos = new List<SmartCleanupItem>();

            // 1) Exact Duplicate Detection (size pre-filter -> SHA-256 hash)
            foreach (var sizeGroup in files.Where(f => f.Length >= 1024 && f.Length <= 150 * 1024 * 1024).GroupBy(f => f.Length).Where(g => g.Count() > 1))
            {
                ct.ThrowIfCancellationRequested();
                var hashMap = new Dictionary<string, FileInfo>();
                foreach (var fi in sizeGroup)
                {
                    string? hash = ComputeSha256Safe(fi.FullName);
                    if (hash == null) continue;
                    if (hashMap.TryGetValue(hash, out var orig))
                    {
                        duplicates.Add(new SmartCleanupItem("Duplicates", fi.Name, fi.FullName, fi.Length, FormatBytes(fi.Length),
                            $"Exact SHA-256 duplicate of {orig.Name}"));
                    }
                    else
                    {
                        hashMap[hash] = fi;
                    }
                }
            }

            DateTime oldThreshold = DateTime.UtcNow.AddDays(-30);
            string[] imgExts = { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };
            string[] vidExts = { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv" };

            foreach (var fi in files)
            {
                ct.ThrowIfCancellationRequested();
                string ext = fi.Extension.ToLowerInvariant();
                string lower = fi.Name.ToLowerInvariant();

                if (imgExts.Contains(ext))
                {
                    if (fi.Length > 0 && fi.Length < 35 * 1024)
                    {
                        blurryOrTiny.Add(new SmartCleanupItem("Blurry & Low-Res", fi.Name, fi.FullName, fi.Length, FormatBytes(fi.Length),
                            "Tiny / heavily compressed or blurry thumbnail image (< 35 KB)"));
                    }
                    if ((lower.Contains("screenshot") || lower.Contains("screen shot") || lower.StartsWith("capture")) && fi.LastWriteTimeUtc < oldThreshold)
                    {
                        oldScreenshots.Add(new SmartCleanupItem("Old Screenshots", fi.Name, fi.FullName, fi.Length, FormatBytes(fi.Length),
                            $"Screenshot older than 30 days ({fi.LastWriteTime:yyyy-MM-dd})"));
                    }
                    if (lower.Contains("meme") || lower.Contains("whatsapp") || lower.StartsWith("img-20") || ext == ".webp")
                    {
                        memes.Add(new SmartCleanupItem("Downloaded Memes", fi.Name, fi.FullName, fi.Length, FormatBytes(fi.Length),
                            "Social / chat downloaded meme or WebP clutter"));
                    }
                }
                else if (ext == ".gif" && fi.DirectoryName?.Contains("Downloads", StringComparison.OrdinalIgnoreCase) == true)
                {
                    memes.Add(new SmartCleanupItem("Downloaded Memes", fi.Name, fi.FullName, fi.Length, FormatBytes(fi.Length),
                        "Downloaded GIF in Downloads"));
                }
                else if (vidExts.Contains(ext) && fi.Length >= 50L * 1024 * 1024)
                {
                    largeVideos.Add(new SmartCleanupItem("Large Videos", fi.Name, fi.FullName, fi.Length, FormatBytes(fi.Length),
                        $"Large video file ({FormatBytes(fi.Length)})"));
                }
            }

            return new List<SmartCleanupCard>
            {
                BuildCard("Duplicates", "Duplicate Photos & Files", "Exact SHA-256 byte-for-byte duplicate copies wasting storage.", duplicates),
                BuildCard("Blurry & Low-Res", "Blurry / Tiny Images", "Low-resolution thumbnails and heavily compressed images.", blurryOrTiny),
                BuildCard("Old Screenshots", "Old Screenshots (30d+)", "Outdated screen captures ready for quick cleanup.", oldScreenshots),
                BuildCard("Downloaded Memes", "Downloaded Memes & Social", "Saved WhatsApp/chat images, GIFs, and WebP downloads.", memes),
                BuildCard("Large Videos", "Large Video Files (50 MB+)", "Heavy video recordings consuming gigabytes of disk.", largeVideos)
            };
        }, ct);
    }

    public (int DeletedCount, long BytesFreed, string Message) DeleteCleanupItems(IEnumerable<string> paths)
    {
        int count = 0;
        long bytes = 0;
        foreach (string p in paths.Where(File.Exists))
        {
            try
            {
                long len = new FileInfo(p).Length;
                File.Delete(p);
                count++;
                bytes += len;
            }
            catch { }
        }
        return (count, bytes, $"Cleaned {count} item(s) and freed {FormatBytes(bytes)}.");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 2. UNUSED APP FINDER (WINDOWS + ANDROID)
    // ══════════════════════════════════════════════════════════════════════════

    public Task<IReadOnlyList<UnusedAppEntry>> FindUnusedAppsAsync(CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<UnusedAppEntry>>(() =>
        {
            var list = new List<UnusedAppEntry>();
            if (!OperatingSystem.IsWindows()) return list;

            string[] roots =
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (string path in roots)
                {
                    try
                    {
                        using var key = hive.OpenSubKey(path);
                        if (key == null) continue;
                        foreach (string sub in key.GetSubKeyNames())
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                using var appKey = key.OpenSubKey(sub);
                                string name = appKey?.GetValue("DisplayName")?.ToString()?.Trim() ?? "";
                                if (string.IsNullOrWhiteSpace(name) || !seen.Add(name)) continue;
                                if (Convert.ToInt32(appKey?.GetValue("SystemComponent") ?? 0) == 1) continue;

                                string publisher = appKey?.GetValue("Publisher")?.ToString()?.Trim() ?? "Unknown";
                                string date = appKey?.GetValue("InstallDate")?.ToString()?.Trim() ?? "Unknown";
                                string uninstall = appKey?.GetValue("UninstallString")?.ToString()?.Trim() ?? "";
                                double sizeMb = Math.Round(Convert.ToDouble(appKey?.GetValue("EstimatedSize") ?? 0) / 1024.0, 1);

                                if (string.IsNullOrWhiteSpace(uninstall)) continue;
                                list.Add(new UnusedAppEntry(name, publisher, "Windows PC", date, sizeMb, uninstall));
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }

            return list.OrderByDescending(a => a.EstimatedSizeMb).Take(45).ToList();
        }, ct);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 3. FULL FILE MANAGER (BROWSE, SEARCH, MKDIR, RENAME, MOVE, DELETE, ZIP/UNZIP)
    // ══════════════════════════════════════════════════════════════════════════

    public string ResolveQuickFolder(string category)
    {
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return (category ?? "").ToLowerInvariant() switch
        {
            "downloads" => Path.Combine(user, "Downloads"),
            "images" or "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "audio" or "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            _ => Directory.Exists(category) ? category : Path.Combine(user, "Downloads")
        };
    }

    public IReadOnlyList<FileManagerEntry> ListDirectory(string directoryPath, string? searchFilter = null)
    {
        string dir = ResolveQuickFolder(directoryPath);
        if (!Directory.Exists(dir)) return Array.Empty<FileManagerEntry>();
        var list = new List<FileManagerEntry>();
        string query = (searchFilter ?? "").Trim();

        try
        {
            foreach (var d in new DirectoryInfo(dir).EnumerateDirectories())
            {
                if (!string.IsNullOrEmpty(query) && !d.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new FileManagerEntry(d.Name, d.FullName, true, 0, "<DIR>", d.LastWriteTime.ToString("yyyy-MM-dd HH:mm"), "Folder"));
                if (list.Count >= 180) break;
            }
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles())
            {
                if (!string.IsNullOrEmpty(query) && !f.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new FileManagerEntry(f.Name, f.FullName, false, f.Length, FormatBytes(f.Length),
                    f.LastWriteTime.ToString("yyyy-MM-dd HH:mm"), ClassifyFile(f.Extension)));
                if (list.Count >= 260) break;
            }
        }
        catch { }
        return list;
    }

    public (bool Ok, string Message) CreateFolder(string parentDir, string folderName)
    {
        try
        {
            string target = Path.Combine(ResolveQuickFolder(parentDir), folderName.Trim());
            Directory.CreateDirectory(target);
            return (true, $"Created folder: {target}");
        }
        catch (Exception ex) { return (false, $"Create folder failed: {ex.Message}"); }
    }

    public (bool Ok, string Message) RenameEntry(string sourcePath, string newName)
    {
        try
        {
            string parent = Path.GetDirectoryName(sourcePath) ?? ".";
            string dest = Path.Combine(parent, newName.Trim());
            if (Directory.Exists(sourcePath)) Directory.Move(sourcePath, dest);
            else if (File.Exists(sourcePath)) File.Move(sourcePath, dest);
            else return (false, "Source path not found.");
            return (true, $"Renamed to {newName}");
        }
        catch (Exception ex) { return (false, $"Rename failed: {ex.Message}"); }
    }

    public (bool Ok, string Message) MoveEntry(string sourcePath, string destFolder)
    {
        try
        {
            string destDir = ResolveQuickFolder(destFolder);
            Directory.CreateDirectory(destDir);
            string dest = Path.Combine(destDir, Path.GetFileName(sourcePath));
            if (Directory.Exists(sourcePath)) Directory.Move(sourcePath, dest);
            else if (File.Exists(sourcePath)) File.Move(sourcePath, dest, overwrite: true);
            else return (false, "Source path not found.");
            return (true, $"Moved to {dest}");
        }
        catch (Exception ex) { return (false, $"Move failed: {ex.Message}"); }
    }

    public (bool Ok, string Message) ZipPath(string sourcePath, string? outputZip = null)
    {
        try
        {
            string zip = string.IsNullOrWhiteSpace(outputZip) ? sourcePath.TrimEnd('\\', '/') + ".zip" : outputZip;
            if (File.Exists(zip)) File.Delete(zip);
            if (Directory.Exists(sourcePath))
            {
                ZipFile.CreateFromDirectory(sourcePath, zip, CompressionLevel.Optimal, includeBaseDirectory: true);
            }
            else if (File.Exists(sourcePath))
            {
                using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
                archive.CreateEntryFromFile(sourcePath, Path.GetFileName(sourcePath), CompressionLevel.Optimal);
            }
            else return (false, "Source path does not exist.");
            return (true, $"Compressed into {zip}");
        }
        catch (Exception ex) { return (false, $"Zip failed: {ex.Message}"); }
    }

    public (bool Ok, string Message) UnzipPath(string zipPath, string? destDir = null)
    {
        try
        {
            if (!File.Exists(zipPath)) return (false, "ZIP archive not found.");
            string target = string.IsNullOrWhiteSpace(destDir)
                ? Path.Combine(Path.GetDirectoryName(zipPath) ?? ".", Path.GetFileNameWithoutExtension(zipPath))
                : destDir;
            Directory.CreateDirectory(target);
            ZipFile.ExtractToDirectory(zipPath, target, overwriteFiles: true);
            return (true, $"Extracted archive to {target}");
        }
        catch (Exception ex) { return (false, $"Unzip failed: {ex.Message}"); }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 4. ENCRYPTED SAFE FOLDER VAULT (AES-256-GCM + PBKDF2-SHA256 100K PIN LOCK)
    // ══════════════════════════════════════════════════════════════════════════

    private sealed class VaultMetadata
    {
        public string SaltBase64 { get; set; } = "";
        public string VerifierNonceBase64 { get; set; } = "";
        public string VerifierCipherBase64 { get; set; } = "";
        public string VerifierTagBase64 { get; set; } = "";
        public List<SafeVaultItem> Entries { get; set; } = new();
    }

    public (bool Ok, string Message) InitializeOrUnlockVault(string pin)
    {
        if (string.IsNullOrWhiteSpace(pin) || pin.Trim().Length < 4)
            return (false, "Vault PIN must be at least 4 characters/digits.");

        Directory.CreateDirectory(_vaultRoot);
        string cleanPin = pin.Trim();

        if (!File.Exists(_metaPath))
        {
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            byte[] key = DeriveKey(cleanPin, salt);
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] plain = Encoding.UTF8.GetBytes("FANZI-SAFE-VAULT-VERIFIED-V6");
            byte[] cipher = new byte[plain.Length];
            byte[] tag = new byte[16];
            using (var aes = new AesGcm(key, 16))
                aes.Encrypt(nonce, plain, cipher, tag);

            var meta = new VaultMetadata
            {
                SaltBase64 = Convert.ToBase64String(salt),
                VerifierNonceBase64 = Convert.ToBase64String(nonce),
                VerifierCipherBase64 = Convert.ToBase64String(cipher),
                VerifierTagBase64 = Convert.ToBase64String(tag)
            };
            File.WriteAllText(_metaPath, JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
            _unlockedKey = key;
            _unlockedPin = cleanPin;
            return (true, "Encrypted Safe Folder initialized (AES-256-GCM) and unlocked.");
        }

        try
        {
            var meta = JsonSerializer.Deserialize<VaultMetadata>(File.ReadAllText(_metaPath));
            if (meta == null) return (false, "Vault metadata corrupted.");
            byte[] salt = Convert.FromBase64String(meta.SaltBase64);
            byte[] key = DeriveKey(cleanPin, salt);
            byte[] nonce = Convert.FromBase64String(meta.VerifierNonceBase64);
            byte[] cipher = Convert.FromBase64String(meta.VerifierCipherBase64);
            byte[] tag = Convert.FromBase64String(meta.VerifierTagBase64);
            byte[] plain = new byte[cipher.Length];

            using (var aes = new AesGcm(key, 16))
                aes.Decrypt(nonce, cipher, tag, plain);

            if (Encoding.UTF8.GetString(plain) != "FANZI-SAFE-VAULT-VERIFIED-V6")
                return (false, "Incorrect Safe Folder PIN.");

            _unlockedKey = key;
            _unlockedPin = cleanPin;
            return (true, $"Safe Folder unlocked ({meta.Entries.Count} encrypted file(s) hidden).");
        }
        catch (CryptographicException)
        {
            return (false, "Incorrect PIN — AES-256-GCM authentication rejected.");
        }
        catch (Exception ex)
        {
            return (false, $"Vault unlock failed: {ex.Message}");
        }
    }

    public void LockVault()
    {
        if (_unlockedKey != null) CryptographicOperations.ZeroMemory(_unlockedKey);
        _unlockedKey = null;
        _unlockedPin = null;
    }

    public IReadOnlyList<SafeVaultItem> ListVaultItems()
    {
        if (!IsVaultUnlocked || !File.Exists(_metaPath)) return Array.Empty<SafeVaultItem>();
        var meta = JsonSerializer.Deserialize<VaultMetadata>(File.ReadAllText(_metaPath));
        return meta?.Entries ?? new List<SafeVaultItem>();
    }

    public async Task<(bool Ok, SafeVaultItem? Item, string Message)> ImportFileToVaultAsync(string sourcePath, bool removeOriginal = false, CancellationToken ct = default)
    {
        if (!IsVaultUnlocked || _unlockedKey == null)
            return (false, null, "Unlock the Safe Folder with your PIN first.");
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return (false, null, "Selected file does not exist.");

        try
        {
            byte[] plain = await File.ReadAllBytesAsync(sourcePath, ct);
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] cipher = new byte[plain.Length];
            byte[] tag = new byte[16];
            using (var aes = new AesGcm(_unlockedKey, 16))
                aes.Encrypt(nonce, plain, cipher, tag);

            string id = Guid.NewGuid().ToString("N")[..12];
            string blobPath = Path.Combine(_vaultRoot, $"{id}.fzv");
            await using (var fs = File.Create(blobPath))
            {
                await fs.WriteAsync(nonce, ct);
                await fs.WriteAsync(tag, ct);
                await fs.WriteAsync(cipher, ct);
            }

            var meta = JsonSerializer.Deserialize<VaultMetadata>(await File.ReadAllTextAsync(_metaPath, ct)) ?? new VaultMetadata();
            var item = new SafeVaultItem(id, Path.GetFileName(sourcePath), plain.Length, FormatBytes(plain.Length), DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"));
            meta.Entries.Add(item);
            await File.WriteAllTextAsync(_metaPath, JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }), ct);

            if (removeOriginal)
            {
                try { File.Delete(sourcePath); } catch { }
            }
            return (true, item, $"Encrypted '{item.OriginalFileName}' into Safe Folder (.fzv AES-256-GCM).");
        }
        catch (Exception ex)
        {
            return (false, null, $"Vault encryption failed: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string OutputPath, string Message)> ExportFileFromVaultAsync(string entryId, string destinationFolder, CancellationToken ct = default)
    {
        if (!IsVaultUnlocked || _unlockedKey == null)
            return (false, "", "Unlock the Safe Folder with your PIN first.");

        try
        {
            var meta = JsonSerializer.Deserialize<VaultMetadata>(await File.ReadAllTextAsync(_metaPath, ct));
            var item = meta?.Entries.FirstOrDefault(e => e.Id == entryId);
            if (item == null) return (false, "", "Vault entry not found.");

            string blobPath = Path.Combine(_vaultRoot, $"{item.Id}.fzv");
            if (!File.Exists(blobPath)) return (false, "", "Encrypted vault payload missing.");

            byte[] blob = await File.ReadAllBytesAsync(blobPath, ct);
            if (blob.Length < 28) return (false, "", "Encrypted payload truncated.");

            byte[] nonce = blob[..12];
            byte[] tag = blob[12..28];
            byte[] cipher = blob[28..];
            byte[] plain = new byte[cipher.Length];

            using (var aes = new AesGcm(_unlockedKey, 16))
                aes.Decrypt(nonce, cipher, tag, plain);

            Directory.CreateDirectory(destinationFolder);
            string outPath = Path.Combine(destinationFolder, item.OriginalFileName);
            await File.WriteAllBytesAsync(outPath, plain, ct);
            return (true, outPath, $"Decrypted '{item.OriginalFileName}' to {outPath}");
        }
        catch (Exception ex)
        {
            return (false, "", $"Vault decryption failed: {ex.Message}");
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 5. OFFLINE PEER-TO-PEER QUICK SHARE (LOCAL WI-FI DIRECT / LAN BEAM SERVER)
    // ══════════════════════════════════════════════════════════════════════════

    public QuickShareStatus GetQuickShareStatus() => new(
        IsRunning: _quickShareListener != null,
        LocalUrl: string.IsNullOrEmpty(_quickShareUrl) ? "Stopped" : _quickShareUrl,
        PinCode: string.IsNullOrEmpty(_quickSharePin) ? "—" : _quickSharePin,
        SharedFileCount: _quickShareFiles.Count,
        Instructions: _quickShareListener != null
            ? $"Open {_quickShareUrl} on any nearby Android phone on the same Wi-Fi/Hotspot (ZERO mobile data or internet needed)."
            : "Add files or APKs and click Start Offline Quick Share to beam directly over local Wi-Fi.");

    public void StageQuickShareFile(string filePath)
    {
        if (File.Exists(filePath) && !_quickShareFiles.Contains(filePath, StringComparer.OrdinalIgnoreCase))
            _quickShareFiles.Add(filePath);
    }

    public QuickShareStatus StartQuickShareServer(int port = 5189)
    {
        if (_quickShareListener != null) return GetQuickShareStatus();

        try
        {
            Directory.CreateDirectory(_quickShareInboxDir);
            _quickSharePin = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
            string lanIp = GetPrimaryLanIp();

            _quickShareCts = new CancellationTokenSource();
            _quickShareListener = new TcpListener(IPAddress.Any, port);
            _quickShareListener.Start();
            _quickShareUrl = $"http://{lanIp}:{port}/share/{_quickSharePin}";

            _ = Task.Run(() => RunQuickShareLoopAsync(_quickShareListener, _quickShareCts.Token));
            return GetQuickShareStatus();
        }
        catch (Exception ex)
        {
            _quickShareListener = null;
            return new QuickShareStatus(false, $"Error: {ex.Message}", "—", _quickShareFiles.Count, "Could not bind Quick Share port.");
        }
    }

    public void StopQuickShareServer()
    {
        try { _quickShareCts?.Cancel(); } catch { }
        try { _quickShareListener?.Stop(); } catch { }
        _quickShareListener = null;
        _quickShareUrl = "";
        _quickSharePin = "";
    }

    private async Task RunQuickShareLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(ct);
                using var stream = client.GetStream();
                byte[] buf = new byte[4096];
                int read = await stream.ReadAsync(buf, ct);
                if (read <= 0) continue;
                string req = Encoding.UTF8.GetString(buf, 0, read);
                string firstLine = req.Split("\r\n")[0];
                string[] parts = firstLine.Split(' ');
                string path = parts.Length >= 2 ? parts[1] : "/";

                if (path.StartsWith($"/download/{_quickSharePin}/", StringComparison.Ordinal))
                {
                    if (int.TryParse(path.Split('/').Last(), out int idx) && idx >= 0 && idx < _quickShareFiles.Count && File.Exists(_quickShareFiles[idx]))
                    {
                        string file = _quickShareFiles[idx];
                        byte[] data = await File.ReadAllBytesAsync(file, ct);
                        string hdr = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=\"{Path.GetFileName(file)}\"\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n";
                        await stream.WriteAsync(Encoding.UTF8.GetBytes(hdr), ct);
                        await stream.WriteAsync(data, ct);
                        continue;
                    }
                }

                var sb = new StringBuilder();
                sb.Append("<!doctype html><html><head><meta name='viewport' content='width=device-width,initial-scale=1'><title>FANZi Offline Quick Share</title>");
                sb.Append("<style>body{background:#050b17;color:#e6f1ff;font-family:sans-serif;padding:20px}a{color:#38bdf8;display:block;padding:12px;margin:8px 0;background:#0f1d36;border:1px solid #26487a;border-radius:10px;text-decoration:none}</style></head><body>");
                sb.Append($"<h2>⚡ FANZi Offline Quick Share (PIN {_quickSharePin})</h2><p>Zero internet / zero mobile data direct Wi-Fi beam.</p>");
                if (_quickShareFiles.Count == 0)
                    sb.Append("<p>No files staged yet on PC. Stage a file in FANZi Vault &amp; Share.</p>");
                else
                {
                    for (int i = 0; i < _quickShareFiles.Count; i++)
                        sb.Append($"<a href='/download/{_quickSharePin}/{i}'>⬇ {WebUtility.HtmlEncode(Path.GetFileName(_quickShareFiles[i]))}</a>");
                }
                sb.Append("</body></html>");
                byte[] html = Encoding.UTF8.GetBytes(sb.ToString());
                string respHdr = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {html.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(respHdr), ct);
                await stream.WriteAsync(html, ct);
            }
            catch { if (ct.IsCancellationRequested) break; }
        }
    }

    public void Dispose()
    {
        StopQuickShareServer();
        LockVault();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static byte[] DeriveKey(string pin, byte[] salt)
        => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, 100_000, HashAlgorithmName.SHA256, 32);

    private static SmartCleanupCard BuildCard(string cat, string title, string desc, List<SmartCleanupItem> items)
    {
        long total = items.Sum(i => i.SizeBytes);
        return new SmartCleanupCard(cat, title, desc, items.Count, total, FormatBytes(total), items.Take(40).ToList());
    }

    private static void CollectFilesSafe(string dir, List<FileInfo> acc, int maxFiles, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0 && acc.Count < maxFiles)
        {
            ct.ThrowIfCancellationRequested();
            string cur = stack.Pop();
            try
            {
                foreach (var f in new DirectoryInfo(cur).EnumerateFiles())
                {
                    acc.Add(f);
                    if (acc.Count >= maxFiles) return;
                }
                foreach (var d in new DirectoryInfo(cur).EnumerateDirectories())
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) == 0 && !d.Name.StartsWith('.'))
                        stack.Push(d.FullName);
                }
            }
            catch { }
        }
    }

    private static string? ComputeSha256Safe(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(fs));
        }
        catch { return null; }
    }

    private static string ClassifyFile(string ext) => ext.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp" => "Image",
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" => "Video",
        ".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" => "Audio",
        ".pdf" or ".docx" or ".xlsx" or ".txt" or ".md" => "Document",
        ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => "Archive",
        ".apk" or ".exe" or ".msi" => "App/Installer",
        _ => "File"
    };

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes} B";
    }

    private static string GetPrimaryLanIp()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet))
            {
                var ip = nic.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address));
                if (ip != null) return ip.Address.ToString();
            }
        }
        catch { }
        return "127.0.0.1";
    }
}
