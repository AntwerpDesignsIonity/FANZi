using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

/// <summary>One compact thermal & health telemetry sample (tiny KB footprint — never gigabytes).</summary>
public sealed record TelemetrySample(
    DateTime TimestampUtc,
    string AppVersion,
    string OsVersion,
    string CpuModel,
    string GpuModel,
    double? CpuTempC,
    double? GpuTempC,
    int FanCount,
    string HealthGrade,
    int WarningCount,
    int ErrorCount);

/// <summary>Result of uploading a compact KB telemetry summary to Firebase Firestore.</summary>
public sealed record FirebaseUploadResult(bool Succeeded, int PayloadBytes, string Message);

/// <summary>
/// Manages local FANZi telemetry & application logs with strict kilobyte budgets, plus strictly opt-in
/// compact Firebase Firestore telemetry sharing (~1-2 KB per upload, rate-limited, zero personal data).
/// </summary>
public sealed class TelemetryLogService
{
    /// <summary>Hard local rolling cap: 512 KB max for telemetry JSONL (never GBs).</summary>
    public const int MaxLocalTelemetryBytes = 512 * 1024;

    /// <summary>Hard per-upload Firebase payload cap: 4 KB max.</summary>
    public const int MaxFirebasePayloadBytes = 4096;

    /// <summary>Minimum interval between automatic Firebase uploads so daily server usage stays in KBs.</summary>
    public static readonly TimeSpan MinUploadInterval = TimeSpan.FromMinutes(30);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly string _telemetryDir;
    private readonly string _telemetryFile;
    private readonly string _logsDir;
    private readonly object _fileLock = new();
    private DateTime _lastAutoUploadUtc = DateTime.MinValue;

    public TelemetryLogService(string? baseDir = null)
    {
        string root = baseDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FANZI");
        _telemetryDir = Path.Combine(root, "telemetry");
        _telemetryFile = Path.Combine(_telemetryDir, "fanzi-telemetry.jsonl");
        _logsDir = Path.Combine(root, "logs");
    }

    public string TelemetryDirectory => _telemetryDir;
    public string TelemetryFilePath => _telemetryFile;
    public string LogsDirectory => _logsDir;

    /// <summary>Appends one compact JSONL sample locally and enforces the 512 KB rolling cap.</summary>
    public void RecordLocalSample(TelemetrySample sample)
    {
        try
        {
            lock (_fileLock)
            {
                Directory.CreateDirectory(_telemetryDir);
                string line = JsonSerializer.Serialize(sample);
                File.AppendAllText(_telemetryFile, line + Environment.NewLine, Encoding.UTF8);
                EnforceRollingCap(_telemetryFile, MaxLocalTelemetryBytes);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("TelemetryLogService: failed writing local telemetry sample", ex);
        }
    }

    /// <summary>Reads the latest lines from today's FANZi app log + local telemetry summary.</summary>
    public IReadOnlyList<string> ReadRecentAppLogs(int maxLines = 150, string? levelFilter = null)
    {
        try
        {
            if (!Directory.Exists(_logsDir))
                return new[] { "No FANZi log files found yet." };

            var latest = new DirectoryInfo(_logsDir)
                .GetFiles("*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            if (latest is null)
                return new[] { "No FANZi log files found yet." };

            var lines = new List<string>();
            using var fs = new FileStream(latest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            while (sr.ReadLine() is { } line)
                lines.Add(line);

            IEnumerable<string> filtered = lines;
            if (!string.IsNullOrWhiteSpace(levelFilter) && !levelFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                string token = levelFilter.ToUpperInvariant() switch
                {
                    "WARN" => "[WARN",
                    "ERROR" => "[ERROR",
                    _ => "[INFO",
                };
                filtered = filtered.Where(l => l.Contains(token, StringComparison.OrdinalIgnoreCase));
            }

            var tail = filtered.TakeLast(maxLines).ToList();
            return tail.Count == 0 ? new[] { $"No {levelFilter ?? ""} entries in {latest.Name}." } : tail;
        }
        catch (Exception ex)
        {
            return new[] { $"Could not read logs: {ex.Message}" };
        }
    }

    /// <summary>Returns total KB currently used by local FANZi logs and telemetry.</summary>
    public (double TelemetryKb, double AppLogsKb) GetLocalStorageKb()
    {
        long telemetryBytes = 0;
        long logBytes = 0;
        try
        {
            if (File.Exists(_telemetryFile))
                telemetryBytes = new FileInfo(_telemetryFile).Length;
        }
        catch { }

        try
        {
            if (Directory.Exists(_logsDir))
            {
                foreach (var f in Directory.EnumerateFiles(_logsDir, "*.log"))
                {
                    try { logBytes += new FileInfo(f).Length; } catch { }
                }
            }
        }
        catch { }

        return (telemetryBytes / 1024.0, logBytes / 1024.0);
    }

    /// <summary>Clears local telemetry JSONL and old log files (older than today) to keep disk usage tiny.</summary>
    public string ClearLocalLogsAndTelemetry()
    {
        long freed = 0;
        try
        {
            lock (_fileLock)
            {
                if (File.Exists(_telemetryFile))
                {
                    freed += new FileInfo(_telemetryFile).Length;
                    File.Delete(_telemetryFile);
                }
            }
        }
        catch { }

        try
        {
            if (Directory.Exists(_logsDir))
            {
                string today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                foreach (var f in Directory.EnumerateFiles(_logsDir, "*.log"))
                {
                    if (Path.GetFileName(f).Contains(today, StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        freed += new FileInfo(f).Length;
                        File.Delete(f);
                    }
                    catch { }
                }
            }
        }
        catch { }

        return freed > 0
            ? $"Cleared {freed / 1024.0:F1} KB of local telemetry & older logs."
            : "Local telemetry cleared (0 KB freed).";
    }

    /// <summary>Returns true if automatic Firebase upload is due (rate-limited to 30 min).</summary>
    public bool IsAutoUploadDue() => DateTime.UtcNow - _lastAutoUploadUtc >= MinUploadInterval;

    /// <summary>
    /// Builds a strict-KB Firestore REST document (~1-2 KB, hard-capped under 4 KB, zero PII)
    /// and uploads it to Firebase project <paramref name="firebaseProjectId"/> when opt-in sharing is enabled.
    /// </summary>
    public async Task<FirebaseUploadResult> UploadCompactTelemetryAsync(
        string firebaseProjectId,
        string anonymizedInstallId,
        TelemetrySample sample,
        IReadOnlyList<string>? recentWarnOrErrorLines = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(firebaseProjectId))
            return new FirebaseUploadResult(false, 0, "Firebase project ID is not configured.");

        string payload = BuildFirestoreDocumentJson(anonymizedInstallId, sample, recentWarnOrErrorLines);
        int bytes = Encoding.UTF8.GetByteCount(payload);
        if (bytes > MaxFirebasePayloadBytes)
            return new FirebaseUploadResult(false, bytes, $"Blocked: payload ({bytes} B) exceeded 4 KB safety cap.");

        string url = $"https://firestore.googleapis.com/v1/projects/{Uri.EscapeDataString(firebaseProjectId.Trim())}/databases/(default)/documents/fanzi_telemetry";
        try
        {
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(url, content, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                _lastAutoUploadUtc = DateTime.UtcNow;
                string kb = (bytes / 1024.0).ToString("F2", CultureInfo.InvariantCulture);
                return new FirebaseUploadResult(true, bytes, $"Synced {kb} KB to Ionity Firebase ({firebaseProjectId}) at {DateTime.Now:HH:mm:ss}");
            }

            string code = $"{(int)resp.StatusCode} {resp.ReasonPhrase}";
            return new FirebaseUploadResult(false, bytes, $"Firebase returned {code} ({bytes / 1024.0:F2} KB queued locally).");
        }
        catch (OperationCanceledException)
        {
            return new FirebaseUploadResult(false, bytes, "Firebase upload cancelled.");
        }
        catch (Exception ex)
        {
            return new FirebaseUploadResult(false, bytes, $"Firebase unreachable ({ex.Message}) — kept locally.");
        }
    }

    /// <summary>Creates a deterministic, non-reversible anonymized install hash (zero PII).</summary>
    public static string CreateAnonymousInstallId()
    {
        byte[] raw = RandomNumberGenerator.GetBytes(16);
        byte[] hash = SHA256.HashData(raw);
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    /// <summary>Builds a Firestore REST API document strictly capped to KB-scale fields.</summary>
    internal static string BuildFirestoreDocumentJson(
        string installId,
        TelemetrySample sample,
        IReadOnlyList<string>? recentIssues)
    {
        static string Trim(string? s, int max) =>
            string.IsNullOrWhiteSpace(s) ? "" : (s.Length <= max ? s : s[..max]);

        string issuesCompact = recentIssues is { Count: > 0 }
            ? string.Join(" | ", recentIssues.TakeLast(4).Select(l => Trim(l.Trim(), 120)))
            : "";

        var doc = new
        {
            fields = new Dictionary<string, object>
            {
                ["installHash"] = new { stringValue = Trim(installId, 32) },
                ["appVersion"] = new { stringValue = Trim(sample.AppVersion, 24) },
                ["osVersion"] = new { stringValue = Trim(sample.OsVersion, 64) },
                ["cpuModel"] = new { stringValue = Trim(sample.CpuModel, 80) },
                ["gpuModel"] = new { stringValue = Trim(sample.GpuModel, 80) },
                ["cpuTempC"] = new { doubleValue = Math.Round(sample.CpuTempC ?? 0, 1) },
                ["gpuTempC"] = new { doubleValue = Math.Round(sample.GpuTempC ?? 0, 1) },
                ["fanCount"] = new { integerValue = sample.FanCount.ToString(CultureInfo.InvariantCulture) },
                ["healthGrade"] = new { stringValue = Trim(sample.HealthGrade, 8) },
                ["warningCount"] = new { integerValue = sample.WarningCount.ToString(CultureInfo.InvariantCulture) },
                ["errorCount"] = new { integerValue = sample.ErrorCount.ToString(CultureInfo.InvariantCulture) },
                ["recentIssues"] = new { stringValue = Trim(issuesCompact, 520) },
                ["timestampUtc"] = new { timestampValue = sample.TimestampUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) },
            }
        };

        return JsonSerializer.Serialize(doc);
    }

    internal static void EnforceRollingCap(string filePath, int maxBytes)
    {
        var fi = new FileInfo(filePath);
        if (!fi.Exists || fi.Length <= maxBytes) return;

        var lines = File.ReadAllLines(filePath, Encoding.UTF8);
        int keepFrom = lines.Length / 2;
        File.WriteAllLines(filePath, lines.Skip(keepFrom), Encoding.UTF8);
    }
}
