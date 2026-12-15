using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public sealed record BiosSettingRow(
    string Name,
    string CurrentValue,
    string Category,
    bool IsChangeableInWindows,
    string Notes)
{
    public string ModeBadge => IsChangeableInWindows ? "WINDOWS CONTROL" : "UEFI HARDWARE";
    public string ModeColor => IsChangeableInWindows ? "#34D399" : "#F59E0B";
}

public sealed record BiosFirmwareSnapshot(
    string BiosVendor,
    string BiosVersion,
    string BiosReleaseDate,
    string Motherboard,
    string FirmwareMode,          // UEFI / Legacy BIOS
    string SecureBootState,       // Enabled / Disabled / Unsupported
    string TpmStatus,             // TPM 2.0 Ready / Disabled / Not Present
    string VirtualizationState,   // Enabled / Disabled
    string MemoryIntegrityState,  // On / Off
    string RamXmpSummary,         // e.g. 2×16 GB @ 6000 MT/s
    bool FastStartupEnabled,
    bool HagsEnabled,
    int CpuBoostMode,             // 0=Disabled, 1=Enabled, 2=Aggressive, 4=Efficient Aggressive
    int PcieAspmMode,             // 0=Off, 1=Moderate, 2=Maximum
    bool UsbSelectiveSuspend,
    IReadOnlyList<BiosSettingRow> Settings);

/// <summary>
/// BIOS, UEFI, TPM 2.0 / TPU &amp; Low-Level Firmware Inspector + Windows-Changeable Controls.
/// Reads live SMBIOS/UEFI/TPM/SecureBoot/VBS/RAM &amp; OEM WMI BIOS settings (Dell/HP/Lenovo where exposed),
/// applies Windows-accessible hardware/firmware toggles cleanly, and offers 1-click Reboot to UEFI Firmware.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class BiosFirmwareService
{
    public async Task<BiosFirmwareSnapshot> LoadSnapshotAsync(CancellationToken ct = default)
    {
        const string ps = """
            $bios = Get-CimInstance Win32_BIOS -ErrorAction SilentlyContinue | Select-Object -First 1
            $board = Get-CimInstance Win32_BaseBoard -ErrorAction SilentlyContinue | Select-Object -First 1
            $cpu = Get-CimInstance Win32_Processor -ErrorAction SilentlyContinue | Select-Object -First 1
            $ram = @(Get-CimInstance Win32_PhysicalMemory -ErrorAction SilentlyContinue)
            $tpm = Get-CimInstance -Namespace root\cimv2\security\microsofttpm -ClassName Win32_Tpm -ErrorAction SilentlyContinue | Select-Object -First 1

            $oemSettings = @()
            try {
                $lenovo = Get-CimInstance -Namespace root\wmi -ClassName Lenovo_BiosSetting -ErrorAction SilentlyContinue | Select-Object -First 20
                foreach ($l in $lenovo) {
                    if ($l.CurrentSetting -and $l.CurrentSetting.Contains(',')) {
                        $parts = $l.CurrentSetting.Split(',', 2)
                        $oemSettings += [PSCustomObject]@{ Name=$parts[0]; Value=$parts[1]; Source='Lenovo WMI BIOS' }
                    }
                }
            } catch {}
            try {
                $hp = Get-CimInstance -Namespace root\HP\InstrumentedBIOS -ClassName HP_BIOSSetting -ErrorAction SilentlyContinue | Select-Object -First 20
                foreach ($h in $hp) {
                    $oemSettings += [PSCustomObject]@{ Name=[string]$h.Name; Value=[string]$h.Value; Source='HP WMI BIOS' }
                }
            } catch {}

            $ramTotalGb = [math]::Round((($ram | Measure-Object -Property Capacity -Sum).Sum) / 1GB, 0)
            $ramSpeed = ($ram | Select-Object -First 1).ConfiguredClockSpeed
            if (-not $ramSpeed) { $ramSpeed = ($ram | Select-Object -First 1).Speed }
            $ramSummary = if ($ram.Count -gt 0) { "$($ram.Count) DIMM(s) · $ramTotalGb GB @ $ramSpeed MT/s" } else { "Unknown" }

            [PSCustomObject]@{
                BiosVendor = [string]$bios.Manufacturer
                BiosVersion = [string]$bios.SMBIOSBIOSVersion
                BiosReleaseDate = if ($bios.ReleaseDate) { $bios.ReleaseDate.ToString('yyyy-MM-dd') } else { 'Unknown' }
                Motherboard = "$($board.Manufacturer) $($board.Product)".Trim()
                VirtEnabled = [bool]$cpu.VirtualizationFirmwareEnabled
                TpmPresent = ($null -ne $tpm)
                TpmEnabled = if ($tpm) { [bool]$tpm.IsEnabled_InitialValue } else { $false }
                TpmActivated = if ($tpm) { [bool]$tpm.IsActivated_InitialValue } else { $false }
                TpmSpec = if ($tpm) { [string]$tpm.SpecVersion } else { '' }
                RamSummary = $ramSummary
                OemSettings = @($oemSettings)
            } | ConvertTo-Json -Depth 4 -Compress
            """;

        string biosVendor = "Unknown", biosVer = "—", biosDate = "—", board = "Unknown", ramSummary = "Unknown";
        string tpmStatus = "Checking / Run as Admin for TPM WMI";
        string virtState = "Unknown";
        var oemRows = new List<BiosSettingRow>();

        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct);
        if (exit == 0 && !string.IsNullOrWhiteSpace(stdout))
        {
            try
            {
                using var doc = JsonDocument.Parse(stdout.Trim());
                var r = doc.RootElement;
                biosVendor = GetStr(r, "BiosVendor", "Unknown");
                biosVer = GetStr(r, "BiosVersion", "—");
                biosDate = GetStr(r, "BiosReleaseDate", "—");
                board = GetStr(r, "Motherboard", "Unknown");
                ramSummary = GetStr(r, "RamSummary", "Unknown");
                virtState = r.TryGetProperty("VirtEnabled", out var ve) && ve.GetBoolean() ? "Enabled (VT-x / AMD-V)" : "Disabled";

                bool tpmPresent = r.TryGetProperty("TpmPresent", out var tp) && tp.GetBoolean();
                bool tpmEn = r.TryGetProperty("TpmEnabled", out var te) && te.GetBoolean();
                bool tpmAct = r.TryGetProperty("TpmActivated", out var ta) && ta.GetBoolean();
                string tpmSpec = GetStr(r, "TpmSpec", "");
                tpmStatus = tpmPresent
                    ? $"TPM {(string.IsNullOrWhiteSpace(tpmSpec) ? "2.0" : tpmSpec.Split(',')[0].Trim())} · {(tpmEn && tpmAct ? "Enabled & Active" : "Disabled in UEFI")}"
                    : "Not detected (or requires Admin)";

                if (r.TryGetProperty("OemSettings", out var oem) && oem.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in oem.EnumerateArray())
                    {
                        oemRows.Add(new BiosSettingRow(
                            GetStr(s, "Name", ""),
                            GetStr(s, "Value", ""),
                            GetStr(s, "Source", "OEM BIOS"),
                            false,
                            "Exposed by OEM WMI BIOS interface"));
                    }
                }
            }
            catch { }
        }

        string firmwareMode = DetectFirmwareMode();
        string secureBoot = DetectSecureBoot();
        string hvci = DetectMemoryIntegrity();
        bool fastStartup = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 1) == 1;
        bool hags = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 1) == 2;
        int boostMode = await ReadPowerCfgAcIndexAsync("SUB_PROCESSOR", "PERFBOOSTMODE", 2, ct);
        int pcieAspm = await ReadPowerCfgAcIndexAsync("SUB_PCIEXPRESS", "ASPM", 0, ct);
        bool usbSuspend = (await ReadPowerCfgAcIndexAsync("2a737441-1930-4402-8d77-b2bebba308a3", "48e6b7a6-50f5-4782-a5d4-53bb8f07e226", 1, ct)) != 0;

        var rows = new List<BiosSettingRow>
        {
            new("TPM 2.0 / Hardware Security (TPU)", tpmStatus, "Security", false, "Hardware TPM/fTPM toggle is firmware-locked; use 'Reboot to UEFI BIOS' below to enable/disable fTPM/PTT."),
            new("Secure Boot (UEFI)", secureBoot, "Security", false, "Controlled in UEFI Security menu."),
            new("CPU Virtualization (VT-x / SVM)", virtState, "CPU", false, "Required for WSL2, Hyper-V, and VBS/Core Isolation."),
            new("Memory Integrity (HVCI / Core Isolation)", hvci, "Security", true, "Can be toggled via Windows Security / Registry (takes effect after reboot)."),
            new("RAM Profile / XMP / EXPO Clock", ramSummary, "Memory", false, "Change XMP/DOCP/EXPO frequency in UEFI Memory Overclocking."),
            new("Fast Startup (Hiberboot)", fastStartup ? "Enabled" : "Disabled", "Boot", true, "Changeable directly from Windows below."),
            new("Hardware-Accelerated GPU Scheduling (HAGS)", hags ? "Enabled" : "Disabled", "GPU / PCIe", true, "Offloads GPU scheduling to GPU hardware (reboot to apply)."),
            new("CPU Turbo / Performance Boost Mode", DescribeBoostMode(boostMode), "CPU Power", true, "Live Windows processor boost policy — takes effect immediately!"),
            new("PCIe Link State Power Management (ASPM)", DescribeAspm(pcieAspm), "PCIe", true, "Turn Off for maximum GPU/NVMe responsiveness, or Max Savings for Eco."),
            new("USB Selective Suspend", usbSuspend ? "Enabled" : "Disabled", "USB", true, "Disable if USB hubs, AIO pumps, or RGB controllers disconnect intermittently."),
        };
        rows.AddRange(oemRows);

        return new BiosFirmwareSnapshot(
            biosVendor, biosVer, biosDate, board, firmwareMode, secureBoot, tpmStatus,
            virtState, hvci, ramSummary, fastStartup, hags, boostMode, pcieAspm, usbSuspend, rows);
    }

    public (bool Succeeded, string Message) SetFastStartup(bool enable)
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
            key?.SetValue("HiberbootEnabled", enable ? 1 : 0, RegistryValueKind.DWord);
            return (true, $"Fast Startup (Hiberboot) {(enable ? "ENABLED" : "DISABLED")}.");
        }
        catch (Exception ex)
        {
            return (false, $"Requires Administrator privileges: {ex.Message}");
        }
    }

    public (bool Succeeded, string Message) SetHags(bool enable)
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            key?.SetValue("HwSchMode", enable ? 2 : 1, RegistryValueKind.DWord);
            return (true, $"Hardware-Accelerated GPU Scheduling {(enable ? "ENABLED" : "DISABLED")} (restart Windows to apply).");
        }
        catch (Exception ex)
        {
            return (false, $"Requires Administrator privileges: {ex.Message}");
        }
    }

    public (bool Succeeded, string Message) SetMemoryIntegrity(bool enable)
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity");
            key?.SetValue("Enabled", enable ? 1 : 0, RegistryValueKind.DWord);
            return (true, $"Core Isolation / Memory Integrity (HVCI) set to {(enable ? "ON" : "OFF")} (restart Windows to apply).");
        }
        catch (Exception ex)
        {
            return (false, $"Requires Administrator privileges: {ex.Message}");
        }
    }

    public async Task<(bool Succeeded, string Message)> SetCpuBoostModeAsync(int mode, CancellationToken ct = default)
    {
        int clamped = mode is 0 or 1 or 2 or 3 or 4 ? mode : 2;
        var (e1, _, err) = await RunProcessAsync("powercfg.exe", $"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE {clamped}", ct);
        await RunProcessAsync("powercfg.exe", "/setactive SCHEME_CURRENT", ct);
        return e1 == 0
            ? (true, $"CPU Turbo / Boost Mode applied immediately: {DescribeBoostMode(clamped)}")
            : (false, $"Could not change CPU boost mode: {err.Trim()}");
    }

    public async Task<(bool Succeeded, string Message)> SetPcieAspmAsync(int mode, CancellationToken ct = default)
    {
        int clamped = Math.Clamp(mode, 0, 2);
        var (e1, _, err) = await RunProcessAsync("powercfg.exe", $"/setacvalueindex SCHEME_CURRENT SUB_PCIEXPRESS ASPM {clamped}", ct);
        await RunProcessAsync("powercfg.exe", "/setactive SCHEME_CURRENT", ct);
        return e1 == 0
            ? (true, $"PCIe Link State Power Management set to: {DescribeAspm(clamped)}")
            : (false, $"Could not change PCIe ASPM: {err.Trim()}");
    }

    public async Task<(bool Succeeded, string Message)> SetUsbSelectiveSuspendAsync(bool enable, CancellationToken ct = default)
    {
        int val = enable ? 1 : 0;
        var (e1, _, err) = await RunProcessAsync("powercfg.exe", $"/setacvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 {val}", ct);
        await RunProcessAsync("powercfg.exe", "/setactive SCHEME_CURRENT", ct);
        return e1 == 0
            ? (true, $"USB Selective Suspend {(enable ? "ENABLED" : "DISABLED (better for AIO/RGB hubs)")}.")
            : (false, $"Could not change USB Selective Suspend: {err.Trim()}");
    }

    public async Task<(bool Succeeded, string Message)> RebootToUefiBiosAsync(CancellationToken ct = default)
    {
        var (exit, _, err) = await RunProcessAsync("shutdown.exe", "/r /fw /t 5 /c \"FANZi by Ionity: Rebooting into UEFI BIOS Firmware\"", ct);
        return exit == 0
            ? (true, "Rebooting into UEFI BIOS Firmware in 5 seconds...")
            : (false, $"Reboot to UEFI failed (requires Administrator & UEFI mode): {err.Trim()}");
    }

    public static string DescribeBoostMode(int mode) => mode switch
    {
        0 => "Disabled (Coolest / Silent)",
        1 => "Enabled",
        2 => "Aggressive (Max Turbo)",
        3 => "Efficient Enabled",
        4 => "Efficient Aggressive",
        _ => $"Mode {mode}"
    };

    public static string DescribeAspm(int mode) => mode switch
    {
        0 => "Off (Max Performance)",
        1 => "Moderate Power Savings",
        2 => "Maximum Power Savings",
        _ => $"Mode {mode}"
    };

    private static string DetectFirmwareMode()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control");
            if (key?.GetValue("PEFirmwareType") is int t)
                return t == 2 ? "UEFI" : "Legacy BIOS";
        }
        catch { }
        return Directory.Exists(@"C:\Windows\Boot\EFI") ? "UEFI" : "Legacy BIOS";
    }

    private static string DetectSecureBoot()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (key?.GetValue("UEFISecureBootEnabled") is int v)
                return v == 1 ? "Enabled" : "Disabled";
        }
        catch { }
        return "Unsupported / Legacy";
    }

    private static string DetectMemoryIntegrity()
    {
        int val = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", 0);
        return val == 1 ? "Enabled (Protected)" : "Disabled";
    }

    private static int ReadDword(RegistryKey root, string subKey, string valueName, int fallback)
    {
        try
        {
            using var k = root.OpenSubKey(subKey);
            if (k?.GetValue(valueName) is int v) return v;
        }
        catch { }
        return fallback;
    }

    private static async Task<int> ReadPowerCfgAcIndexAsync(string subGroup, string setting, int fallback, CancellationToken ct)
    {
        var (exit, stdout, _) = await RunProcessAsync("powercfg.exe", $"/query SCHEME_CURRENT {subGroup} {setting}", ct);
        if (exit != 0) return fallback;
        foreach (var line in stdout.Split('\n'))
        {
            if (line.Contains("Current AC Power Setting Index:", StringComparison.OrdinalIgnoreCase))
            {
                var idx = line.IndexOf("0x", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0 && int.TryParse(line[(idx + 2)..].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int val))
                    return val;
            }
        }
        return fallback;
    }

    private static string GetStr(JsonElement el, string prop, string fallback)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!
            : fallback;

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
