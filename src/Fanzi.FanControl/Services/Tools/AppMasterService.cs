using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;

namespace Fanzi.FanControl.Services.Tools;

public sealed record StartupEntryInfo(
    string Name,
    string Command,
    string Location,        // "HKCU Run", "HKLM Run", "Startup Folder"
    bool IsEnabled,
    string RegistrySubKey,
    bool IsMachineWide)
{
    public string StatusBadge => IsEnabled ? "ENABLED" : "DISABLED";
    public string StatusColor => IsEnabled ? "#34D399" : "#94A3B8";
    public string ToggleLabel => IsEnabled ? "Disable" : "Enable";
}

public sealed record InstalledAppInfo(
    string DisplayName,
    string Publisher,
    string Version,
    long EstimatedSizeKb,
    string UninstallString,
    string InstallLocation)
{
    public string SizeDisplay => EstimatedSizeKb <= 0
        ? "—"
        : EstimatedSizeKb >= 1024
            ? string.Create(CultureInfo.InvariantCulture, $"{EstimatedSizeKb / 1024.0:F1} MB")
            : $"{EstimatedSizeKb} KB";
    public string Subtitle => $"{(string.IsNullOrWhiteSpace(Publisher) ? "Unknown Publisher" : Publisher)} · v{(string.IsNullOrWhiteSpace(Version) ? "—" : Version)}";
}

/// <summary>
/// IONITY App Master — Startup Manager (Autoruns Lite) + Clean App Uninstaller &amp; Leftover Scanner (Revo Lite).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AppMasterService
{
    private const string RunSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunDisabledBackupKey = @"SOFTWARE\FANZI\DisabledStartup";

    // ── Startup Manager ──────────────────────────────────────────────────────

    public IReadOnlyList<StartupEntryInfo> ListStartupEntries()
    {
        var list = new List<StartupEntryInfo>();

        ReadRunKey(Registry.CurrentUser, RunSubKey, "HKCU Run", isMachine: false, isEnabled: true, list);
        ReadRunKey(Registry.LocalMachine, RunSubKey, "HKLM Run", isMachine: true, isEnabled: true, list);
        ReadRunKey(Registry.CurrentUser, RunDisabledBackupKey, "HKCU Run (Disabled by FANZi)", isMachine: false, isEnabled: false, list);

        try
        {
            var startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (Directory.Exists(startupDir))
            {
                foreach (var f in Directory.EnumerateFiles(startupDir))
                {
                    var name = Path.GetFileName(f);
                    if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new StartupEntryInfo(name, f, "Startup Folder", true, startupDir, false));
                }
            }
        }
        catch { }

        return list.OrderByDescending(x => x.IsEnabled).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public (bool Succeeded, string Message) ToggleStartupEntry(StartupEntryInfo entry)
    {
        try
        {
            if (entry.Location == "Startup Folder")
                return (false, "Open the Startup folder in Explorer to move or delete shortcut files.");

            if (entry.IsEnabled)
            {
                // Save command safely to FANZi backup key before deleting from Run so re-enable is lossless
                using (var backup = Registry.CurrentUser.CreateSubKey(RunDisabledBackupKey))
                    backup?.SetValue(entry.Name, entry.Command, RegistryValueKind.String);

                var hive = entry.IsMachineWide ? Registry.LocalMachine : Registry.CurrentUser;
                using var run = hive.OpenSubKey(entry.RegistrySubKey, writable: true);
                if (run is null)
                    return (false, "Cannot open startup registry key (run FANZi as Administrator for HKLM entries).");
                run.DeleteValue(entry.Name, throwOnMissingValue: false);
                return (true, $"Disabled startup entry '{entry.Name}' (backed up for 1-click restore).");
            }
            else
            {
                using (var run = Registry.CurrentUser.CreateSubKey(RunSubKey))
                    run?.SetValue(entry.Name, entry.Command, RegistryValueKind.String);
                using (var backup = Registry.CurrentUser.OpenSubKey(RunDisabledBackupKey, writable: true))
                    backup?.DeleteValue(entry.Name, throwOnMissingValue: false);
                return (true, $"Re-enabled startup entry '{entry.Name}'.");
            }
        }
        catch (Exception ex)
        {
            return (false, $"Startup toggle failed (HKLM requires Admin): {ex.Message}");
        }
    }

    // ── Installed Apps & Clean Uninstaller ───────────────────────────────────

    public IReadOnlyList<InstalledAppInfo> ListInstalledApps(string? searchFilter = null)
    {
        var apps = new List<InstalledAppInfo>();
        ReadUninstallHive(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", apps);
        ReadUninstallHive(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", apps);
        ReadUninstallHive(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", apps);

        var deduped = apps
            .GroupBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.EstimatedSizeKb).First());

        if (!string.IsNullOrWhiteSpace(searchFilter))
        {
            var q = searchFilter.Trim();
            deduped = deduped.Where(a =>
                a.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        return deduped.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).Take(160).ToList();
    }

    public static (bool Succeeded, string Message) LaunchUninstaller(InstalledAppInfo app)
    {
        if (string.IsNullOrWhiteSpace(app.UninstallString))
            return (false, $"No uninstaller command registered for '{app.DisplayName}'.");

        try
        {
            var cmd = app.UninstallString.Trim();
            if (cmd.StartsWith("MsiExec", StringComparison.OrdinalIgnoreCase))
            {
                var args = cmd.Length > 11 ? cmd[cmd.IndexOf(' ')..].Trim() : "";
                Process.Start(new ProcessStartInfo("msiexec.exe", args) { UseShellExecute = true });
            }
            else
            {
                Process.Start(new ProcessStartInfo("cmd.exe", $"/c start \"\" {cmd}") { UseShellExecute = false, CreateNoWindow = true });
            }
            return (true, $"Launched uninstaller for '{app.DisplayName}'. Click 'Scan Leftovers' after it finishes.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not launch uninstaller: {ex.Message}");
        }
    }

    public IReadOnlyList<string> ScanLeftoverFolders(string appName, string? publisher = null)
    {
        var tokens = ExtractSafeSearchTokens(appName, publisher);
        if (tokens.Count == 0) return Array.Empty<string>();

        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        };

        var found = new List<string>();
        foreach (var root in roots.Where(Directory.Exists))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    var name = Path.GetFileName(dir);
                    if (tokens.Any(t => name.Equals(t, StringComparison.OrdinalIgnoreCase)
                                     || (t.Length >= 5 && name.Contains(t, StringComparison.OrdinalIgnoreCase))))
                    {
                        found.Add(dir);
                    }
                }
            }
            catch { }
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
    }

    internal static IReadOnlyList<string> ExtractSafeSearchTokens(string appName, string? publisher)
    {
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "microsoft", "windows", "system", "common", "program", "inc", "llc", "ltd", "pty", "corp", "corporation", "update", "setup", "runtime", "driver", "drivers"
        };

        var raw = new List<string>();
        if (!string.IsNullOrWhiteSpace(appName))
        {
            raw.Add(appName.Trim());
            var firstWord = appName.Trim().Split(new[] { ' ', '-', '_', '(', '[' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(firstWord)) raw.Add(firstWord);
        }
        if (!string.IsNullOrWhiteSpace(publisher))
        {
            var pubWord = publisher.Trim().Split(new[] { ' ', ',', '.' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(pubWord)) raw.Add(pubWord);
        }

        return raw.Where(t => t.Length >= 4 && !blocked.Contains(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void ReadRunKey(RegistryKey hive, string subKey, string label, bool isMachine, bool isEnabled, List<StartupEntryInfo> list)
    {
        try
        {
            using var k = hive.OpenSubKey(subKey);
            if (k is null) return;
            foreach (var name in k.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var cmd = k.GetValue(name)?.ToString() ?? "";
                list.Add(new StartupEntryInfo(name, cmd, label, isEnabled, subKey, isMachine));
            }
        }
        catch { }
    }

    private static void ReadUninstallHive(RegistryKey hive, string subKey, List<InstalledAppInfo> list)
    {
        try
        {
            using var root = hive.OpenSubKey(subKey);
            if (root is null) return;
            foreach (var childName in root.GetSubKeyNames())
            {
                try
                {
                    using var appKey = root.OpenSubKey(childName);
                    if (appKey is null) continue;
                    if (appKey.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    var name = appKey.GetValue("DisplayName") as string;
                    var uninstall = appKey.GetValue("UninstallString") as string;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(uninstall)) continue;

                    var pub = appKey.GetValue("Publisher") as string ?? "";
                    var ver = appKey.GetValue("DisplayVersion") as string ?? "";
                    long sizeKb = appKey.GetValue("EstimatedSize") is int sz ? sz : 0;
                    var loc = appKey.GetValue("InstallLocation") as string ?? "";
                    list.Add(new InstalledAppInfo(name.Trim(), pub.Trim(), ver.Trim(), sizeKb, uninstall.Trim(), loc.Trim()));
                }
                catch { }
            }
        }
        catch { }
    }
}
