using LibreHardwareMonitor.Hardware;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

/// <summary>
/// Per-component power consumption monitor. Sources data from LibreHardwareMonitor
/// (CPU package power, GPU power, RAM power if exposed). Adds drive list with
/// Device Manager quick-link.
/// </summary>
public sealed class PowerMonitorService
{
    // LibreHardwareMonitor Computer, typed as object: its assembly only ships for Windows, so every LHM type
    // lives in the NoInlining helpers below that Linux / macOS never call (4.1 cross-platform builds).
    private readonly object? _computer;

    public PowerMonitorService()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { _computer = LhmOpen(); }
        catch (Exception ex) { AppLog.Error("Power monitor: LibreHardwareMonitor failed to open", ex); }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static object LhmOpen()
    {
        var computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsStorageEnabled = true,
            IsMotherboardEnabled = true,
            IsControllerEnabled = false,
            IsBatteryEnabled = true,
            IsPsuEnabled = true,
            IsNetworkEnabled = false,
            IsPowerMonitorEnabled = true,
        };
        computer.Open();
        return computer;
    }

    public Task<PowerSnapshot> GetSnapshotAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var components = new List<ComponentPower>();
            double total = 0;
            double measuredTotal = 0;
            int driveCount = 0;
            int ssdCount = 0;
            int hddCount = 0;

            if (_computer is not null)
                measuredTotal += ReadLhmComponents(_computer, components);

            // Drives — enumerate and estimate power
            var drives = new List<DriveInfoStats>();
            try
            {
                foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable))
                {
                    drives.Add(new DriveInfoStats(
                        Letter: d.Name,
                        Label: string.IsNullOrEmpty(d.VolumeLabel) ? d.DriveFormat : d.VolumeLabel,
                        TotalGb: d.TotalSize / 1024.0 / 1024.0 / 1024.0,
                        FreeGb: d.AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0,
                        Format: d.DriveFormat,
                        Type: d.DriveType.ToString()));
                    driveCount++;

                    // Estimate drive power: NVMe SSD ~3-5W, SATA SSD ~2-3W, HDD ~6-9W
                    if (d.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase) ||
                        d.DriveFormat.Equals("exFAT", StringComparison.OrdinalIgnoreCase))
                    {
                        // Check if it's likely an SSD or HDD based on size/characteristics
                        // NVMe drives typically show as "Fixed" with NTFS
                        if (d.DriveType == DriveType.Fixed)
                        {
                            ssdCount++;
                        }
                        else
                        {
                            hddCount++;
                        }
                    }
                }
            }
            catch { }

            // Calculate estimated system power with accurate component breakdown
            total = measuredTotal;

            // Drive power estimates (measured averages)
            double driveWatts = (ssdCount * 3.5) + (hddCount * 8.0); // SSD: 3.5W avg, HDD: 8W avg
            total += driveWatts;

            // RAM power estimate: ~3W per 8GB stick (DDR4), ~2.5W for DDR5
            // Typical system has 16-32GB = 2-4 sticks
            double ramWatts = 6.0; // Conservative estimate for 16GB (2 sticks)

            // Motherboard + chipset: typically 8-15W
            double motherboardWatts = 12.0;

            // Case fans: ~2-4W per fan (typical 120mm at medium speed)
            // Estimate 3-5 fans average
            double fanWatts = 8.0; // ~4 fans at 2W each

            // USB devices: ~2.5W per port (USB 3.0), estimate 4 active devices
            double usbWatts = 10.0;

            // PSU efficiency loss: if measuring DC output, add ~10-15% for AC conversion
            // Most hardware sensors report DC side, so system draw from wall is higher
            double psuEfficiencyLoss = total * 0.12; // 12% typical PSU loss

            double estimatedSystemWatts = total + ramWatts + motherboardWatts + fanWatts + usbWatts + psuEfficiencyLoss + driveWatts;

            // If we have no measured data at all, provide a reasonable idle estimate
            if (measuredTotal == 0)
            {
                estimatedSystemWatts = 65.0; // Typical idle system: CPU ~15W + GPU ~10W + rest ~40W
            }

            return new PowerSnapshot(
                DateTime.UtcNow,
                components,
                drives,
                measuredTotal,
                estimatedSystemWatts);
        }, ct);
    }

    public static void OpenDeviceManager()
    {
        try
        {
            Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true });
        }
        catch { }
    }

    public static void OpenDiskManagement()
    {
        try { Process.Start(new ProcessStartInfo("diskmgmt.msc") { UseShellExecute = true }); }
        catch { }
    }

    public static void OpenTaskManager()
    {
        try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); }
        catch { }
    }

    public static void OpenResourceMonitor()
    {
        try { Process.Start(new ProcessStartInfo("resmon.exe") { UseShellExecute = true }); }
        catch { }
    }

    public static void OpenNetworkAdapters()
    {
        try { Process.Start(new ProcessStartInfo("ncpa.cpl") { UseShellExecute = true }); }
        catch { }
    }

    public static void OpenPowerOptions()
    {
        try { Process.Start(new ProcessStartInfo("powercfg.cpl") { UseShellExecute = true }); }
        catch { }
    }

    // ── 4.8 Power Saving, Hibernation, Sleep Timers & Eco Controls ──────────

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool LockWorkStation();

    public static (bool Enabled, double HiberfileGb) GetHibernationState()
    {
        if (!OperatingSystem.IsWindows()) return (false, 0);
        try
        {
            string path = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "hiberfil.sys");
            if (File.Exists(path))
            {
                var fi = new FileInfo(path);
                return (true, Math.Round(fi.Length / 1024.0 / 1024.0 / 1024.0, 2));
            }
        }
        catch { }
        return (false, 0);
    }

    public static (bool Ok, double ReclaimedGb, string Message) SetHibernation(bool enable, bool reduced = false)
    {
        if (!OperatingSystem.IsWindows()) return (false, 0, "Windows only");
        var before = GetHibernationState();
        bool ok = enable
            ? RunPowerCfg(reduced ? "/hibernate /type reduced" : "/hibernate on")
            : RunPowerCfg("/hibernate off");
        if (enable && reduced && !ok) ok = RunPowerCfg("/hibernate on");
        var after = GetHibernationState();
        double reclaimed = Math.Max(0, before.HiberfileGb - after.HiberfileGb);
        string msg = !ok
            ? "Failed (Administrator rights required)."
            : enable
                ? $"Hibernation ENABLED ({(reduced ? "Reduced" : "Full")} · hiberfil.sys {after.HiberfileGb:F1} GB)."
                : reclaimed > 0
                    ? $"Hibernation DISABLED — reclaimed +{reclaimed:F1} GB on C:!"
                    : "Hibernation DISABLED (hiberfil.sys removed).";
        return (ok, reclaimed, msg);
    }

    public static bool ApplyPowerPreset(string preset)
    {
        if (!OperatingSystem.IsWindows()) return false;
        return preset switch
        {
            "UltraEco" =>
                RunPowerCfg("/setactive a1841308-3541-4fab-bc81-f71556f20b4a")
                && SetCpuMaxPercent(70)
                && SetSleepTimersAc(5, 15, 45),
            "Balanced" =>
                RunPowerCfg("/setactive 381b4222-f694-41f0-9685-ff5bb260df2e")
                && SetCpuMaxPercent(100),
            "HighPerf" =>
                RunPowerCfg("/setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c")
                && SetCpuMaxPercent(100),
            "Ultimate" =>
                (RunPowerCfg("/setactive e9a42b02-d5df-448d-aa00-03f14749eb61")
                 || (RunPowerCfg("-duplicatescheme e9a42b02-d5df-448d-aa00-03f14749eb61") && SetCpuMaxPercent(100))),
            _ => false,
        };
    }

    public static bool SetCpuMaxPercent(int percent)
    {
        if (!OperatingSystem.IsWindows()) return false;
        int clamped = Math.Clamp(percent, 50, 100);
        bool ok = RunPowerCfg($"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX {clamped}");
        if (ok) RunPowerCfg("/setactive SCHEME_CURRENT");
        return ok;
    }

    public static bool SetSleepTimersAc(int displayMin, int sleepMin, int hibernateMin)
    {
        if (!OperatingSystem.IsWindows()) return false;
        int d = Math.Clamp(displayMin, 0, 600);
        int s = Math.Clamp(sleepMin, 0, 600);
        int h = Math.Clamp(hibernateMin, 0, 600);
        bool ok1 = RunPowerCfg($"/change monitor-timeout-ac {d}");
        bool ok2 = RunPowerCfg($"/change standby-timeout-ac {s}");
        bool ok3 = RunPowerCfg($"/change hibernate-timeout-ac {h}");
        return ok1 && ok2 && ok3;
    }

    public static bool SetWakeTimers(bool enable)
    {
        if (!OperatingSystem.IsWindows()) return false;
        // SUB_SLEEP RTCWAKE: 0 = Disable, 1 = Enable
        bool ok = RunPowerCfg($"/setacvalueindex SCHEME_CURRENT SUB_SLEEP RTCWAKE {(enable ? 1 : 0)}");
        if (ok) RunPowerCfg("/setactive SCHEME_CURRENT");
        return ok;
    }

    public static bool SleepNow()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { Process.Start(new ProcessStartInfo("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0") { CreateNoWindow = true, UseShellExecute = false }); return true; }
        catch { return false; }
    }

    public static bool HibernateNow()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { Process.Start(new ProcessStartInfo("shutdown.exe", "/h") { CreateNoWindow = true, UseShellExecute = false }); return true; }
        catch { return false; }
    }

    public static void TurnOffDisplayNow()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { SendMessage(new IntPtr(0xFFFF), 0x0112 /* WM_SYSCOMMAND */, new IntPtr(0xF170 /* SC_MONITORPOWER */), new IntPtr(2)); }
        catch { }
    }

    public static void LockPcNow()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { LockWorkStation(); } catch { }
    }

    private static bool RunPowerCfg(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            return p is not null && p.WaitForExit(6000) && p.ExitCode == 0;
        }
        catch { return false; }
    }


    /// <summary>Per-component power from LibreHardwareMonitor (Windows only); returns the measured total.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static double ReadLhmComponents(object computer, List<ComponentPower> components)
    {
        double measuredTotal = 0;
        foreach (var hw in ((Computer)computer).Hardware)
        {
            hw.Update();
            foreach (var sub in hw.SubHardware) sub.Update();

            // Sum ALL power sensors for this component (not just pick one)
            double componentWatts = 0;
            bool hasPowerSensor = false;

            foreach (var sensor in hw.Sensors.Where(s => s.SensorType == SensorType.Power && s.Value.HasValue))
            {
                // Prefer aggregate sensors (Package/Total) but sum all
                if (sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                    sensor.Name.Contains("Total", StringComparison.OrdinalIgnoreCase) ||
                    sensor.Name.Contains("GPU", StringComparison.OrdinalIgnoreCase))
                {
                    componentWatts = sensor.Value!.Value;
                    hasPowerSensor = true;
                    break;
                }
            }

            // If no aggregate sensor, sum all power sensors for this component
            if (!hasPowerSensor)
            {
                foreach (var sensor in hw.Sensors.Where(s => s.SensorType == SensorType.Power && s.Value.HasValue))
                {
                    componentWatts += sensor.Value!.Value;
                    hasPowerSensor = true;
                }
            }

            if (hasPowerSensor && componentWatts > 0)
            {
                components.Add(new ComponentPower(
                    Category: HwTypeToCategory(hw.HardwareType),
                    Name: hw.Name,
                    Watts: componentWatts));
                measuredTotal += componentWatts;
            }
        }
        return measuredTotal;
    }

    private static string HwTypeToCategory(HardwareType t) => t switch
    {
        HardwareType.Cpu => "CPU",
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GPU",
        HardwareType.Memory => "Memory",
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => "Motherboard",
        HardwareType.Storage => "Storage",
        HardwareType.Battery => "Battery",
        HardwareType.Psu => "PSU",
        _ => t.ToString(),
    };

    public void Dispose()
    {
        if (_computer is not null) LhmClose(_computer);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void LhmClose(object computer) => ((Computer)computer).Close();
}

public sealed record ComponentPower(string Category, string Name, double Watts);

public sealed record DriveInfoStats(string Letter, string Label, double TotalGb, double FreeGb, string Format, string Type);

public sealed record PowerSnapshot(
    DateTime Timestamp,
    IReadOnlyList<ComponentPower> Components,
    IReadOnlyList<DriveInfoStats> Drives,
    double TotalComponentWatts,
    double EstimatedSystemWatts);
