using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Rgb;

namespace Fanzi.FanControl.Tests;

/// <summary>4.7: pump guard, cooler inventory, per-device owner, Windows Dynamic Lighting, take-over ledger.</summary>
public class V47Tests
{
    // ── Pump guard ───────────────────────────────────────────────────────────

    private static IEnumerable<(string, string, double?)> Pump(double? rpm) => new[] { ("p", "AIO_PUMP", rpm) };

    [Fact]
    public void Pump_stop_needs_a_running_pump_and_three_low_polls()
    {
        var g = new PumpGuard();
        // Never seen running (e.g. a header that always reads 0): no alarm.
        for (int i = 0; i < 5; i++) Assert.Empty(g.Update(Pump(0), null));

        g = new PumpGuard();
        Assert.Empty(g.Update(Pump(2400), null));
        Assert.Empty(g.Update(Pump(0), null));
        Assert.Empty(g.Update(Pump(0), null));
        var e = Assert.Single(g.Update(Pump(0), null));
        Assert.Equal(PumpGuardEventKind.PumpStopped, e.Kind);
        Assert.True(g.EmergencyActive);
        // Stays latched without repeating.
        Assert.Empty(g.Update(Pump(0), null));
        // Recovers after three good polls.
        Assert.Empty(g.Update(Pump(2400), null));
        Assert.Empty(g.Update(Pump(2400), null));
        Assert.Equal(PumpGuardEventKind.PumpRecovered, Assert.Single(g.Update(Pump(2400), null)).Kind);
        Assert.False(g.EmergencyActive);
    }

    [Fact]
    public void A_single_dropout_or_a_missing_reading_is_not_a_stop()
    {
        var g = new PumpGuard();
        g.Update(Pump(2400), null);
        Assert.Empty(g.Update(Pump(0), null));
        Assert.Empty(g.Update(Pump(2300), null));
        Assert.Empty(g.Update(Pump(0), null));
        Assert.Empty(g.Update(Pump(null), null));
        Assert.Empty(g.Update(Pump(0), null));
        Assert.False(g.EmergencyActive);
    }

    private static CoolingLoopSnapshot Loop(double? c = null, double? f = null) => new("Kraken X63", c, 2400, f, null);

    [Fact]
    public void Coolant_levels_use_hysteresis()
    {
        var g = new PumpGuard();
        Assert.Empty(g.Update(Array.Empty<(string, string, double?)>(), Loop(32)));
        Assert.Equal(PumpGuardEventKind.CoolantWarm, Assert.Single(g.Update(Array.Empty<(string, string, double?)>(), Loop(45.5))).Kind);
        Assert.Equal(PumpGuardEventKind.CoolantHot, Assert.Single(g.Update(Array.Empty<(string, string, double?)>(), Loop(50.2))).Kind);
        Assert.True(g.EmergencyActive);
        Assert.Empty(g.Update(Array.Empty<(string, string, double?)>(), Loop(49)));        // inside the 2 °C band
        Assert.Equal(PumpGuardEventKind.CoolantWarm, Assert.Single(g.Update(Array.Empty<(string, string, double?)>(), Loop(47.5))).Kind);
        Assert.False(g.EmergencyActive);
        Assert.Equal(PumpGuardEventKind.CoolantOk, Assert.Single(g.Update(Array.Empty<(string, string, double?)>(), Loop(42))).Kind);
    }

    [Fact]
    public void Low_flow_after_flow_was_seen_is_an_emergency()
    {
        var g = new PumpGuard();
        var none = Array.Empty<(string, string, double?)>();
        Assert.Empty(g.Update(none, Loop(f: 5)));   // never armed
        g.Update(none, Loop(f: 120));
        g.Update(none, Loop(f: 8));
        g.Update(none, Loop(f: 8));
        Assert.Equal(PumpGuardEventKind.FlowLow, Assert.Single(g.Update(none, Loop(f: 8))).Kind);
        Assert.True(g.EmergencyActive);
        g.Update(none, Loop(f: 110)); g.Update(none, Loop(f: 110));
        Assert.Equal(PumpGuardEventKind.FlowOk, Assert.Single(g.Update(none, Loop(f: 110))).Kind);
    }

    [Theory]
    [InlineData("Liquid Temperature", true)]
    [InlineData("Coolant", true)]
    [InlineData("Water In", true)]
    [InlineData("CPU Core", false)]
    [InlineData("System", false)]
    [InlineData(null, false)]
    public void Coolant_sensor_names(string? name, bool expected) => Assert.Equal(expected, CoolingLoopNames.IsCoolantSensor(name));

    // ── Cooler inventory ─────────────────────────────────────────────────────

    [Fact]
    public void Cooler_inventory_separates_driven_vendor_app_and_board_pumps()
    {
        var usb = new[]
        {
            ("NZXT Kraken X63", @"USB\VID_1E71&PID_2007\5&1"),
            ("iCUE H150i ELITE CAPELLIX", @"USB\VID_1B1C&PID_0C20\6&2"),
            ("K70 RGB PRO keyboard", @"USB\VID_1B1C&PID_1B49\7&3"),         // Corsair keyboard: not a cooler
            ("Galahad AIO", @"HID\VID_0CF2&PID_A101\8&4"),
            ("Some mouse", @"HID\VID_046D&PID_C08B\9&5"),
            ("iCUE H150i ELITE CAPELLIX", @"HID\VID_1B1C&PID_0C20&MI_00\6&9"),  // same device, second interface
        };
        var list = CoolingHardwareInventory.Classify(usb, new[] { "NZXT Kraken X3" }, new[] { "AIO_PUMP" });

        Assert.Equal(4, list.Count);
        Assert.Contains(list, c => c.Name == "NZXT Kraken X3" && c.Support == CoolerSupport.Driven);
        Assert.DoesNotContain(list, c => c.VidPid == "1E71:2007");          // already listed through LibreHardwareMonitor
        var corsair = Assert.Single(list, c => c.Maker == "Corsair");
        Assert.Equal(CoolerSupport.VendorAppNeeded, corsair.Support);
        Assert.Contains("iCUE", corsair.Note);
        Assert.Contains(list, c => c.Maker == "Lian Li" && c.Support == CoolerSupport.VendorAppNeeded);
        Assert.Contains(list, c => c.Name == "AIO_PUMP" && c.Support == CoolerSupport.BoardHeader);

        var nothing = CoolingHardwareInventory.Classify(Array.Empty<(string, string)>(), Array.Empty<string>(), Array.Empty<string>());
        Assert.Empty(nothing);
    }

    // ── Per-device owner ─────────────────────────────────────────────────────

    [Fact]
    public void Owner_keys_ignore_the_per_boot_hid_instance()
    {
        string a = RgbDeviceOwnership.Key("Razer BlackWidow", "Razer", @"HID: \\?\HID#VID_1532&PID_0241&MI_02#8&2ef87a24&0&0000#{4d1e55b2}");
        string b = RgbDeviceOwnership.Key("Razer BlackWidow", "Razer", @"HID: \\?\HID#VID_1532&PID_0241&MI_02#9&11aa22bb&0&0000#{4d1e55b2}");
        Assert.Equal(a, b);
        Assert.NotEqual(a, RgbDeviceOwnership.Key("Razer BlackWidow", "Razer", @"HID: \\?\HID#VID_1532&PID_0242&MI_02#8&1#{x}"));
        Assert.Equal("I2C: PawnIO SMBus PIIX4 0, address 0x71", RgbDeviceOwnership.NormaliseLocation("I2C: PawnIO SMBus PIIX4 0, address 0x71"));
    }

    [Fact]
    public void Owner_cycle_and_store()
    {
        Assert.Equal(RgbDeviceOwner.Vendor, RgbDeviceOwnership.Next(RgbDeviceOwner.Fanzi));
        Assert.Equal(RgbDeviceOwner.Off, RgbDeviceOwnership.Next(RgbDeviceOwner.Vendor));
        Assert.Equal(RgbDeviceOwner.Fanzi, RgbDeviceOwnership.Next(RgbDeviceOwner.Off));

        var o = new RgbDeviceOwnership();
        Assert.Equal(RgbDeviceOwner.Fanzi, o.Resolve("x"));
        o.Set(new Dictionary<string, string> { ["k1"] = "Vendor", ["k2"] = "Off", ["k3"] = "Fanzi", ["k4"] = "junk" });
        Assert.Equal(RgbDeviceOwner.Vendor, o.Resolve("K1"));
        Assert.Equal(RgbDeviceOwner.Off, o.Resolve("k2"));
        Assert.Equal(RgbDeviceOwner.Fanzi, o.Resolve("k3"));
        Assert.Equal(RgbDeviceOwner.Fanzi, o.Resolve("k4"));
        o.Set(null);
        Assert.Equal(RgbDeviceOwner.Fanzi, o.Resolve("k1"));
        Assert.Equal("Its own app", RgbDeviceOwnership.Label(RgbDeviceOwner.Vendor));
    }

    // ── Windows Dynamic Lighting ─────────────────────────────────────────────

    [Fact]
    public void Dynamic_lighting_parsing()
    {
        // Device names exactly as found in the registry on Johan's PC (2026-12-08).
        const string real = "HID#VID_0416&PID_5020&MI_01#a&7023842&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        const string virt = "HID#HID_DEVICE_SYSTEM_VHF#8&2ef87a24&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        Assert.Equal("0416:5020", WindowsDynamicLighting.VidPidOf(real));
        Assert.Equal("", WindowsDynamicLighting.VidPidOf(virt));

        Assert.Equal(new RgbColor(0xD4, 0x78, 0x00), WindowsDynamicLighting.FromArgb(0xFFD47800));
        Assert.Equal(new RgbColor(0x68, 0x00, 0x81), WindowsDynamicLighting.FromAbgr(0xFF810068));

        var devices = new[] { new DynamicLightingDevice(real, "0416:5020", true), new DynamicLightingDevice(virt, "", true) };
        var on = new DynamicLightingState(true, true, devices, null, false);
        var dl = Assert.Single(on.ActiveDevices);       // the virtual device is not real hardware
        Assert.Equal("0416:5020", dl.VidPid);
        Assert.Empty((on with { GlobalEnabled = false }).ActiveDevices);

        Assert.True(WindowsDynamicLighting.SharesDevice(@"HID: \\?\HID#VID_0416&PID_5020&MI_01#a&1#{x}", on.ActiveDevices));
        Assert.False(WindowsDynamicLighting.SharesDevice("I2C: PawnIO SMBus PIIX4 0, address 0x71", on.ActiveDevices));
        Assert.False(WindowsDynamicLighting.SharesDevice(null, on.ActiveDevices));
    }

    // ── Take-over ────────────────────────────────────────────────────────────

    [Fact]
    public void More_lighting_only_tools_are_closed_automatically_and_suites_never()
    {
        foreach (var p in new[] { "Artemis RGB", "Project Aurora", "JackNet RGB Sync", "SignalRGB" })
            Assert.True(RgbTakeOver.IsLightingOnly(p), p);
        foreach (var p in new[] { "Corsair iCUE", "NZXT CAM", "Razer Synapse", "Logitech G HUB", "Gigabyte Control Center" })
            Assert.False(RgbTakeOver.IsLightingOnly(p), p);

        var c = RgbConflictDetector.Classify(new[] { ("Artemis.UI.Windows", 11), ("RGBSync+", 12) });
        Assert.Equal(new[] { "Artemis RGB", "JackNet RGB Sync" }, c.Select(x => x.Product).ToArray());
    }

    [Fact]
    public void Ledger_gives_closed_apps_back_once()
    {
        TakeOverLedger.Clear();
        TakeOverLedger.RestoreOnExit = true;
        TakeOverLedger.RecordService("SignalRgb.Service");
        TakeOverLedger.RecordProgram(@"C:\Program Files\SignalRgb\SignalRgb.exe", "SignalRGB");
        TakeOverLedger.RecordProgram(@"C:\Tools\Artemis\Artemis.UI.Windows.exe", "Artemis RGB");

        var started = new List<string>();
        int n = TakeOverLedger.RestoreAll(
            startService: s => { started.Add("svc:" + s); return true; },
            isRunning: exe => exe.Contains("SignalRgb"),                 // the service brought SignalRGB back by itself
            startProgram: exe => started.Add("exe:" + exe));
        Assert.Equal(2, n);
        Assert.Equal(new[] { "svc:SignalRgb.Service", @"exe:C:\Tools\Artemis\Artemis.UI.Windows.exe" }, started);
        Assert.Equal(0, TakeOverLedger.RestoreAll(_ => true, _ => false, _ => { }));   // cleared

        TakeOverLedger.RecordService("X");
        TakeOverLedger.RestoreOnExit = false;
        Assert.Equal(0, TakeOverLedger.RestoreAll(_ => throw new Exception("must not run"), _ => false, _ => { }));
        TakeOverLedger.RestoreOnExit = true;
    }

    [Fact]
    public void New_settings_defaults()
    {
        var s = new AppSettings();
        Assert.True(s.RgbRestoreAppsOnExit);
        Assert.False(s.RgbFollowWindows);
        Assert.Empty(s.RgbDeviceOwners);
        Assert.Empty(s.DynamicLightingTakenOver);
        s.RgbDeviceOwners = null!;
        s.DynamicLightingTakenOver = null!;
        s.Normalize();
        Assert.NotNull(s.RgbDeviceOwners);
        Assert.NotNull(s.DynamicLightingTakenOver);
    }
}
