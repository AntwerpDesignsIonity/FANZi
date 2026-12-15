using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public enum WindowsBootMode
{
    Normal,
    SafeModeMinimal,
    SafeModeNetwork,
    SafeModeCommandPrompt
}

public sealed record SafeModeStatus(
    WindowsBootMode ConfiguredNextBoot,
    bool IsCurrentlyInSafeMode,
    string Summary)
{
    public string ModeLabel => ConfiguredNextBoot switch
    {
        WindowsBootMode.SafeModeMinimal => "SAFE MODE (MINIMAL)",
        WindowsBootMode.SafeModeNetwork => "SAFE MODE + NETWORKING",
        WindowsBootMode.SafeModeCommandPrompt => "SAFE MODE + COMMAND PROMPT",
        _ => "NORMAL WINDOWS BOOT"
    };

    public string ModeColor => ConfiguredNextBoot == WindowsBootMode.Normal ? "#34D399" : "#FBBF24";
}

/// <summary>
/// Windows Safe Mode Boot Controller via bcdedit.exe.
/// Safely inspects current Safe Mode boot configuration, sets Minimal / Networking / Command Prompt
/// Safe Mode for the next restart, or restores Normal Windows Boot cleanly.
/// </summary>
public sealed class SafeModeBootService
{
    public static WindowsBootMode ParseBcdEnumOutput(string? bcdOutput)
    {
        if (string.IsNullOrWhiteSpace(bcdOutput)) return WindowsBootMode.Normal;

        bool hasMinimal = false;
        bool hasNetwork = false;
        bool hasAltShell = false;

        foreach (var raw in bcdOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("safebootalternateshell", StringComparison.OrdinalIgnoreCase)
                && line.Contains("Yes", StringComparison.OrdinalIgnoreCase))
            {
                hasAltShell = true;
            }
            else if (line.StartsWith("safeboot", StringComparison.OrdinalIgnoreCase))
            {
                if (line.Contains("Network", StringComparison.OrdinalIgnoreCase)) hasNetwork = true;
                else if (line.Contains("Minimal", StringComparison.OrdinalIgnoreCase)) hasMinimal = true;
            }
        }

        if (hasNetwork) return WindowsBootMode.SafeModeNetwork;
        if (hasMinimal && hasAltShell) return WindowsBootMode.SafeModeCommandPrompt;
        if (hasMinimal) return WindowsBootMode.SafeModeMinimal;
        return WindowsBootMode.Normal;
    }

    public async Task<SafeModeStatus> GetStatusAsync(CancellationToken ct = default)
    {
        bool currentlySafe = false;
        try
        {
            // Environment variable SAFEBOOT_OPTION is set by Windows when booted in Safe Mode
            currentlySafe = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SAFEBOOT_OPTION"));
        }
        catch { }

        var (exit, stdout, _) = await RunProcessAsync("bcdedit.exe", "/enum {current}", ct);
        if (exit != 0)
        {
            return new SafeModeStatus(
                WindowsBootMode.Normal,
                currentlySafe,
                currentlySafe
                    ? "Currently running in Safe Mode (run as Admin to inspect/clear BCD boot flag)."
                    : "Normal Windows session (run FANZi as Administrator to read/change Safe Mode BCD flags).");
        }

        var mode = ParseBcdEnumOutput(stdout);
        string summary = mode == WindowsBootMode.Normal
            ? "Next restart will boot into Normal Windows."
            : $"Next restart is armed for {mode} — remember to click 'Restore Normal Boot' once finished!";
        return new SafeModeStatus(mode, currentlySafe, summary);
    }

    public async Task<(bool Succeeded, string Message)> ConfigureBootModeAsync(WindowsBootMode mode, CancellationToken ct = default)
    {
        if (mode == WindowsBootMode.Normal)
        {
            var (e1, _, err1) = await RunProcessAsync("bcdedit.exe", "/deletevalue {current} safeboot", ct);
            await RunProcessAsync("bcdedit.exe", "/deletevalue {current} safebootalternateshell", ct);
            // Exit 1 with "Element not found" simply means Normal boot was already active
            if (e1 == 0 || err1.Contains("not found", StringComparison.OrdinalIgnoreCase))
                return (true, "Normal Windows Boot restored (safeboot flag cleared).");
            return (false, $"Clearing Safe Mode requires Administrator privileges: {err1.Trim()}");
        }

        string safeArg = mode == WindowsBootMode.SafeModeNetwork ? "network" : "minimal";
        var (exit, stdout, stderr) = await RunProcessAsync("bcdedit.exe", $"/set {{current}} safeboot {safeArg}", ct);
        if (exit != 0)
            return (false, $"Setting Safe Mode requires Administrator privileges: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");

        if (mode == WindowsBootMode.SafeModeCommandPrompt)
            await RunProcessAsync("bcdedit.exe", "/set {current} safebootalternateshell yes", ct);
        else
            await RunProcessAsync("bcdedit.exe", "/deletevalue {current} safebootalternateshell", ct);

        return (true, $"Armed next restart for {mode}. Click 'Restart PC Now' when ready (or 'Restore Normal Boot' to cancel).");
    }

    public async Task<(bool Succeeded, string Message)> RebootNowAsync(CancellationToken ct = default)
    {
        var (exit, _, stderr) = await RunProcessAsync("shutdown.exe", "/r /t 5 /c \"FANZi by Ionity: Rebooting into selected Windows boot mode\"", ct);
        return exit == 0
            ? (true, "Restarting Windows in 5 seconds...")
            : (false, $"Restart failed: {stderr.Trim()}");
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(string exe, string args, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return (-1, "", $"Could not launch {exe}");
            var o = proc.StandardOutput.ReadToEndAsync(ct);
            var e = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            return (proc.ExitCode, await o, await e);
        }
        catch (Exception ex) { return (-1, "", ex.Message); }
    }
}
