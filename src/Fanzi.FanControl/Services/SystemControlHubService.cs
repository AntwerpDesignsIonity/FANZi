using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

public sealed record StayAwakeBlockerEntry(
    string Category,
    string SourceType,
    string Name,
    string Detail,
    bool IsPowerCfgRequest);

public sealed record ScheduledPowerStatus(
    bool IsScheduled,
    string Action,
    DateTimeOffset TriggerAtUtc,
    string RemainingText,
    bool FanziStayAwakeActive,
    bool FanziKeepDisplayAwake);

public sealed record ClipboardHistoryEntry(
    string Id,
    string Format,
    string Preview,
    string FullText,
    int SizeChars,
    string CapturedAt,
    bool IsPinned,
    string Category = "Text",
    long CapturedUtcTicks = 0)
{
    public string PinLabel => IsPinned ? "📌 Pinned" : "Pin";
    public string MetaSummary => IsPinned
        ? $"📌 PINNED · {Category} · {SizeChars:N0} chars · {CapturedAt}"
        : $"{Category} · {SizeChars:N0} chars · {CapturedAt}";
}

public sealed record ClipboardSnapshot(
    string Format,
    int SizeChars,
    string CurrentText,
    IReadOnlyList<ClipboardHistoryEntry> History,
    string Category = "Text",
    int AutoCapturedCount = 0);

public sealed record RadioConnectionEntry(
    string Name,
    string Kind,
    string State,
    bool IsEnabled,
    string Description);

public sealed record DisplayModeEntry(
    int Width,
    int Height,
    int RefreshHz,
    int BitsPerPixel,
    bool IsCurrent,
    string Label);

public sealed record DisplayOverview(
    DisplayModeEntry CurrentMode,
    int WindowsDpiPercent,
    IReadOnlyList<DisplayModeEntry> SupportedModes);

/// <summary>
/// v6.3.0 System Control Hub:
/// 1) Sleep / Hibernate AC+DC Timers, Scheduled Countdown, FANZi Stay-Awake Lock &amp; Stay-Awake Process Detector
/// 2) Native FANZi Clipboard Manager &amp; Live Clipboard History Viewer (Win32 user32/kernel32)
/// 3) Master Wireless &amp; Network Connection Toggles (Wi-Fi, Bluetooth, Ethernet, All Connections)
/// 4) Screen Resolution &amp; Refresh Rate Changer + Windows DPI / Viewport Scaling
/// </summary>
public sealed class SystemControlHubService : IDisposable
{
    private readonly string _pinsFilePath;
    private readonly string _historyFilePath;
    private readonly object _clipLock = new();
    private readonly List<ClipboardHistoryEntry> _history = new();
    private string _lastPolledSignature = "";
    private uint _lastSequenceNumber;
    private int _autoCapturedSessionCount;

    private bool _fanziStayAwakeSystem;
    private bool _fanziStayAwakeDisplay;
    private CancellationTokenSource? _countdownCts;
    private string _scheduledAction = "";
    private DateTimeOffset _scheduledAtUtc = DateTimeOffset.MinValue;

    public SystemControlHubService(string? customDataDir = null)
    {
        string baseDir = string.IsNullOrWhiteSpace(customDataDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FANZI")
            : customDataDir;
        Directory.CreateDirectory(baseDir);
        _pinsFilePath = Path.Combine(baseDir, "clipboard_pins.json");
        _historyFilePath = Path.Combine(baseDir, "clipboard_history.json");
        LoadPinnedClips();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 1. SLEEP / HIBERNATE AC+DC TIMERS, STAY-AWAKE LOCK, COUNTDOWN & DETECTOR
    // ══════════════════════════════════════════════════════════════════════════

    [Flags]
    private enum ExecutionState : uint
    {
        ES_SYSTEM_REQUIRED = 0x00000001,
        ES_DISPLAY_REQUIRED = 0x00000002,
        ES_CONTINUOUS = 0x80000000
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern ExecutionState SetThreadExecutionState(ExecutionState esFlags);

    public (bool Ok, string Message) SetPowerTimers(int displayAc, int sleepAc, int hibernateAc, int displayDc, int sleepDc, int hibernateDc)
    {
        if (!OperatingSystem.IsWindows()) return (false, "Windows powercfg required.");
        int dAc = Math.Clamp(displayAc, 0, 600);
        int sAc = Math.Clamp(sleepAc, 0, 600);
        int hAc = Math.Clamp(hibernateAc, 0, 600);
        int dDc = Math.Clamp(displayDc, 0, 600);
        int sDc = Math.Clamp(sleepDc, 0, 600);
        int hDc = Math.Clamp(hibernateDc, 0, 600);

        bool ok = RunProcessOk("powercfg.exe", $"/change monitor-timeout-ac {dAc}")
               && RunProcessOk("powercfg.exe", $"/change standby-timeout-ac {sAc}")
               && RunProcessOk("powercfg.exe", $"/change hibernate-timeout-ac {hAc}");
        RunProcessOk("powercfg.exe", $"/change monitor-timeout-dc {dDc}");
        RunProcessOk("powercfg.exe", $"/change standby-timeout-dc {sDc}");
        RunProcessOk("powercfg.exe", $"/change hibernate-timeout-dc {hDc}");

        return (ok, ok
            ? $"Updated Power Timers — AC: Display {FmtMin(dAc)}, Sleep {FmtMin(sAc)}, Hibernate {FmtMin(hAc)} | Battery: Display {FmtMin(dDc)}, Sleep {FmtMin(sDc)}, Hibernate {FmtMin(hDc)}."
            : "Failed to apply powercfg sleep/hibernate timers.");
    }

    public (bool Ok, string Message) DisableAllSleepAndHibernateTimers()
        => SetPowerTimers(0, 0, 0, 0, 0, 0);

    public (bool Ok, string Message) SetFanziStayAwake(bool keepSystemAwake, bool keepDisplayAwake)
    {
        _fanziStayAwakeSystem = keepSystemAwake;
        _fanziStayAwakeDisplay = keepDisplayAwake;
        if (OperatingSystem.IsWindows())
        {
            ExecutionState flags = ExecutionState.ES_CONTINUOUS;
            if (keepSystemAwake) flags |= ExecutionState.ES_SYSTEM_REQUIRED;
            if (keepDisplayAwake) flags |= ExecutionState.ES_DISPLAY_REQUIRED;
            SetThreadExecutionState(flags);
        }
        return (true, keepSystemAwake || keepDisplayAwake
            ? $"FANZi Stay-Awake Lock ENGAGED (System={keepSystemAwake}, Display={keepDisplayAwake})."
            : "FANZi Stay-Awake Lock released — Windows sleep timers resume normally.");
    }

    public ScheduledPowerStatus GetScheduledPowerStatus()
    {
        bool active = _countdownCts != null && !_countdownCts.IsCancellationRequested && _scheduledAtUtc > DateTimeOffset.UtcNow;
        string rem = active
            ? $"{(int)(_scheduledAtUtc - DateTimeOffset.UtcNow).TotalMinutes:D2}m {(_scheduledAtUtc - DateTimeOffset.UtcNow).Seconds:D2}s remaining"
            : "No countdown active";
        return new ScheduledPowerStatus(active, active ? _scheduledAction : "None", _scheduledAtUtc, rem, _fanziStayAwakeSystem, _fanziStayAwakeDisplay);
    }

    public (bool Ok, ScheduledPowerStatus Status, string Message) SchedulePowerAction(string action, int delayMinutes)
    {
        CancelScheduledPowerAction();
        int mins = Math.Clamp(delayMinutes, 1, 480);
        string act = (action ?? "Sleep").Trim();
        _scheduledAction = act;
        _scheduledAtUtc = DateTimeOffset.UtcNow.AddMinutes(mins);
        _countdownCts = new CancellationTokenSource();
        var token = _countdownCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(mins), token);
                if (token.IsCancellationRequested) return;
                if (act.Equals("Hibernate", StringComparison.OrdinalIgnoreCase)) PowerMonitorService.HibernateNow();
                else if (act.Equals("DisplayOff", StringComparison.OrdinalIgnoreCase)) PowerMonitorService.TurnOffDisplayNow();
                else PowerMonitorService.SleepNow();
            }
            catch (OperationCanceledException) { }
        }, token);

        var st = GetScheduledPowerStatus();
        return (true, st, $"Scheduled {act} in {mins} minute(s) (triggers at {_scheduledAtUtc.ToLocalTime():HH:mm:ss}).");
    }

    public (bool Ok, string Message) CancelScheduledPowerAction()
    {
        try { _countdownCts?.Cancel(); } catch { }
        try { _countdownCts?.Dispose(); } catch { }
        _countdownCts = null;
        _scheduledAction = "";
        _scheduledAtUtc = DateTimeOffset.MinValue;
        return (true, "Canceled scheduled Sleep/Hibernate countdown timer.");
    }

    public async Task<IReadOnlyList<StayAwakeBlockerEntry>> DetectStayAwakeProcessesAsync(CancellationToken ct = default)
    {
        var results = new List<StayAwakeBlockerEntry>();
        if (_fanziStayAwakeSystem || _fanziStayAwakeDisplay)
        {
            results.Add(new StayAwakeBlockerEntry(
                _fanziStayAwakeDisplay ? "DISPLAY + SYSTEM" : "SYSTEM",
                "FANZi Internal",
                "Fanzi.FanControl",
                "FANZi Stay-Awake Lock is currently enabled by you.",
                false));
        }

        if (OperatingSystem.IsWindows())
        {
            string raw = await RunCommandCaptureAsync("powercfg.exe", "/requests", 4000, ct);
            if (raw.Contains("elevated", StringComparison.OrdinalIgnoreCase) || raw.Contains("administrator", StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new StayAwakeBlockerEntry("INFO", "Windows PowerCfg", "powercfg /requests",
                    "Run FANZi as Administrator to read kernel driver wake requests; active user-space awake apps scanned below.", false));
            }
            else
            {
                results.AddRange(ParsePowerCfgRequests(raw));
            }

            // Detect known stay-awake / media / streaming / game launcher utilities currently running
            var knownAwake = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["PowerToys.Awake"] = "PowerToys Awake utility actively preventing sleep",
                ["caffeinate"] = "Caffeinate keep-awake utility running",
                ["obs64"] = "OBS Studio recording/streaming keeps display & system awake",
                ["vlc"] = "VLC Media Player may inhibit display & sleep during playback",
                ["steam"] = "Steam Client (active downloads / game hooks)",
                ["discord"] = "Discord voice/stream audio pipeline",
                ["Teams"] = "Microsoft Teams call/screen-share stay-awake hook",
                ["ms-teams"] = "Microsoft Teams active session",
                ["Zoom"] = "Zoom meeting stay-awake hook",
                ["qbittorrent"] = "qBittorrent (often sets prevent-sleep while transferring)",
                ["HandBrake"] = "HandBrake encoding stay-awake lock"
            };

            try
            {
                var seen = new HashSet<string>(results.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var p in Process.GetProcesses())
                {
                    if (knownAwake.TryGetValue(p.ProcessName, out string? desc) && seen.Add(p.ProcessName))
                    {
                        results.Add(new StayAwakeBlockerEntry("PROCESS-AWAKE", "Active App", p.ProcessName,
                            $"{desc} (PID {p.Id})", false));
                    }
                }
            }
            catch { }
        }

        if (results.Count == 0)
            results.Add(new StayAwakeBlockerEntry("CLEAR", "None", "No Sleep Blockers", "No processes or kernel requests are currently preventing Sleep/Hibernate.", false));

        return results;
    }

    internal static IReadOnlyList<StayAwakeBlockerEntry> ParsePowerCfgRequests(string raw)
    {
        var list = new List<StayAwakeBlockerEntry>();
        if (string.IsNullOrWhiteSpace(raw)) return list;

        string currentSection = "";
        string? pendingType = null;
        string? pendingName = null;

        void Flush(string detail)
        {
            if (!string.IsNullOrWhiteSpace(pendingName))
            {
                list.Add(new StayAwakeBlockerEntry(currentSection, pendingType ?? "REQUEST", pendingName!, detail, true));
                pendingType = null;
                pendingName = null;
            }
        }

        foreach (string rawLine in raw.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            if (line.EndsWith(':') && line.All(c => char.IsUpper(c) || c == ':' || c == ' '))
            {
                Flush("Holding active wake request");
                currentSection = line.TrimEnd(':');
                continue;
            }
            if (line.Equals("None.", StringComparison.OrdinalIgnoreCase)) continue;

            var m = Regex.Match(line, @"^\[(PROCESS|DRIVER|SERVICE)\]\s+(.+)$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                Flush("Holding active wake request");
                pendingType = m.Groups[1].Value.ToUpperInvariant();
                string rawTarget = m.Groups[2].Value.Trim();
                pendingName = Path.GetFileName(rawTarget.TrimEnd(']'));
                if (string.IsNullOrWhiteSpace(pendingName)) pendingName = rawTarget;
            }
            else if (pendingName != null)
            {
                Flush(line);
            }
        }
        Flush("Holding active wake request");
        return list;
    }

    public (bool Ok, string Message) AddPowerRequestOverride(string processOrServiceName)
    {
        if (string.IsNullOrWhiteSpace(processOrServiceName)) return (false, "Specify a process name (e.g. chrome.exe).");
        string clean = processOrServiceName.Trim();
        if (!clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) clean += ".exe";
        bool ok = RunProcessOk("powercfg.exe", $"/requestsoverride PROCESS \"{clean}\" DISPLAY SYSTEM AWAYMODE");
        return (ok, ok
            ? $"Added sleep override for {clean} (Windows will now allow Sleep/Hibernate even while it runs)."
            : $"Could not set requestsoverride for {clean} (Administrator privilege required).");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 2. NATIVE FANZI CLIPBOARD MANAGER & LIVE CLIPBOARD VIEWER
    // ══════════════════════════════════════════════════════════════════════════

    private const uint CF_BITMAP = 2;
    private const uint CF_UNICODETEXT = 13;
    private const uint CF_HDROP = 15;
    private const uint GMEM_MOVEABLE = 0x0002;

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetClipboardData(uint uFormat);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, StringBuilder? lpszFile, int cch);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    /// <summary>
    /// Zero-lock background clipboard watcher: checks Win32 GetClipboardSequenceNumber() first so
    /// OpenClipboard is NEVER called unless the user actually copied something new, plus enforces
    /// optional auto-format rules, Privacy Guard secret detection, and unpinned auto-expiry.
    /// </summary>
    public bool TryAutoPollClipboard(
        string autoRule,
        bool privacyGuard,
        int autoExpireMinutes,
        out ClipboardSnapshot snapshot,
        out string? autoActionNote)
    {
        autoActionNote = null;
        bool expiredAny = PurgeExpiredUnpinned(autoExpireMinutes);

        if (!OperatingSystem.IsWindows())
        {
            lock (_clipLock)
                snapshot = new ClipboardSnapshot("Empty", 0, "", _history.ToList(), "Empty", _autoCapturedSessionCount);
            return expiredAny;
        }

        uint seq = 0;
        try { seq = GetClipboardSequenceNumber(); } catch { }
        if (seq != 0 && seq == _lastSequenceNumber && !expiredAny)
        {
            snapshot = default!;
            return false;
        }
        _lastSequenceNumber = seq;

        var (format, rawText) = ReadRawWindowsClipboard();
        if (format == "Busy")
        {
            // Retry on next tick if another app briefly holds the clipboard
            _lastSequenceNumber = 0;
            snapshot = default!;
            return false;
        }

        string text = rawText;
        string category = ClassifyClipboardContent(format, text);

        if (format == "Text" && !string.IsNullOrEmpty(text) && !(privacyGuard && category == "Secret / Key"))
        {
            string? transformed = ApplyAutoRuleIfApplicable(text, autoRule, out string? ruleLabel);
            if (!string.IsNullOrEmpty(transformed) && transformed != text)
            {
                text = transformed;
                category = ClassifyClipboardContent(format, text);
                if (WriteRawWindowsClipboardText(text))
                {
                    try { _lastSequenceNumber = GetClipboardSequenceNumber(); } catch { }
                    autoActionNote = $"Auto-formatted on copy: {ruleLabel}";
                }
            }
        }

        lock (_clipLock)
        {
            bool addedNew = false;
            if (format != "Empty" && !string.IsNullOrEmpty(text))
            {
                string sig = $"{format}:{text.Length}:{(text.Length > 80 ? text[..80] : text)}";
                if (sig != _lastPolledSignature)
                {
                    _lastPolledSignature = sig;
                    if (autoExpireMinutes == -1)
                    {
                        // Pinned-Only mode: update live viewer without storing unpinned history
                    }
                    else if (privacyGuard && category == "Secret / Key")
                    {
                        autoActionNote = "Privacy Guard: Detected API key / secret — skipped saving to disk history.";
                    }
                    else
                    {
                        RecordHistoryEntryUnsafe(format, text, pinned: false, category);
                        _autoCapturedSessionCount++;
                        addedNew = true;
                    }
                }
            }

            snapshot = new ClipboardSnapshot(format, text.Length, text, _history.ToList(), category, _autoCapturedSessionCount);
            return addedNew || expiredAny || autoActionNote is not null;
        }
    }

    public bool PurgeExpiredUnpinned(int autoExpireMinutes)
    {
        if (autoExpireMinutes == 0) return false;
        lock (_clipLock)
        {
            int before = _history.Count;
            if (autoExpireMinutes < 0)
            {
                _history.RemoveAll(e => !e.IsPinned);
            }
            else
            {
                long cutoff = DateTimeOffset.UtcNow.AddMinutes(-autoExpireMinutes).UtcTicks;
                _history.RemoveAll(e => !e.IsPinned && e.CapturedUtcTicks > 0 && e.CapturedUtcTicks < cutoff);
            }
            if (_history.Count != before)
            {
                SaveHistoryUnsafe();
                return true;
            }
            return false;
        }
    }

    public ClipboardSnapshot PollClipboardSnapshot()
    {
        var (format, text) = ReadRawWindowsClipboard();
        if (OperatingSystem.IsWindows())
        {
            try { _lastSequenceNumber = GetClipboardSequenceNumber(); } catch { }
        }
        string category = ClassifyClipboardContent(format, text);
        lock (_clipLock)
        {
            if (format != "Empty" && format != "Busy" && !string.IsNullOrEmpty(text))
            {
                string sig = $"{format}:{text.Length}:{(text.Length > 80 ? text[..80] : text)}";
                if (sig != _lastPolledSignature)
                {
                    _lastPolledSignature = sig;
                    RecordHistoryEntryUnsafe(format, text, pinned: false, category);
                    _autoCapturedSessionCount++;
                }
            }
            return new ClipboardSnapshot(format, text.Length, text, _history.ToList(), category, _autoCapturedSessionCount);
        }
    }

    public ClipboardSnapshot AddCustomClip(string text, bool copyToSystem = true, bool pin = false)
    {
        string clean = text ?? "";
        if (copyToSystem && OperatingSystem.IsWindows())
        {
            WriteRawWindowsClipboardText(clean);
            try { _lastSequenceNumber = GetClipboardSequenceNumber(); } catch { }
        }

        string category = ClassifyClipboardContent(string.IsNullOrEmpty(clean) ? "Empty" : "Text", clean);
        lock (_clipLock)
        {
            if (!string.IsNullOrEmpty(clean))
            {
                RecordHistoryEntryUnsafe("Text", clean, pin, category);
                _lastPolledSignature = $"Text:{clean.Length}:{(clean.Length > 80 ? clean[..80] : clean)}";
                SaveHistoryUnsafe();
                if (pin) SavePinnedClipsUnsafe();
            }
            return new ClipboardSnapshot(string.IsNullOrEmpty(clean) ? "Empty" : "Text", clean.Length, clean, _history.ToList(), category, _autoCapturedSessionCount);
        }
    }

    public (bool Ok, string Transformed, string Message, ClipboardSnapshot Snapshot) TransformAndCopyClipboard(string sourceText, string mode, bool copyToWindows = true)
    {
        string input = sourceText ?? "";
        if (string.IsNullOrWhiteSpace(input))
        {
            var cur = PollClipboardSnapshot();
            input = cur.CurrentText;
        }
        if (string.IsNullOrWhiteSpace(input))
            return (false, "", "Clipboard is empty — copy text first.", PollClipboardSnapshot());

        string result = TransformTextStatic(input, mode, out string summary);
        var snap = AddCustomClip(result, copyToSystem: copyToWindows, pin: false);
        return (true, result, summary, snap);
    }

    public (bool Ok, string FilePath, string Message) ExportHistoryMarkdown(string? customOutputPath = null)
    {
        List<ClipboardHistoryEntry> items;
        lock (_clipLock) items = _history.ToList();

        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FANZi Exports");
        Directory.CreateDirectory(folder);
        string path = string.IsNullOrWhiteSpace(customOutputPath)
            ? Path.Combine(folder, $"FANZi_Clipboard_{DateTime.Now:yyyyMMdd_HHmmss}.md")
            : customOutputPath;

        var sb = new StringBuilder();
        sb.AppendLine("# FANZi by Ionity — Automated Clipboard Export");
        sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss} · Total items: {items.Count}");
        sb.AppendLine();
        foreach (var item in items)
        {
            sb.AppendLine($"## {(item.IsPinned ? "📌 [PINNED] " : "")}{item.Category} · {item.CapturedAt} ({item.SizeChars:N0} chars)");
            sb.AppendLine("```");
            sb.AppendLine(item.FullText);
            sb.AppendLine("```");
            sb.AppendLine();
        }
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        return (true, path, $"Exported {items.Count} clipboard item(s) to {path}");
    }

    public static string ClassifyClipboardContent(string format, string text)
    {
        if (format == "Files") return "Files";
        if (format == "Image") return "Image";
        if (string.IsNullOrWhiteSpace(text)) return "Empty";

        string trimmed = text.Trim();
        if (Regex.IsMatch(trimmed, @"(^sk-[A-Za-z0-9_\-]{20,}|^ghp_[A-Za-z0-9]{25,}|^AIza[0-9A-Za-z_\-]{30,}|Bearer\s+[A-Za-z0-9\-._~+/]+=*)", RegexOptions.Multiline))
            return "Secret / Key";
        if ((trimmed.StartsWith("{") && trimmed.EndsWith("}")) || (trimmed.StartsWith("[") && trimmed.EndsWith("]")))
            return "JSON";
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
            return "URL";
        if (trimmed.Contains('\t') && trimmed.Split('\n').Length >= 2)
            return "Table / TSV";
        if (Regex.IsMatch(trimmed, @"\b(SELECT|INSERT|UPDATE|public\s+class|function\s+\w+|const\s+\w+|import\s+\w+)\b"))
            return "Code";
        if (Regex.IsMatch(trimmed, @"[\w.\-+]+@[\w.\-]+\.[A-Za-z]{2,}"))
            return "Contact / Email";
        return "Text";
    }

    private static string? ApplyAutoRuleIfApplicable(string input, string autoRule, out string? ruleLabel)
    {
        ruleLabel = null;
        return autoRule switch
        {
            "CleanText" => TransformTextStatic(input, "CleanText", out ruleLabel),
            "TsvToMarkdown" when input.Contains('\t') => TransformTextStatic(input, "TsvToMarkdown", out ruleLabel),
            "BulletSummary" when input.Contains('\t') || input.Contains("   ") => TransformTextStatic(input, "BulletSummary", out ruleLabel),
            _ => null
        };
    }

    public static string TransformTextStatic(string input, string mode, out string summary)
    {
        if (string.IsNullOrEmpty(input)) { summary = "Empty input."; return ""; }

        switch (mode)
        {
            case "CleanText":
            {
                // Strip zero-width chars, strip utm_*/fbclid/gclid tracking params, normalize horizontal spacing
                string s = Regex.Replace(input, @"[\u200B-\u200D\uFEFF]", "");
                s = Regex.Replace(s, @"([?&])(utm_[a-z_]+|fbclid|gclid|mc_eid|igshid)=[^&\s#]*", "$1", RegexOptions.IgnoreCase);
                s = Regex.Replace(s, @"[?&](?=\s|$|#)", "");
                s = Regex.Replace(s, @"[ \t]{2,}", " ");
                s = Regex.Replace(s, @"(\r?\n){3,}", Environment.NewLine + Environment.NewLine).Trim();
                summary = $"Cleaned whitespace & stripped tracking parameters ({s.Length:N0} chars).";
                return s;
            }
            case "TsvToMarkdown":
            {
                var lines = input.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
                var rows = lines
                    .Select(l => l.Contains('\t')
                        ? l.Split('\t').Select(c => c.Trim()).ToArray()
                        : Regex.Split(l.Trim(), @"\s{3,}").Select(c => c.Trim()).ToArray())
                    .Where(r => r.Length > 0)
                    .ToList();
                if (rows.Count == 0) { summary = "No rows detected."; return input; }
                int cols = rows.Max(r => r.Length);
                var sb = new StringBuilder();
                string PadRow(string[] r) => "| " + string.Join(" | ", Enumerable.Range(0, cols).Select(i => (i < r.Length ? r[i] : "").Replace("|", "\\|"))) + " |";
                sb.AppendLine(PadRow(rows[0]));
                sb.AppendLine("| " + string.Join(" | ", Enumerable.Repeat("---", cols)) + " |");
                for (int i = 1; i < rows.Count; i++) sb.AppendLine(PadRow(rows[i]));
                summary = $"Converted {rows.Count} row(s) × {cols} column(s) into a Markdown table.";
                return sb.ToString().TrimEnd();
            }
            case "TsvToCsv":
            {
                var lines = input.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
                var sb = new StringBuilder();
                int count = 0;
                foreach (var l in lines)
                {
                    var cells = l.Contains('\t') ? l.Split('\t') : Regex.Split(l.Trim(), @"\s{3,}");
                    sb.AppendLine(string.Join(",", cells.Select(c => $"\"{c.Trim().Replace("\"", "\"\"")}\"")));
                    count++;
                }
                summary = $"Converted {count} row(s) into RFC-4180 CSV.";
                return sb.ToString().TrimEnd();
            }
            case "BulletSummary":
            {
                var lines = input.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
                var sb = new StringBuilder();
                foreach (var l in lines)
                {
                    var parts = (l.Contains('\t') ? l.Split('\t') : Regex.Split(l.Trim(), @"\s{3,}"))
                        .Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
                    if (parts.Length == 0) continue;
                    if (parts.Length == 1) sb.AppendLine($"• {parts[0]}");
                    else sb.AppendLine($"• **{parts[0]}** — {string.Join(" · ", parts.Skip(1))}");
                }
                summary = $"Formatted {lines.Length} row(s) into structured bullet points.";
                return sb.ToString().TrimEnd();
            }
            case "JsonPretty":
            {
                try
                {
                    using var doc = JsonDocument.Parse(input);
                    string pretty = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
                    summary = "Formatted valid JSON with clean indentation.";
                    return pretty;
                }
                catch
                {
                    summary = "Clipboard text is not valid JSON — kept original.";
                    return input;
                }
            }
            case "ExtractEntities":
            {
                var urls = Regex.Matches(input, @"https?://[^\s""'<>)]+").Select(m => m.Value).Distinct().ToList();
                var emails = Regex.Matches(input, @"[\w.\-+]+@[\w.\-]+\.[A-Za-z]{2,}").Select(m => m.Value).Distinct().ToList();
                var amounts = Regex.Matches(input, @"(?:\bR|\$|\€|\£)\s?\d[\d,.\s]*[kKmMbB]?(?:/yr|/mo)?|\b\d+(?:\.\d+)?%").Select(m => m.Value.Trim()).Distinct().ToList();
                var sb = new StringBuilder();
                if (urls.Count > 0) { sb.AppendLine("URLs:"); foreach (var u in urls) sb.AppendLine($"  • {u}"); }
                if (emails.Count > 0) { sb.AppendLine("Emails:"); foreach (var e in emails) sb.AppendLine($"  • {e}"); }
                if (amounts.Count > 0) { sb.AppendLine("Figures & Metrics:"); foreach (var a in amounts) sb.AppendLine($"  • {a}"); }
                if (sb.Length == 0) { summary = "No URLs, emails, or currency/metric figures found."; return input; }
                summary = $"Extracted {urls.Count} URL(s), {emails.Count} email(s), and {amounts.Count} figure(s).";
                return sb.ToString().TrimEnd();
            }
            default:
                summary = "Copied as-is.";
                return input;
        }
    }

    public (bool Ok, string Message) RestoreClipToWindows(string id)
    {
        lock (_clipLock)
        {
            var entry = _history.FirstOrDefault(e => e.Id == id);
            if (entry == null) return (false, "Clip entry not found.");
            bool ok = !OperatingSystem.IsWindows() || WriteRawWindowsClipboardText(entry.FullText);
            if (ok && OperatingSystem.IsWindows())
            {
                try { _lastSequenceNumber = GetClipboardSequenceNumber(); } catch { }
            }
            return (ok, ok ? $"Copied '{entry.Preview}' back to Windows Clipboard." : "Failed to write to Windows Clipboard.");
        }
    }

    public ClipboardHistoryEntry? GetClipById(string id)
    {
        lock (_clipLock) return _history.FirstOrDefault(e => e.Id == id);
    }

    public ClipboardSnapshot TogglePinClip(string id)
    {
        lock (_clipLock)
        {
            int idx = _history.FindIndex(e => e.Id == id);
            if (idx >= 0)
            {
                _history[idx] = _history[idx] with { IsPinned = !_history[idx].IsPinned };
                SavePinnedClipsUnsafe();
                SaveHistoryUnsafe();
            }
            return new ClipboardSnapshot("Text", 0, "", _history.ToList(), "Text", _autoCapturedSessionCount);
        }
    }

    public ClipboardSnapshot DeleteClip(string id)
    {
        lock (_clipLock)
        {
            _history.RemoveAll(e => e.Id == id);
            SavePinnedClipsUnsafe();
            SaveHistoryUnsafe();
            return new ClipboardSnapshot("Text", 0, "", _history.ToList(), "Text", _autoCapturedSessionCount);
        }
    }

    public (bool Ok, string Message) ClearSystemAndHistoryClipboard(bool clearHistory = true)
    {
        bool clearedWin = false;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (OpenClipboard(IntPtr.Zero))
                {
                    try { clearedWin = EmptyClipboard(); }
                    finally { CloseClipboard(); }
                }
                _lastSequenceNumber = GetClipboardSequenceNumber();
            }
            catch { }
        }
        lock (_clipLock)
        {
            _lastPolledSignature = "";
            if (clearHistory)
            {
                _history.RemoveAll(e => !e.IsPinned);
                SaveHistoryUnsafe();
            }
        }
        return (true, clearedWin
            ? "Windows Clipboard wiped & unpinned FANZi clipboard history cleared."
            : "FANZi clipboard history cleared.");
    }

    private void RecordHistoryEntryUnsafe(string format, string fullText, bool pinned, string category = "Text")
    {
        // Deduplicate against any identical recent entry (promote to top & preserve pin)
        int existingIdx = _history.FindIndex(e => e.FullText == fullText && e.Format == format);
        if (existingIdx == 0)
        {
            if (pinned && !_history[0].IsPinned)
                _history[0] = _history[0] with { IsPinned = true };
            return;
        }
        bool wasPinned = pinned;
        if (existingIdx > 0)
        {
            wasPinned = pinned || _history[existingIdx].IsPinned;
            _history.RemoveAt(existingIdx);
        }

        string preview = fullText.Replace("\r", " ").Replace("\n", " ").Replace("\t", " · ").Trim();
        while (preview.Contains("  ")) preview = preview.Replace("  ", " ");
        if (preview.Length > 96) preview = preview[..96] + "...";

        _history.Insert(0, new ClipboardHistoryEntry(
            Guid.NewGuid().ToString("N")[..8],
            format,
            preview,
            fullText,
            fullText.Length,
            DateTime.Now.ToString("HH:mm:ss"),
            wasPinned,
            category,
            DateTimeOffset.UtcNow.UtcTicks));

        // Keep max 50 items (never evict pinned)
        while (_history.Count > 50)
        {
            int removeIdx = _history.FindLastIndex(e => !e.IsPinned);
            if (removeIdx < 0) break;
            _history.RemoveAt(removeIdx);
        }
        SaveHistoryUnsafe();
    }

    private static (string Format, string Text) ReadRawWindowsClipboard()
    {
        if (!OperatingSystem.IsWindows()) return ("Empty", "");
        try
        {
            if (!OpenClipboard(IntPtr.Zero)) return ("Busy", "");
            try
            {
                if (IsClipboardFormatAvailable(CF_UNICODETEXT))
                {
                    IntPtr hData = GetClipboardData(CF_UNICODETEXT);
                    if (hData != IntPtr.Zero)
                    {
                        IntPtr ptr = GlobalLock(hData);
                        if (ptr != IntPtr.Zero)
                        {
                            try
                            {
                                string s = Marshal.PtrToStringUni(ptr) ?? "";
                                return ("Text", s.Length > 24000 ? s[..24000] : s);
                            }
                            finally { GlobalUnlock(hData); }
                        }
                    }
                }
                if (IsClipboardFormatAvailable(CF_HDROP))
                {
                    IntPtr hDrop = GetClipboardData(CF_HDROP);
                    if (hDrop != IntPtr.Zero)
                    {
                        uint count = DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
                        var files = new List<string>();
                        for (uint i = 0; i < Math.Min(count, 25u); i++)
                        {
                            var sb = new StringBuilder(520);
                            if (DragQueryFile(hDrop, i, sb, sb.Capacity) > 0)
                                files.Add(sb.ToString());
                        }
                        if (files.Count > 0)
                            return ("Files", string.Join(Environment.NewLine, files));
                    }
                    return ("Files", "(File Drop List copied on Windows Clipboard)");
                }
                if (IsClipboardFormatAvailable(CF_BITMAP)) return ("Image", "(Bitmap Screenshot / Image copied on Windows Clipboard)");
                return ("Empty", "");
            }
            finally { CloseClipboard(); }
        }
        catch { return ("Empty", ""); }
    }

    private static bool WriteRawWindowsClipboardText(string text)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            if (!OpenClipboard(IntPtr.Zero)) return false;
            try
            {
                EmptyClipboard();
                byte[] bytes = Encoding.Unicode.GetBytes((text ?? "") + "\0");
                IntPtr hGlobal = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
                if (hGlobal == IntPtr.Zero) return false;
                IntPtr ptr = GlobalLock(hGlobal);
                if (ptr == IntPtr.Zero) return false;
                try { Marshal.Copy(bytes, 0, ptr, bytes.Length); }
                finally { GlobalUnlock(hGlobal); }
                return SetClipboardData(CF_UNICODETEXT, hGlobal) != IntPtr.Zero;
            }
            finally { CloseClipboard(); }
        }
        catch { return false; }
    }

    private void LoadPinnedClips()
    {
        try
        {
            if (File.Exists(_historyFilePath))
            {
                var saved = JsonSerializer.Deserialize<List<ClipboardHistoryEntry>>(File.ReadAllText(_historyFilePath));
                if (saved != null) _history.AddRange(saved.Take(50));
            }
            if (File.Exists(_pinsFilePath))
            {
                var pins = JsonSerializer.Deserialize<List<ClipboardHistoryEntry>>(File.ReadAllText(_pinsFilePath));
                if (pins != null)
                {
                    foreach (var p in pins.Where(x => x.IsPinned))
                    {
                        if (_history.All(h => h.FullText != p.FullText))
                            _history.Add(p);
                    }
                }
            }
        }
        catch { }
    }

    private void SaveHistoryUnsafe()
    {
        try
        {
            var snapshot = _history.Take(50).ToList();
            File.WriteAllText(_historyFilePath, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private void SavePinnedClipsUnsafe()
    {
        try
        {
            var pins = _history.Where(e => e.IsPinned).Take(25).ToList();
            File.WriteAllText(_pinsFilePath, JsonSerializer.Serialize(pins, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 3. WI-FI, BLUETOOTH, ETHERNET & ALL CONNECTIONS MASTER SWITCHES
    // ══════════════════════════════════════════════════════════════════════════

    public async Task<IReadOnlyList<RadioConnectionEntry>> GetConnectionStatesAsync(CancellationToken ct = default)
    {
        var list = new List<RadioConnectionEntry>();

        // 1) Network interfaces (Wi-Fi, Ethernet, VPN)
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Tunnel))
            {
                string kind = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi"
                    : nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? "Ethernet"
                    : "Network";
                bool up = nic.OperationalStatus == OperationalStatus.Up;
                list.Add(new RadioConnectionEntry(nic.Name, kind, nic.OperationalStatus.ToString(), up, nic.Description));
            }
        }
        catch { }

        // 2) WinRT Radio states (Wi-Fi & Bluetooth radios)
        if (OperatingSystem.IsWindows())
        {
            const string ps = @"
try {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    $null = [Windows.Devices.Radios.Radio,Windows.System.Devices,ContentType=WindowsRuntime]
    $asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
    $op = [Windows.Devices.Radios.Radio]::GetRadiosAsync()
    $task = $asTask.MakeGenericMethod([System.Collections.Generic.IReadOnlyList[Windows.Devices.Radios.Radio]]).Invoke($null, @($op))
    $radios = $task.GetAwaiter().GetResult()
    $radios | ForEach-Object { [PSCustomObject]@{ Name=$_.Name; Kind=$_.Kind.ToString(); State=$_.State.ToString() } } | ConvertTo-Json -Compress
} catch { '[]' }
";
            string json = await RunPowerShellInlineAsync(ps, 4500, ct);
            if (!string.IsNullOrWhiteSpace(json) && json.StartsWith('[') || json.StartsWith('{'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    var elems = doc.RootElement.ValueKind == JsonValueKind.Array
                        ? doc.RootElement.EnumerateArray().ToList()
                        : new List<JsonElement> { doc.RootElement };
                    foreach (var el in elems)
                    {
                        string name = el.TryGetProperty("Name", out var n) ? n.GetString() ?? "Radio" : "Radio";
                        string kind = el.TryGetProperty("Kind", out var k) ? k.GetString() ?? "Radio" : "Radio";
                        string state = el.TryGetProperty("State", out var s) ? s.GetString() ?? "Unknown" : "Unknown";
                        list.Add(new RadioConnectionEntry($"{name} (Radio)", kind, state, state.Equals("On", StringComparison.OrdinalIgnoreCase), $"WinRT {kind} Radio"));
                    }
                }
                catch { }
            }
        }

        return list;
    }

    public async Task<(bool Ok, string Message)> SetRadioKindStateAsync(string radioKind, bool enable, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) return (false, "Windows required.");
        string targetState = enable ? "On" : "Off";
        string ps = $@"
try {{
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    $null = [Windows.Devices.Radios.Radio,Windows.System.Devices,ContentType=WindowsRuntime]
    $asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {{ $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' }})[0]
    $op = [Windows.Devices.Radios.Radio]::GetRadiosAsync()
    $radios = $asTask.MakeGenericMethod([System.Collections.Generic.IReadOnlyList[Windows.Devices.Radios.Radio]]).Invoke($null, @($op)).GetAwaiter().GetResult()
    $hit = $radios | Where-Object {{ $_.Kind.ToString() -eq '{radioKind}' }}
    if (-not $hit) {{ Write-Output 'NOT_FOUND'; exit 0 }}
    foreach ($r in $hit) {{
        $resOp = $r.SetStateAsync([Windows.Devices.Radios.RadioState]::{targetState})
        $null = $asTask.MakeGenericMethod([Windows.Devices.Radios.RadioAccessStatus]).Invoke($null, @($resOp)).GetAwaiter().GetResult()
    }}
    Write-Output 'OK'
}} catch {{ Write-Output ('ERR:' + $_.Exception.Message) }}
";
        string result = await RunPowerShellInlineAsync(ps, 5000, ct);
        if (result.Contains("OK", StringComparison.Ordinal))
            return (true, $"{radioKind} radio switched {(enable ? "ON" : "OFF")}.");

        // Fallback via netsh for Wi-Fi adapter
        if (radioKind.Equals("WiFi", StringComparison.OrdinalIgnoreCase))
        {
            var wifiNic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
            if (wifiNic != null)
            {
                bool ok = RunProcessOk("netsh.exe", $"interface set interface \"{wifiNic.Name}\" admin={(enable ? "enabled" : "disabled")}");
                return (ok, ok ? $"Wi-Fi adapter '{wifiNic.Name}' {(enable ? "ENABLED" : "DISABLED")}." : "Wi-Fi toggle requires Administrator privilege.");
            }
        }
        return (false, $"{radioKind} toggle status: {(string.IsNullOrWhiteSpace(result) ? "No compatible radio hardware found" : result)}");
    }

    public Task<(bool Ok, string Message)> SetAdapterStateAsync(string interfaceName, bool enable)
    {
        if (string.IsNullOrWhiteSpace(interfaceName)) return Task.FromResult((false, "Select a network adapter."));
        bool ok = RunProcessOk("netsh.exe", $"interface set interface \"{interfaceName.Trim()}\" admin={(enable ? "enabled" : "disabled")}");
        return Task.FromResult((ok, ok
            ? $"Adapter '{interfaceName}' {(enable ? "ENABLED" : "DISABLED")}."
            : $"Failed to toggle '{interfaceName}' (Administrator rights required)."));
    }

    public async Task<(bool Ok, string Message)> SetAllConnectionsStateAsync(bool enable, CancellationToken ct = default)
    {
        var w = await SetRadioKindStateAsync("WiFi", enable, ct);
        var b = await SetRadioKindStateAsync("Bluetooth", enable, ct);
        int ethToggled = 0;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet))
        {
            if (RunProcessOk("netsh.exe", $"interface set interface \"{nic.Name}\" admin={(enable ? "enabled" : "disabled")}"))
                ethToggled++;
        }
        return (w.Ok || b.Ok || ethToggled > 0,
            $"All Connections {(enable ? "RESTORED ON" : "SWITCHED OFF")} -> Wi-Fi: {w.Message} | Bluetooth: {b.Message} | Ethernet toggled: {ethToggled}");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 4. SCREEN RESOLUTION CHANGER & WINDOWS VIEWPORT / DPI SCALING
    // ══════════════════════════════════════════════════════════════════════════

    private const int ENUM_CURRENT_SETTINGS = -1;
    private const int CDS_UPDATEREGISTRY = 0x01;
    private const int DISP_CHANGE_SUCCESSFUL = 0;
    private const int DISP_CHANGE_RESTART = 1;
    private const int DM_PELSWIDTH = 0x00080000;
    private const int DM_PELSHEIGHT = 0x00100000;
    private const int DM_DISPLAYFREQUENCY = 0x00400000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettings(ref DEVMODE devMode, int flags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    public DisplayOverview GetDisplayOverview()
    {
        if (!OperatingSystem.IsWindows())
        {
            var fallback = new DisplayModeEntry(1920, 1080, 60, 32, true, "1920 x 1080 @ 60 Hz");
            return new DisplayOverview(fallback, 100, new[] { fallback });
        }

        var curDm = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
        EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref curDm);
        var current = new DisplayModeEntry(
            (int)curDm.dmPelsWidth, (int)curDm.dmPelsHeight, (int)curDm.dmDisplayFrequency, (int)curDm.dmBitsPerPel, true,
            $"{curDm.dmPelsWidth} x {curDm.dmPelsHeight} @ {curDm.dmDisplayFrequency} Hz");

        var seen = new HashSet<string>();
        var modes = new List<DisplayModeEntry>();
        for (int i = 0; i < 600; i++)
        {
            var dm = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettings(null, i, ref dm)) break;
            if (dm.dmBitsPerPel < 32 || dm.dmPelsWidth < 800 || dm.dmPelsHeight < 600) continue;
            string key = $"{dm.dmPelsWidth}x{dm.dmPelsHeight}@{dm.dmDisplayFrequency}";
            if (!seen.Add(key)) continue;
            bool isCur = dm.dmPelsWidth == curDm.dmPelsWidth && dm.dmPelsHeight == curDm.dmPelsHeight && dm.dmDisplayFrequency == curDm.dmDisplayFrequency;
            modes.Add(new DisplayModeEntry((int)dm.dmPelsWidth, (int)dm.dmPelsHeight, (int)dm.dmDisplayFrequency, (int)dm.dmBitsPerPel, isCur,
                $"{dm.dmPelsWidth} x {dm.dmPelsHeight} @ {dm.dmDisplayFrequency} Hz{(isCur ? " (Current)" : "")}"));
        }

        var sorted = modes.OrderByDescending(m => m.Width * m.Height).ThenByDescending(m => m.RefreshHz).Take(40).ToList();
        if (sorted.Count == 0) sorted.Add(current);

        int dpiPercent = 100;
        try { dpiPercent = (int)Math.Round(GetDpiForSystem() * 100.0 / 96.0); } catch { }

        return new DisplayOverview(current, dpiPercent, sorted);
    }

    public (bool Ok, string Message) SetScreenResolution(int width, int height, int refreshHz = 0)
    {
        if (!OperatingSystem.IsWindows()) return (false, "Windows display API required.");
        if (width < 800 || height < 600) return (false, "Resolution must be at least 800 x 600.");

        var dm = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
        if (!EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm))
            return (false, "Could not query current display settings.");

        dm.dmPelsWidth = (uint)width;
        dm.dmPelsHeight = (uint)height;
        dm.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT;
        if (refreshHz >= 30)
        {
            dm.dmDisplayFrequency = (uint)refreshHz;
            dm.dmFields |= DM_DISPLAYFREQUENCY;
        }

        int res = ChangeDisplaySettings(ref dm, CDS_UPDATEREGISTRY);
        return res switch
        {
            DISP_CHANGE_SUCCESSFUL => (true, $"Screen resolution changed to {width} x {height}{(refreshHz >= 30 ? $" @ {refreshHz} Hz" : "")}."),
            DISP_CHANGE_RESTART => (true, $"Resolution {width} x {height} saved (Windows requires restart to finalize)."),
            _ => (false, $"Display driver rejected mode {width} x {height} @ {refreshHz} Hz (code {res}). Pick a supported mode from the dropdown.")
        };
    }

    public (bool Ok, string Message) SetWindowsDpiScalePercent(int scalePercent)
    {
        if (!OperatingSystem.IsWindows()) return (false, "Windows DPI scaling requires Windows.");
        int clamped = scalePercent switch
        {
            <= 112 => 100,
            <= 137 => 125,
            <= 162 => 150,
            <= 187 => 175,
            _ => 200
        };
        int logPixels = (int)Math.Round(96.0 * clamped / 100.0);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", writable: true);
            key?.SetValue("Win8DpiScaling", 1, RegistryValueKind.DWord);
            key?.SetValue("LogPixels", logPixels, RegistryValueKind.DWord);
            return (true, $"Windows DPI Scale set to {clamped}% ({logPixels} DPI). Sign out/in or confirm in Windows Display Settings for full shell refresh.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not update Windows DPI scale: {ex.Message}");
        }
    }

    public static void OpenWindowsDisplaySettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true }); }
        catch { }
    }

    public void Dispose()
    {
        CancelScheduledPowerAction();
        if (_fanziStayAwakeSystem || _fanziStayAwakeDisplay)
            SetFanziStayAwake(false, false);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string FmtMin(int m) => m == 0 ? "Never" : $"{m}m";

    private static bool RunProcessOk(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true
            });
            if (p == null) return false;
            p.WaitForExit(4000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static async Task<string> RunCommandCaptureAsync(string fileName, string args, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(fileName, args)
            {
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true
            });
            if (p == null) return "";
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            string stdout = await p.StandardOutput.ReadToEndAsync(cts.Token);
            string stderr = await p.StandardError.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            return string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
        }
        catch { return ""; }
    }

    private static async Task<string> RunPowerShellInlineAsync(string script, int timeoutMs, CancellationToken ct)
    {
        try
        {
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            return (await RunCommandCaptureAsync("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}", timeoutMs, ct)).Trim();
        }
        catch { return ""; }
    }
}
