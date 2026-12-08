using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Fanzi.FanControl.Services.Rgb;

/// <summary>
/// 4.7: remembers what FANZi closed for the session (services stopped, programs ended) so it can put them back when
/// FANZi exits — the vendor app gets its lights back instead of the PC staying dark. Stops made with "disable
/// autostart" are not recorded: the user asked for those to stay off.
/// </summary>
public static class TakeOverLedger
{
    private static readonly object Lock = new();
    private static readonly HashSet<string> Services = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Programs = new(StringComparer.OrdinalIgnoreCase); // exe path → product

    /// <summary>When false nothing is restored (Settings: "Give the lights back when FANZi closes").</summary>
    public static bool RestoreOnExit { get; set; } = true;

    public static void RecordService(string name)
    {
        lock (Lock) Services.Add(name);
    }

    public static void RecordProgram(string exePath, string product)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return;
        lock (Lock) Programs[exePath] = product;
    }

    public static (IReadOnlyList<string> Services, IReadOnlyList<string> Programs) Snapshot()
    {
        lock (Lock) return (Services.ToArray(), Programs.Keys.ToArray());
    }

    public static void Clear()
    {
        lock (Lock) { Services.Clear(); Programs.Clear(); }
    }

    /// <summary>
    /// Starts the recorded services again, then any recorded program that the services did not bring back. Called on
    /// exit; bounded to a few seconds; never throws. Returns the number of things started.
    /// </summary>
    public static int RestoreAll(Func<string, bool>? startService = null, Func<string, bool>? isRunning = null, Action<string>? startProgram = null)
    {
        if (!RestoreOnExit) { Clear(); return 0; }
        var (services, programs) = Snapshot();
        if (services.Count == 0 && programs.Count == 0) return 0;

        startService ??= StartService;
        isRunning ??= IsProgramRunning;
        startProgram ??= StartProgram;

        int started = 0;
        foreach (string s in services)
            try { if (startService(s)) started++; } catch (Exception ex) { AppLog.Warn($"Restore: service {s}", ex); }
        if (services.Count > 0 && startService == StartService) System.Threading.Thread.Sleep(1500);

        foreach (string exe in programs)
        {
            try
            {
                if (isRunning(exe) || !File.Exists(exe) && startProgram == StartProgram) continue;
                startProgram(exe);
                started++;
            }
            catch (Exception ex) { AppLog.Warn($"Restore: program {exe}", ex); }
        }
        AppLog.Info($"RGB: gave the lights back — restarted {started} of {services.Count + programs.Count} closed item(s).");
        Clear();
        return started;
    }

    private static bool StartService(string name)
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var p = Process.Start(new ProcessStartInfo("sc.exe", $"start \"{name}\"") { CreateNoWindow = true, UseShellExecute = false });
        p?.WaitForExit(4000);
        return p?.ExitCode == 0;
    }

    private static bool IsProgramRunning(string exePath)
    {
        string name = Path.GetFileNameWithoutExtension(exePath);
        var procs = Process.GetProcessesByName(name);
        bool any = procs.Length > 0;
        foreach (var p in procs) p.Dispose();
        return any;
    }

    private static void StartProgram(string exePath) =>
        Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exePath) ?? "" })?.Dispose();
}
