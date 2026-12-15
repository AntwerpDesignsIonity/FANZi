using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public sealed record UsbDeviceDebugInfo(
    string FriendlyName,
    string InstanceId,
    string DeviceClass,
    string Manufacturer,
    string Status,
    int ProblemCode,
    string VidPid,
    string ProblemDescription,
    bool HasFault)
{
    public string StatusBadge => HasFault ? $"ERROR (CODE {ProblemCode})" : Status.ToUpperInvariant();
    public string StatusColor => HasFault ? "#F87171" : Status.Equals("OK", StringComparison.OrdinalIgnoreCase) ? "#34D399" : "#FBBF24";
    public string Subtitle => $"{DeviceClass} · {VidPid} · {Manufacturer}";
}

/// <summary>
/// IONITY USB Port Debugging Studio.
/// Enumerates USB controllers, root hubs, composite devices, and HID/AIO/RGB endpoints,
/// extracts VID/PID and Windows Device Manager error codes (Code 43/10/28/31), and provides
/// real per-port reset, enable/disable, and bus rescan via pnputil.
/// </summary>
public sealed class UsbDebugService
{
    private static readonly Regex VidPidRegex = new(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string ExtractVidPid(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return "Host Controller";
        var m = VidPidRegex.Match(instanceId);
        return m.Success ? $"VID_{m.Groups[1].Value.ToUpperInvariant()} : PID_{m.Groups[2].Value.ToUpperInvariant()}" : "Root Hub / Bus";
    }

    public static string DescribeProblemCode(int code) => code switch
    {
        0 => "Device is working properly.",
        1 => "Code 1: Device not configured correctly — reinstall driver.",
        10 => "Code 10: Device cannot start — try Reset Port or update driver.",
        12 => "Code 12: Insufficient system resources (PCI/USB bandwidth conflict).",
        22 => "Code 22: Device is disabled in Windows Device Manager.",
        28 => "Code 28: Drivers for this USB device are not installed.",
        31 => "Code 31: Windows cannot load the required USB driver.",
        43 => "Code 43: USB device reported a hardware/descriptor failure — try Reset Port or unplug for 30s.",
        45 => "Code 45: Hardware device is currently disconnected.",
        _ => $"Code {code}: Windows reported a PnP device error."
    };

    public async Task<IReadOnlyList<UsbDeviceDebugInfo>> ScanUsbDevicesAsync(bool includeHiddenDisconnected = false, CancellationToken ct = default)
    {
        string filter = includeHiddenDisconnected ? "" : " | Where-Object { $_.Present -eq $true }";
        string ps = $$"""
            $devs = Get-PnpDevice -Class USB,HIDClass -ErrorAction SilentlyContinue{{filter}} | Select-Object -First 80
            $res = foreach ($d in $devs) {
                [PSCustomObject]@{
                    Name = [string]$d.FriendlyName
                    InstanceId = [string]$d.InstanceId
                    Class = [string]$d.Class
                    Manufacturer = [string]$d.Manufacturer
                    Status = [string]$d.Status
                    Problem = [int]$d.Problem
                }
            }
            @($res) | ConvertTo-Json -Compress
            """;

        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct);
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout))
            return Array.Empty<UsbDeviceDebugInfo>();

        var list = new List<UsbDeviceDebugInfo>();
        try
        {
            using var doc = JsonDocument.Parse(stdout.Trim());
            var items = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : doc.RootElement.ValueKind == JsonValueKind.Object ? new List<JsonElement> { doc.RootElement } : new List<JsonElement>();

            foreach (var el in items)
            {
                string name = el.TryGetProperty("Name", out var n) && !string.IsNullOrWhiteSpace(n.GetString()) ? n.GetString()! : "USB Device";
                string id = el.TryGetProperty("InstanceId", out var i) ? i.GetString() ?? "" : "";
                string cls = el.TryGetProperty("Class", out var c) ? c.GetString() ?? "USB" : "USB";
                string mfg = el.TryGetProperty("Manufacturer", out var m) && !string.IsNullOrWhiteSpace(m.GetString()) ? m.GetString()! : "Generic";
                string status = el.TryGetProperty("Status", out var s) ? s.GetString() ?? "Unknown" : "Unknown";
                int prob = el.TryGetProperty("Problem", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 0;

                bool fault = prob != 0 || status.Equals("Error", StringComparison.OrdinalIgnoreCase) || status.Equals("Degraded", StringComparison.OrdinalIgnoreCase);
                list.Add(new UsbDeviceDebugInfo(
                    name, id, cls, mfg, status, prob,
                    ExtractVidPid(id),
                    DescribeProblemCode(prob),
                    fault));
            }
        }
        catch { }

        return list.OrderByDescending(d => d.HasFault).ThenBy(d => d.DeviceClass).ThenBy(d => d.FriendlyName).ToList();
    }

    public async Task<(bool Succeeded, string Message)> RestartDeviceAsync(string instanceId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return (false, "Select a USB device first.");
        var safe = instanceId.Replace("\"", "");
        var (exit, stdout, stderr) = await RunProcessAsync("pnputil.exe", $"/restart-device \"{safe}\"", ct);
        return exit == 0
            ? (true, $"Reset USB port / restarted device: {ExtractVidPid(safe)}")
            : (false, $"USB restart requires Administrator privileges: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
    }

    public async Task<(bool Succeeded, string Message)> SetDeviceEnabledAsync(string instanceId, bool enable, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return (false, "Select a USB device first.");
        var safe = instanceId.Replace("\"", "");
        string verb = enable ? "/enable-device" : "/disable-device";
        var (exit, stdout, stderr) = await RunProcessAsync("pnputil.exe", $"{verb} \"{safe}\"", ct);
        return exit == 0
            ? (true, $"{(enable ? "Enabled" : "Disabled")} USB device ({ExtractVidPid(safe)}).")
            : (false, $"USB toggle requires Administrator privileges: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
    }

    public async Task<(bool Succeeded, string Message)> RescanUsbBusAsync(CancellationToken ct = default)
    {
        var (exit, stdout, stderr) = await RunProcessAsync("pnputil.exe", "/scan-devices", ct);
        return exit == 0
            ? (true, "USB & Plug-and-Play bus rescanned cleanly.")
            : (false, $"Bus rescan returned exit {exit}: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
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

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunPowerShellAsync(string script, CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return await RunProcessAsync("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}", ct);
    }
}
