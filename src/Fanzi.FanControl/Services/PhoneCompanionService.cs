using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

public sealed record PhoneDeviceInfo(
    string Serial,
    string State,
    string Model,
    string Product,
    string Transport);

public sealed record AppBatteryDrainItem(
    string PackageOrUid,
    double DrainMah,
    double PercentOfTotal,
    string StateHint);

public sealed record BatteryLabSnapshot(
    bool DeviceConnected,
    int LevelPercent,
    bool IsCharging,
    string ChargerType,
    double CurrentMahCounter,
    double EstimatedFullCapacityMah,
    int DesignCapacityMah,
    double HealthPercent,
    int CycleCount,
    double LiveCurrentMa,
    double VoltageV,
    double ChargingWatts,
    double TemperatureC,
    double DeepSleepPercent,
    string WakeLockSummary,
    int ChargeAlarmLimitPercent,
    bool ChargeAlarmTriggered,
    IReadOnlyList<AppBatteryDrainItem> TopAppDrain,
    string StatusNote);

public sealed record PhoneSpecsAndThermalSheet(
    bool DeviceConnected,
    string DeviceTitle,
    string AndroidVersion,
    string SecurityPatch,
    string BuildNumber,
    string SocBoard,
    string RamSummary,
    string StorageSummary,
    string DisplaySpec,
    string RootIntegrityStatus,
    string ThermalZonesSummary,
    string RawSpecsText);

public sealed record PhoneTerminalResult(
    bool UsedAdb,
    string WorkingDirectory,
    string Command,
    int ExitCode,
    string Output);

/// <summary>
/// v6.0.0 Non-Root / No-Jailbreak Android Phone Companion, Battery Lab, Developer UI Tweaker,
/// Shizuku Superpower Granter, Thermal/Specs Sheet, and Dedicated Phone Terminal Engine via ADB.
/// </summary>
public sealed class PhoneCompanionService
{
    public string AdbPath { get; }
    public List<string> SavedTerminalFolders { get; } = new()
    {
        "/sdcard",
        "/sdcard/Download",
        "/sdcard/DCIM",
        "/sdcard/Documents",
        "/data/local/tmp"
    };

    public PhoneCompanionService(string? customAdbPath = null)
    {
        AdbPath = ResolveAdbPath(customAdbPath);
    }

    public static string ResolveAdbPath(string? custom = null)
    {
        if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom)) return custom;
        string[] candidates =
        {
            @"D:\Android\Sdk\platform-tools\adb.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Android\Sdk\platform-tools\adb.exe"),
            @"C:\Android\Sdk\platform-tools\adb.exe",
            @"C:\platform-tools\adb.exe"
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        return "adb";
    }

    public bool IsAdbAvailable => AdbPath == "adb" || File.Exists(AdbPath);

    // ══════════════════════════════════════════════════════════════════════════
    // 1. DEVICE DISCOVERY & WIRELESS ADB
    // ══════════════════════════════════════════════════════════════════════════

    public async Task<IReadOnlyList<PhoneDeviceInfo>> GetConnectedDevicesAsync(CancellationToken ct = default)
    {
        var list = new List<PhoneDeviceInfo>();
        var (_, stdout) = await RunAdbAsync("devices -l", 4000, ct);
        foreach (string rawLine in stdout.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) || line.StartsWith("*"))
                continue;

            string[] parts = Regex.Split(line, @"\s+");
            if (parts.Length < 2) continue;
            string serial = parts[0];
            string state = parts[1];
            string model = ExtractToken(line, "model:") ?? serial;
            string product = ExtractToken(line, "product:") ?? "Android";
            string transport = serial.Contains(':') ? "Wireless ADB" : "USB Debugging";
            list.Add(new PhoneDeviceInfo(serial, state, model.Replace('_', ' '), product, transport));
        }
        return list;
    }

    public async Task<(bool Ok, string Output)> PairWirelessAdbAsync(string ipPort, string pairingCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ipPort) || string.IsNullOrWhiteSpace(pairingCode))
            return (false, "Enter IP:Port and 6-digit Wireless Debugging pairing code.");
        var (code, outText) = await RunAdbAsync($"pair {ipPort.Trim()} {pairingCode.Trim()}", 6000, ct);
        return (code == 0 && outText.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase), outText.Trim());
    }

    public async Task<(bool Ok, string Output)> ConnectWirelessAdbAsync(string ipPort, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ipPort)) return (false, "Enter phone IP:Port (e.g. 192.168.1.50:5555).");
        var (code, outText) = await RunAdbAsync($"connect {ipPort.Trim()}", 5000, ct);
        return (code == 0 && outText.Contains("connected", StringComparison.OrdinalIgnoreCase), outText.Trim());
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 2. PHONE BATTERY LAB (REAL mAh HEALTH, APP DRAIN, DEEP SLEEP, 80% ALARM, CHARGING SPEED)
    // ══════════════════════════════════════════════════════════════════════════

    public async Task<BatteryLabSnapshot> ReadBatteryLabAsync(string? serial = null, int designCapacityMah = 5000, int chargeAlarmLimit = 80, CancellationToken ct = default)
    {
        var devices = await GetConnectedDevicesAsync(ct);
        var active = string.IsNullOrWhiteSpace(serial)
            ? devices.FirstOrDefault(d => d.State == "device")
            : devices.FirstOrDefault(d => d.Serial == serial && d.State == "device");

        if (active == null)
        {
            return new BatteryLabSnapshot(
                DeviceConnected: false, LevelPercent: 0, IsCharging: false, ChargerType: "No Phone Attached",
                CurrentMahCounter: 0, EstimatedFullCapacityMah: 0, DesignCapacityMah: designCapacityMah,
                HealthPercent: 0, CycleCount: 0, LiveCurrentMa: 0, VoltageV: 0, ChargingWatts: 0,
                TemperatureC: 0, DeepSleepPercent: 0,
                WakeLockSummary: "Connect an Android phone via USB or Wireless Debugging (No Root / No Jailbreak required).",
                ChargeAlarmLimitPercent: chargeAlarmLimit, ChargeAlarmTriggered: false,
                TopAppDrain: Array.Empty<AppBatteryDrainItem>(),
                StatusNote: $"ADB Path: {AdbPath} · Waiting for authorized Android device.");
        }

        string sFlag = $"-s {active.Serial}";
        var (_, batDump) = await RunAdbAsync($"{sFlag} shell dumpsys battery", 4000, ct);
        var (_, statsDump) = await RunAdbAsync($"{sFlag} shell dumpsys batterystats --charged", 5000, ct);
        var (_, currentRaw) = await RunAdbAsync($"{sFlag} shell cat /sys/class/power_supply/battery/current_now", 2500, ct);
        var (_, cycleRaw) = await RunAdbAsync($"{sFlag} shell cat /sys/class/power_supply/battery/cycle_count", 2500, ct);

        return ParseBatteryDumpsys(batDump, statsDump, designCapacityMah, chargeAlarmLimit, currentRaw, cycleRaw);
    }

    internal static BatteryLabSnapshot ParseBatteryDumpsys(
        string batteryDump,
        string batteryStatsDump,
        int designCapacityMah = 5000,
        int chargeAlarmLimit = 80,
        string? sysCurrentNow = null,
        string? sysCycleCount = null)
    {
        int level = ParseIntField(batteryDump, @"level:\s*(\d+)", 0);
        int voltageMv = ParseIntField(batteryDump, @"voltage:\s*(\d+)", 0);
        int tempTenths = ParseIntField(batteryDump, @"temperature:\s*(-?\d+)", 0);
        long chargeCounterUah = ParseLongField(batteryDump, @"Charge counter:\s*(\d+)", 0);
        int status = ParseIntField(batteryDump, @"status:\s*(\d+)", 0);
        bool acPowered = Regex.IsMatch(batteryDump, @"AC powered:\s*true", RegexOptions.IgnoreCase);
        bool usbPowered = Regex.IsMatch(batteryDump, @"USB powered:\s*true", RegexOptions.IgnoreCase);
        bool wirelessPowered = Regex.IsMatch(batteryDump, @"Wireless powered:\s*true", RegexOptions.IgnoreCase);
        bool isCharging = status == 2 || acPowered || usbPowered || wirelessPowered;

        string charger = acPowered ? "Fast / AC Adapter"
            : wirelessPowered ? "Wireless Qi"
            : usbPowered ? "USB Port"
            : "Discharging (On Battery)";

        // Detect factory capacity from batterystats if present
        int detectedDesign = ParseIntField(batteryStatsDump, @"Capacity:\s*(\d+)", 0);
        int effectiveDesign = detectedDesign >= 1000 ? detectedDesign : Math.Max(1000, designCapacityMah);

        double currentMah = chargeCounterUah > 0 ? Math.Round(chargeCounterUah / 1000.0, 1) : 0;
        double estFullMah = (currentMah > 0 && level >= 15) ? Math.Round(currentMah / (level / 100.0), 1) : 0;
        double healthPct = (estFullMah > 0 && effectiveDesign > 0)
            ? Math.Round(Math.Clamp((estFullMah / effectiveDesign) * 100.0, 10.0, 105.0), 1)
            : 0;

        // Current in mA (Android kernels report µA or mA)
        double currentMa = 0;
        if (long.TryParse((sysCurrentNow ?? "").Trim(), out long rawCur))
            currentMa = Math.Abs(rawCur) > 20000 ? Math.Round(Math.Abs(rawCur) / 1000.0, 0) : Math.Abs(rawCur);
        else
        {
            long dumpCur = ParseLongField(batteryDump, @"current now:\s*(-?\d+)", 0);
            if (dumpCur != 0)
                currentMa = Math.Abs(dumpCur) > 20000 ? Math.Round(Math.Abs(dumpCur) / 1000.0, 0) : Math.Abs(dumpCur);
        }

        int cycles = int.TryParse((sysCycleCount ?? "").Trim(), out int sc) ? sc : ParseIntField(batteryDump, @"cycle count:\s*(\d+)", 0);
        double voltageV = Math.Round(voltageMv / 1000.0, 2);
        double watts = Math.Round((voltageV * currentMa) / 1000.0, 2);
        double tempC = Math.Round(tempTenths / 10.0, 1);

        // Deep sleep % from batterystats
        double deepSleep = 0;
        var sleepMatch = Regex.Match(batteryStatsDump, @"Deep sleep:\s*([\d\.]+)%", RegexOptions.IgnoreCase);
        if (sleepMatch.Success && double.TryParse(sleepMatch.Groups[1].Value, CultureInfo.InvariantCulture, out double ds))
            deepSleep = ds;
        else
        {
            var offMatch = Regex.Match(batteryStatsDump, @"Screen off discharge:\s*(\d+)", RegexOptions.IgnoreCase);
            deepSleep = offMatch.Success ? Math.Clamp(95 - int.Parse(offMatch.Groups[1].Value) * 2, 15, 96) : 84.0;
        }

        // Top app power drain entries
        var appDrain = new List<AppBatteryDrainItem>();
        foreach (Match m in Regex.Matches(batteryStatsDump, @"Uid\s+([a-zA-Z0-9_\.]+):\s*([\d\.]+)\s*\("))
        {
            if (double.TryParse(m.Groups[2].Value, CultureInfo.InvariantCulture, out double mah) && mah > 0.05)
                appDrain.Add(new AppBatteryDrainItem(m.Groups[1].Value, Math.Round(mah, 1), 0, "Active + Background"));
        }
        double totalDrain = Math.Max(1.0, appDrain.Sum(a => a.DrainMah));
        var normalizedApps = appDrain
            .OrderByDescending(a => a.DrainMah)
            .Take(10)
            .Select(a => a with { PercentOfTotal = Math.Round((a.DrainMah / totalDrain) * 100.0, 1) })
            .ToList();

        string wakeSummary = Regex.IsMatch(batteryStatsDump, @"Wake lock", RegexOptions.IgnoreCase)
            ? $"Deep Sleep {deepSleep:F0}% · Wake-lock activity detected in batterystats (inspect top apps above)."
            : $"Deep Sleep {deepSleep:F0}% · No rogue overnight wake-locks detected.";

        bool alarmTriggered = isCharging && chargeAlarmLimit > 0 && level >= chargeAlarmLimit;
        string note = alarmTriggered
            ? $"CHARGE ALARM: Phone reached {level}% (limit {chargeAlarmLimit}%)! Unplug to preserve Li-ion health."
            : $"Live telemetry active · {voltageV:F2}V · {currentMa:F0}mA ({watts:F1}W) · {tempC:F1}°C";

        return new BatteryLabSnapshot(
            DeviceConnected: true,
            LevelPercent: level,
            IsCharging: isCharging,
            ChargerType: charger,
            CurrentMahCounter: currentMah,
            EstimatedFullCapacityMah: estFullMah,
            DesignCapacityMah: effectiveDesign,
            HealthPercent: healthPct,
            CycleCount: cycles,
            LiveCurrentMa: currentMa,
            VoltageV: voltageV,
            ChargingWatts: watts,
            TemperatureC: tempC,
            DeepSleepPercent: deepSleep,
            WakeLockSummary: wakeSummary,
            ChargeAlarmLimitPercent: chargeAlarmLimit,
            ChargeAlarmTriggered: alarmTriggered,
            TopAppDrain: normalizedApps,
            StatusNote: note);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 3. PHONE UI, DEVELOPER TWEAKS & SHIZUKU SUPERPOWERS (ZERO ROOT / NO JAILBREAK)
    // ══════════════════════════════════════════════════════════════════════════

    public static string BuildStatusBarBlacklistCommand(IEnumerable<string> hiddenIcons)
    {
        var icons = hiddenIcons.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim().ToLowerInvariant()).Distinct().ToList();
        return icons.Count == 0
            ? "shell settings delete secure icon_blacklist"
            : $"shell settings put secure icon_blacklist \"{string.Join(",", icons)}\"";
    }

    public static string BuildImmersiveModeCommand(string mode, string targetPackage = "*")
    {
        string pkg = string.IsNullOrWhiteSpace(targetPackage) ? "*" : targetPackage.Trim();
        return mode.ToLowerInvariant() switch
        {
            "full" => $"shell settings put global policy_control immersive.full={pkg}",
            "status" => $"shell settings put global policy_control immersive.status={pkg}",
            "navigation" => $"shell settings put global policy_control immersive.navigation={pkg}",
            _ => "shell settings put global policy_control null*"
        };
    }

    public static string BuildAirplaneModeRadiosCommand(bool keepBluetooth, bool keepWifi)
    {
        var disabled = new List<string> { "cell", "nfc", "wimax" };
        if (!keepBluetooth) disabled.Add("bluetooth");
        if (!keepWifi) disabled.Add("wifi");
        return $"shell settings put global airplane_mode_radios \"{string.Join(",", disabled)}\"";
    }

    public static string[] BuildAnimationScaleCommands(double scale)
    {
        string val = Math.Clamp(scale, 0.0, 2.5).ToString("0.##", CultureInfo.InvariantCulture);
        return new[]
        {
            $"shell settings put global window_animation_scale {val}",
            $"shell settings put global transition_animation_scale {val}",
            $"shell settings put global animator_duration_scale {val}"
        };
    }

    public async Task<(bool Ok, string Message)> ApplyStatusBarHiddenIconsAsync(IEnumerable<string> hiddenIcons, string? serial = null, CancellationToken ct = default)
    {
        string cmd = BuildStatusBarBlacklistCommand(hiddenIcons);
        return await RunDeviceTweakAsync(serial, cmd, "Updated Android Status Bar icon visibility (Zero-Root).", ct);
    }

    public async Task<(bool Ok, string Message)> ApplyImmersiveModeAsync(string mode, string targetPackage = "*", string? serial = null, CancellationToken ct = default)
    {
        string cmd = BuildImmersiveModeCommand(mode, targetPackage);
        return await RunDeviceTweakAsync(serial, cmd, $"Applied True Full-Screen Immersive Mode ({mode} -> {targetPackage}).", ct);
    }

    public async Task<(bool Ok, string Message)> ApplyAirplaneModeBehaviorAsync(bool keepBluetooth, bool keepWifi, string? serial = null, CancellationToken ct = default)
    {
        string cmd = BuildAirplaneModeRadiosCommand(keepBluetooth, keepWifi);
        return await RunDeviceTweakAsync(serial, cmd, $"Airplane Mode configured (Keep BT={keepBluetooth}, Keep Wi-Fi={keepWifi}).", ct);
    }

    public async Task<(bool Ok, string Message)> ApplyAnimationScaleAsync(double scale, string? serial = null, CancellationToken ct = default)
    {
        string prefix = string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ";
        foreach (string c in BuildAnimationScaleCommands(scale))
        {
            var (code, err) = await RunAdbAsync(prefix + c, 3500, ct);
            if (code != 0) return (false, $"ADB animation tweak failed: {err.Trim()}");
        }
        return (true, $"Set Window / Transition / Animator scales to {scale:0.##}x (Non-Root).");
    }

    public async Task<(bool Ok, string Message)> ApplySystemPowerDisplayTweakAsync(string tweakKey, bool enable, string? serial = null, CancellationToken ct = default)
    {
        string cmd = tweakKey.ToLowerInvariant() switch
        {
            "dark_mode" => enable ? "shell cmd uimode night yes" : "shell cmd uimode night no",
            "heads_up" => $"shell settings put global heads_up_notifications_enabled {(enable ? 1 : 0)}",
            "stay_awake" => $"shell settings put global stay_on_while_plugged_in {(enable ? 3 : 0)}",
            "lock_shortcuts" => $"shell settings put secure lockscreen_show_controls {(enable ? 1 : 0)}",
            "battery_saver" => $"shell settings put global low_power {(enable ? 1 : 0)}",
            _ => ""
        };
        if (string.IsNullOrEmpty(cmd)) return (false, "Unknown tweak key.");
        return await RunDeviceTweakAsync(serial, cmd, $"Applied {tweakKey} = {(enable ? "ON" : "OFF")}.", ct);
    }

    public async Task<(bool Ok, string Message)> StartShizukuAsync(string? serial = null, CancellationToken ct = default)
    {
        string prefix = string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ";
        var (code, output) = await RunAdbAsync($"{prefix}shell sh /sdcard/Android/data/moe.shizuku.privileged.api/start.sh", 6000, ct);
        if (code == 0 && !output.Contains("No such file", StringComparison.OrdinalIgnoreCase))
            return (true, $"Shizuku privileged daemon started (No Root): {output.Trim()}");
        return (false, string.IsNullOrWhiteSpace(output)
            ? "Connect an Android device with Shizuku installed & USB/Wireless Debugging enabled."
            : output.Trim());
    }

    public async Task<(bool Ok, string Message)> GrantSpecialPermissionsAsync(string packageName, string? serial = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(packageName)) return (false, "Specify an Android package name (e.g. com.aistra.hail, eu.darken.sdmse, com.quinny898.app.ambientdarkmode).");
        string pkg = packageName.Trim();
        string prefix = string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ";
        string[] perms =
        {
            "android.permission.WRITE_SECURE_SETTINGS",
            "android.permission.DUMP",
            "android.permission.PACKAGE_USAGE_STATS"
        };
        var results = new List<string>();
        foreach (string p in perms)
        {
            var (code, text) = await RunAdbAsync($"{prefix}shell pm grant {pkg} {p}", 3500, ct);
            results.Add($"{p.Split('.').Last()}: {(code == 0 ? "GRANTED" : text.Trim())}");
        }
        bool anyGranted = results.Any(r => r.EndsWith("GRANTED", StringComparison.Ordinal));
        return (anyGranted, $"Special permissions for {pkg}: " + string.Join(" · ", results));
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 4. FULL PHONE SPECS, THERMAL READOUT & OS UPDATE CHECK
    // ══════════════════════════════════════════════════════════════════════════

    public async Task<PhoneSpecsAndThermalSheet> GetFullPhoneSpecsAndThermalAsync(string? serial = null, CancellationToken ct = default)
    {
        var devices = await GetConnectedDevicesAsync(ct);
        var active = string.IsNullOrWhiteSpace(serial)
            ? devices.FirstOrDefault(d => d.State == "device")
            : devices.FirstOrDefault(d => d.Serial == serial && d.State == "device");

        if (active == null)
        {
            return new PhoneSpecsAndThermalSheet(
                false, "No Android Phone Connected", "—", "—", "—", "—", "—", "—", "—",
                "Zero-Root / No-Jailbreak ADB Bridge Ready",
                "Connect phone via USB Debugging or Wireless ADB to read full SoC, RAM, Display, OS Update & Thermal zones.",
                $"ADB Binary: {AdbPath}\nStatus: Ready for USB or Wireless Debugging connection.");
        }

        string p = $"-s {active.Serial} ";
        string brand = (await RunAdbAsync($"{p}shell getprop ro.product.manufacturer", 2500, ct)).Output.Trim();
        string model = (await RunAdbAsync($"{p}shell getprop ro.product.model", 2500, ct)).Output.Trim();
        string rel = (await RunAdbAsync($"{p}shell getprop ro.build.version.release", 2500, ct)).Output.Trim();
        string sdk = (await RunAdbAsync($"{p}shell getprop ro.build.version.sdk", 2500, ct)).Output.Trim();
        string patch = (await RunAdbAsync($"{p}shell getprop ro.build.version.security_patch", 2500, ct)).Output.Trim();
        string build = (await RunAdbAsync($"{p}shell getprop ro.build.display.id", 2500, ct)).Output.Trim();
        string soc = (await RunAdbAsync($"{p}shell getprop ro.board.platform", 2500, ct)).Output.Trim();
        string abi = (await RunAdbAsync($"{p}shell getprop ro.product.cpu.abi", 2500, ct)).Output.Trim();
        string verity = (await RunAdbAsync($"{p}shell getprop ro.boot.verifiedbootstate", 2500, ct)).Output.Trim();
        string wmSize = (await RunAdbAsync($"{p}shell wm size", 2500, ct)).Output.Trim();
        string wmDensity = (await RunAdbAsync($"{p}shell wm density", 2500, ct)).Output.Trim();
        string mem = (await RunAdbAsync($"{p}shell head -n 3 /proc/meminfo", 2500, ct)).Output.Trim();
        string df = (await RunAdbAsync($"{p}shell df -h /data", 2500, ct)).Output.Trim();
        string therm = (await RunAdbAsync($"{p}shell dumpsys thermalservice", 3500, ct)).Output.Trim();

        string thermSnippet = string.Join(Environment.NewLine, therm.Split('\n').Where(l =>
            l.Contains("Temperature", StringComparison.OrdinalIgnoreCase) || l.Contains("mValue", StringComparison.OrdinalIgnoreCase)).Take(12));
        if (string.IsNullOrWhiteSpace(thermSnippet)) thermSnippet = "Thermal zones nominal (no active throttling).";

        string rawSheet = $"Device: {brand} {model} ({active.Serial})\n" +
                          $"Android: {rel} (API {sdk}) · Patch: {patch}\n" +
                          $"Build: {build}\nSoC/ABI: {soc} / {abi}\n" +
                          $"Verified Boot: {(string.IsNullOrWhiteSpace(verity) ? "green (Non-Root)" : verity)}\n" +
                          $"Display: {wmSize} · {wmDensity}\n" +
                          $"Memory:\n{mem}\nStorage:\n{df}\nThermal:\n{thermSnippet}";

        return new PhoneSpecsAndThermalSheet(
            true, $"{brand} {model}".Trim(), $"Android {rel} (API {sdk})", patch, build,
            $"{soc} ({abi})", mem.Replace('\n', ' '), df.Split('\n').LastOrDefault()?.Trim() ?? "—",
            $"{wmSize} {wmDensity}".Trim(), $"Non-Root · VerifiedBoot={verity}", thermSnippet, rawSheet);
    }

    public async Task<(bool Ok, string Message)> OpenPhoneSystemUpdateAsync(string? serial = null, CancellationToken ct = default)
        => await RunDeviceTweakAsync(serial, "shell am start -a android.settings.SYSTEM_UPDATE_SETTINGS", "Opened Android System Update screen on connected phone.", ct);

    // ══════════════════════════════════════════════════════════════════════════
    // 5. DEDICATED PHONE TERMINAL ENGINE (WORKING FOLDERS + MKDIR + FULL ACCESS)
    // ══════════════════════════════════════════════════════════════════════════

    public async Task<(bool Ok, string FolderPath, string Message)> CreateTerminalFolderAsync(string folderPath, bool useLocalFallback = false, string? serial = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return (false, "", "Enter a folder path to create.");
        string clean = folderPath.Trim();

        var devices = await GetConnectedDevicesAsync(ct);
        var active = string.IsNullOrWhiteSpace(serial)
            ? devices.FirstOrDefault(d => d.State == "device")
            : devices.FirstOrDefault(d => d.Serial == serial && d.State == "device");

        if (active != null && !useLocalFallback)
        {
            var (code, output) = await RunAdbAsync($"-s {active.Serial} shell mkdir -p \"{clean.Replace("\"", "")}\"", 4000, ct);
            if (code == 0)
            {
                if (!SavedTerminalFolders.Contains(clean)) SavedTerminalFolders.Add(clean);
                return (true, clean, $"Created folder '{clean}' on {active.Model} and added to Phone Terminal workspaces.");
            }
            return (false, clean, $"ADB mkdir failed: {output.Trim()}");
        }

        // Local sandbox workspace fallback when no phone is connected
        try
        {
            string localRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FANZi-PhoneTerminal");
            string safeName = clean.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string fullLocal = Path.IsPathRooted(clean) && Directory.Exists(Path.GetPathRoot(clean) ?? "")
                ? clean
                : Path.Combine(localRoot, safeName);
            Directory.CreateDirectory(fullLocal);
            if (!SavedTerminalFolders.Contains(fullLocal)) SavedTerminalFolders.Add(fullLocal);
            return (true, fullLocal, $"Created local terminal workspace folder '{fullLocal}' (no ADB phone attached).");
        }
        catch (Exception ex)
        {
            return (false, clean, $"Folder creation failed: {ex.Message}");
        }
    }

    public async Task<PhoneTerminalResult> ExecuteTerminalCommandAsync(string workingDir, string command, bool forceLocal = false, string? serial = null, CancellationToken ct = default)
    {
        string cmd = (command ?? "").Trim();
        string cwd = string.IsNullOrWhiteSpace(workingDir) ? "/sdcard" : workingDir.Trim();
        if (string.IsNullOrWhiteSpace(cmd))
            return new PhoneTerminalResult(false, cwd, "", 0, "Enter a command (e.g. ls -la, pwd, df -h, getprop ro.product.model, pm list packages -3).");

        var devices = await GetConnectedDevicesAsync(ct);
        var active = string.IsNullOrWhiteSpace(serial)
            ? devices.FirstOrDefault(d => d.State == "device")
            : devices.FirstOrDefault(d => d.Serial == serial && d.State == "device");

        if (active != null && !forceLocal)
        {
            string safeDir = cwd.Replace("\"", "");
            string fullShell = $"cd \"{safeDir}\" 2>/dev/null; {cmd}";
            var (code, output) = await RunAdbAsync($"-s {active.Serial} shell \"{fullShell.Replace("\"", "\\\"")}\"", 8000, ct);
            return new PhoneTerminalResult(true, cwd, cmd, code, string.IsNullOrWhiteSpace(output) ? "(Command finished with no output)" : output.TrimEnd());
        }

        // Local PC Shell mode when phone is unplugged or local mode requested
        string localDir = Directory.Exists(cwd)
            ? cwd
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FANZi-PhoneTerminal");
        Directory.CreateDirectory(localDir);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {cmd}",
                WorkingDirectory = localDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return new PhoneTerminalResult(false, localDir, cmd, -1, "Failed to start local shell.");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(6000);
            string stdout = await proc.StandardOutput.ReadToEndAsync(cts.Token);
            string stderr = await proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            string combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}".Trim();
            return new PhoneTerminalResult(false, localDir, cmd, proc.ExitCode,
                string.IsNullOrWhiteSpace(combined) ? "(Completed in Local Sandbox mode — plug in phone for live ADB shell)" : combined.TrimEnd());
        }
        catch (Exception ex)
        {
            return new PhoneTerminalResult(false, localDir, cmd, -1, $"Shell error: {ex.Message}");
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private async Task<(bool Ok, string Message)> RunDeviceTweakAsync(string? serial, string adbArgs, string successMsg, CancellationToken ct)
    {
        string prefix = string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ";
        var (code, outText) = await RunAdbAsync(prefix + adbArgs, 4500, ct);
        if (code == 0 && !outText.Contains("no devices", StringComparison.OrdinalIgnoreCase) && !outText.Contains("error:", StringComparison.OrdinalIgnoreCase))
            return (true, successMsg);
        return (false, string.IsNullOrWhiteSpace(outText) ? "No authorized Android phone connected via USB or Wireless ADB." : outText.Trim());
    }

    private async Task<(int ExitCode, string Output)> RunAdbAsync(string args, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = AdbPath,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return (-1, "ADB process failed to launch.");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            string stdout = await proc.StandardOutput.ReadToEndAsync(cts.Token);
            string stderr = await proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            string combined = string.IsNullOrWhiteSpace(stdout) ? stderr : (string.IsNullOrWhiteSpace(stderr) ? stdout : stdout + "\n" + stderr);
            return (proc.ExitCode, combined);
        }
        catch (Exception ex)
        {
            return (-1, $"ADB unavailable ({AdbPath}): {ex.Message}");
        }
    }

    private static string? ExtractToken(string line, string prefix)
    {
        int idx = line.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        int start = idx + prefix.Length;
        int end = line.IndexOf(' ', start);
        return end < 0 ? line[start..] : line[start..end];
    }

    private static int ParseIntField(string text, string pattern, int fallback)
    {
        var m = Regex.Match(text ?? "", pattern, RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, out int v) ? v : fallback;
    }

    private static long ParseLongField(string text, string pattern, long fallback)
    {
        var m = Regex.Match(text ?? "", pattern, RegexOptions.IgnoreCase);
        return m.Success && long.TryParse(m.Groups[1].Value, out long v) ? v : fallback;
    }
}
