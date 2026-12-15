using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Fanzi.FanControl.Services;

public sealed record AppAutoProfileRule(
    string Id,
    string DisplayName,
    string ProcessNamesCsv,    // e.g. "cs2;valorant-win64-shipping;cyberpunk2077"
    string Category,           // "Gaming", "Creative", "Work"
    string FanMode,            // "Boost", "MaxCool", "Balanced", "Whisper"
    string RgbScene,           // "Hyper Rainbow", "Cyber Violet", "IONITY Cyan", "Thermal Sync"
    string PowerMode,          // "High", "Ultimate", "Balanced"
    bool BoostNetworkPriority,
    bool IsEnabled = true)
{
    public IReadOnlyList<string> NormalizedProcesses =>
        ProcessNamesCsv.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p[..^4] : p)
            .Where(p => p.Length > 0)
            .ToList();

    public string SummaryLine => $"Fan: {FanMode} · RGB: {RgbScene} · Power: {PowerMode}{(BoostNetworkPriority ? " · Net Priority" : "")}";
}

/// <summary>
/// Per-App / Per-Game Auto-Profile Engine.
/// Watches running Windows processes and matches user-configurable Gaming &amp; Creative rules to
/// automatically switch Fan Mode + RGB Scene + Power Plan + NetLimiter Priority, then reverts to
/// Whisper / Eco when the app closes.
/// </summary>
public sealed class AppAutoProfileService
{
    public static IReadOnlyList<AppAutoProfileRule> CreateDefaultRules() => new[]
    {
        new AppAutoProfileRule(
            "gaming-aaa",
            "PC Gaming (Steam / AAA)",
            "cs2;valorant-win64-shipping;cyberpunk2077;eldenring;fortniteclient-win64-shipping;cod;gta5;r5apex;dota2;leagueoflegends",
            "Gaming",
            "Boost",
            "Hyper Rainbow",
            "High",
            true,
            true),
        new AppAutoProfileRule(
            "creative-render",
            "3D & Video Rendering (Blender / Premiere / DaVinci)",
            "blender;adobe premiere pro;resolve;afterfx;cinema 4d;unrealEditor",
            "Creative",
            "MaxCool",
            "Cyber Violet",
            "High",
            false,
            true),
        new AppAutoProfileRule(
            "streaming-obs",
            "Live Streaming (OBS / Streamlabs)",
            "obs64;streamlabs obs",
            "Streaming",
            "Boost",
            "IONITY Cyan",
            "High",
            true,
            true)
    };

    public AppAutoProfileRule? DetectActiveRule(
        IEnumerable<AppAutoProfileRule> rules,
        IEnumerable<string> runningProcessNames)
    {
        var runningSet = new HashSet<string>(
            runningProcessNames.Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n),
            StringComparer.OrdinalIgnoreCase);

        foreach (var rule in rules)
        {
            if (!rule.IsEnabled) continue;
            foreach (var proc in rule.NormalizedProcesses)
            {
                if (runningSet.Contains(proc))
                    return rule;
            }
        }
        return null;
    }

    public IReadOnlyList<string> GetRunningProcessNames()
    {
        try
        {
            return Process.GetProcesses()
                .Select(p => { try { return p.ProcessName; } catch { return ""; } finally { p.Dispose(); } })
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
