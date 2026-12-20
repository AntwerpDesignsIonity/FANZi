using Fanzi.FanControl.Services;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Fanzi.FanControl.Tests;

public sealed class OmniV60Tests
{
    [Fact]
    public void WifiSignalPercentToDbm_AndDeadZoneGrading_AreAccurate()
    {
        Assert.Equal(-50.0, AdvancedNetworkDiagService.SignalPercentToDbm(100));
        Assert.Equal(-75.0, AdvancedNetworkDiagService.SignalPercentToDbm(50));
        Assert.Equal(-100.0, AdvancedNetworkDiagService.SignalPercentToDbm(0));

        var optimal = AdvancedNetworkDiagService.EvaluateSignalZone(-52, 1);
        Assert.Contains("Optimal", optimal.ZoneRating);
        Assert.Equal("Low", optimal.CongestionGrade);

        var deadZone = AdvancedNetworkDiagService.EvaluateSignalZone(-81, 6);
        Assert.Contains("Dead-Zone", deadZone.ZoneRating);
        Assert.Equal("High", deadZone.CongestionGrade);
        Assert.Contains("Dead-zone", deadZone.Advice);
    }

    [Fact]
    public void DnsQueryPacket_AndWiresharkPcap_AreStandardsCompliant()
    {
        byte[] dns = AdvancedNetworkDiagService.BuildDnsQueryPacket("ionity.today", 15, 0x1234);
        Assert.True(dns.Length > 20);
        Assert.Equal(0x12, dns[0]);
        Assert.Equal(0x34, dns[1]);
        Assert.Equal(0x01, dns[5]); // QDCOUNT = 1

        var flows = new[]
        {
            new OutboundConnectionEntry(4242, "FanziTest", "TCP", "192.168.1.10:51234", "1.1.1.1", 443, "one.one.one.one", "ESTABLISHED", "HTTPS flow"),
            new OutboundConnectionEntry(4242, "FanziTest", "UDP", "192.168.1.10:53001", "8.8.8.8", 53, "dns.google", "STATELESS", "DNS flow")
        };

        byte[] pcap = AdvancedNetworkDiagService.BuildPcapBytes(flows);
        Assert.True(pcap.Length > 100);
        // Little-endian libpcap magic 0xA1B2C3D4 -> D4 C3 B2 A1
        Assert.Equal(0xD4, pcap[0]);
        Assert.Equal(0xC3, pcap[1]);
        Assert.Equal(0xB2, pcap[2]);
        Assert.Equal(0xA1, pcap[3]);
    }

    [Fact]
    public void PhoneBatteryLabParser_AndZeroRootCommandBuilders_WorkCorrectly()
    {
        const string batDump = """
            Current Battery Service state:
              AC powered: true
              USB powered: false
              Wireless powered: false
              status: 2
              level: 82
              voltage: 4320
              temperature: 345
              Charge counter: 3690000
              cycle count: 142
            """;
        const string statsDump = """
            Capacity: 5000
            Deep sleep: 88.5%
            Uid u0a214: 142.5 ( cpu=40 )
            Uid u0a102: 38.0 ( wifi=12 )
            """;

        var snap = PhoneCompanionService.ParseBatteryDumpsys(batDump, statsDump, 5000, 80, sysCurrentNow: "2400000", sysCycleCount: "142");
        Assert.True(snap.DeviceConnected);
        Assert.Equal(82, snap.LevelPercent);
        Assert.True(snap.IsCharging);
        Assert.True(snap.ChargeAlarmTriggered); // 82% >= 80% alarm limit
        Assert.Equal(3690.0, snap.CurrentMahCounter);
        Assert.Equal(4500.0, snap.EstimatedFullCapacityMah);
        Assert.Equal(90.0, snap.HealthPercent);
        Assert.Equal(142, snap.CycleCount);
        Assert.Equal(2400.0, snap.LiveCurrentMa);
        Assert.Equal(4.32, snap.VoltageV);
        Assert.Equal(34.5, snap.TemperatureC);
        Assert.Equal(88.5, snap.DeepSleepPercent);
        Assert.Equal(2, snap.TopAppDrain.Count);

        Assert.Contains("icon_blacklist \"bluetooth,nfc\"", PhoneCompanionService.BuildStatusBarBlacklistCommand(new[] { "bluetooth", "nfc" }));
        Assert.Contains("immersive.full=*", PhoneCompanionService.BuildImmersiveModeCommand("full", "*"));
        Assert.DoesNotContain("bluetooth", PhoneCompanionService.BuildAirplaneModeRadiosCommand(keepBluetooth: true, keepWifi: true));
        Assert.DoesNotContain("wifi", PhoneCompanionService.BuildAirplaneModeRadiosCommand(keepBluetooth: true, keepWifi: true));
        var anims = PhoneCompanionService.BuildAnimationScaleCommands(0.75);
        Assert.Equal(3, anims.Length);
        Assert.All(anims, c => Assert.EndsWith("0.75", c));
    }

    [Fact]
    public async Task SafeVault_EncryptsDecrypts_RejectsWrongPin_AndSmartCleanupFindsDuplicates()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "fanzi_v6_test_" + Guid.NewGuid().ToString("N")[..8]);
        string vaultDir = Path.Combine(tempDir, "Vault");
        string scanDir = Path.Combine(tempDir, "Scan");
        Directory.CreateDirectory(scanDir);

        try
        {
            // Prepare duplicate files & small image for Smart Cleanup
            byte[] dupBytes = Encoding.UTF8.GetBytes(new string('A', 4096));
            string f1 = Path.Combine(scanDir, "photo_a.jpg");
            string f2 = Path.Combine(scanDir, "photo_b_copy.jpg");
            await File.WriteAllBytesAsync(f1, dupBytes);
            await File.WriteAllBytesAsync(f2, dupBytes);

            using var svc = new VaultFileShareService(vaultDir);
            var cards = await svc.ScanSmartCleanupCardsAsync(scanDir);
            var dupCard = cards.First(c => c.Category == "Duplicates");
            Assert.Equal(1, dupCard.ItemCount);

            // Safe Vault init, encrypt, lock, reject wrong PIN, unlock right PIN, decrypt
            var init = svc.InitializeOrUnlockVault("8426");
            Assert.True(init.Ok);
            Assert.True(svc.IsVaultUnlocked);

            var enc = await svc.ImportFileToVaultAsync(f1, removeOriginal: false);
            Assert.True(enc.Ok);
            Assert.NotNull(enc.Item);

            svc.LockVault();
            Assert.False(svc.IsVaultUnlocked);

            var bad = svc.InitializeOrUnlockVault("9999");
            Assert.False(bad.Ok);
            Assert.False(svc.IsVaultUnlocked);

            var good = svc.InitializeOrUnlockVault("8426");
            Assert.True(good.Ok);

            string exportDir = Path.Combine(tempDir, "Out");
            var dec = await svc.ExportFileFromVaultAsync(enc.Item!.Id, exportDir);
            Assert.True(dec.Ok);
            Assert.Equal(dupBytes, await File.ReadAllBytesAsync(dec.OutputPath));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task FocusLockout_EnforcesSettingsLock_AndAntivirusDetectsAndQuarantinesEicar()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "fanzi_v6_sec_" + Guid.NewGuid().ToString("N")[..8]);
        string scanDir = Path.Combine(tempDir, "Downloads");
        Directory.CreateDirectory(scanDir);

        try
        {
            var svc = new FocusLockoutAntivirusService(tempDir);
            Assert.True(svc.CanModifySettings);

            var lo = svc.StartStrictLockout(new[] { "nonexistent_game_xyz" }, Array.Empty<string>(), 15, "UnitTest Lock");
            Assert.True(lo.Ok);
            Assert.True(svc.IsLockoutActive);
            Assert.False(svc.CanModifySettings);

            var wrongUnlock = svc.AttemptEmergencyUnlock("wrong phrase");
            Assert.False(wrongUnlock.Ok);
            Assert.True(svc.IsLockoutActive);

            var rightUnlock = svc.AttemptEmergencyUnlock(FocusLockoutAntivirusService.DefaultEmergencyPhrase);
            Assert.True(rightUnlock.Ok);
            Assert.False(svc.IsLockoutActive);

            // Benign synthetic payload whose SHA-256 is registered into our threat engine (avoids triggering Windows Defender RTP)
            byte[] syntheticThreat = Encoding.UTF8.GetBytes("FANZI-IONITY-BENIGN-SIGNATURE-TEST-SAMPLE-V6");
            string sampleHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(syntheticThreat));
            svc.RegisterSignatureForTesting(sampleHash);
            string threatPath = Path.Combine(scanDir, "sample_threat.bin");
            await File.WriteAllBytesAsync(threatPath, syntheticThreat);

            var summary = await svc.RunSecurityScanAsync(scanDir, scanSystemHooks: false);
            Assert.True(summary.ThreatsFound >= 1);
            Assert.Contains(summary.Findings, f => f.Location == threatPath);

            var fix = svc.QuarantineAndFixAll(summary.Findings);
            Assert.True(fix.FixedCount >= 1);
            Assert.False(File.Exists(threatPath));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task LocalQaServerService_ServesHtmlAndStatusJsonOnLoopback()
    {
        using var server = new LocalQaServerService();
        Assert.True(server.Start(0)); // Ephemeral loopback port
        Assert.True(server.Port > 0);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        string html = await http.GetStringAsync(server.BaseUrl);
        Assert.Contains("FANZi IO-nity", html);
        Assert.Contains("ionity.co.za", html);
        Assert.Contains("pullout-sidebar", html);
        Assert.Contains("rgbPerimeterSpin", html);
        Assert.Contains("folder-tab", html);
        Assert.Contains("tabDropdown", html);
        Assert.DoesNotContain("ready in FANZi Desktop", html);

        string json = await http.GetStringAsync(server.BaseUrl + "api/status");
        Assert.Contains("\"ok\":true", json);
        Assert.Contains($"\"version\":\"{AppVersion.Display}\"", json);
        Assert.Contains("\"version\":\"9.0.0\"", json);
        Assert.Contains("gearPopover", html);
        Assert.Contains("v9TabEnhancerBar", html);

        foreach (var ep in new[]
        {
            "api/sys/power-awake", "api/sys/clipboard", "api/sys/radios", "api/sys/display",
            "api/fans/state", "api/sensors/heatmap", "api/rgb/state", "api/tasks/list",
            "api/network/traffic", "api/power/overview", "api/cleaner/scan",
            "api/tools/bios", "api/alerts/logs", "api/settings/state"
        })
        {
            string res = await http.GetStringAsync(server.BaseUrl + ep);
            Assert.Contains("\"ok\":true", res);
        }
    }

    [Fact]
    public void SystemControlHub_PowerCfgParser_ClipboardHistory_DisplayModes_AndViewportScale_Work()
    {
        const string samplePowerCfg = """
            DISPLAY:
            [PROCESS] \Device\HarddiskVolume3\Program Files\VideoLAN\VLC\vlc.exe
            Playing video.

            SYSTEM:
            [PROCESS] \Device\HarddiskVolume3\Program Files\PowerToys\PowerToys.Awake.exe
            Awake mode active.

            AWAYMODE:
            None.
            """;
        var parsed = SystemControlHubService.ParsePowerCfgRequests(samplePowerCfg);
        Assert.Equal(2, parsed.Count);
        Assert.Contains(parsed, p => p.Category == "DISPLAY" && p.Name == "vlc.exe");
        Assert.Contains(parsed, p => p.Category == "SYSTEM" && p.Name == "PowerToys.Awake.exe");

        string tempDir = Path.Combine(Path.GetTempPath(), "fanzi_v63_clip_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using var hub = new SystemControlHubService(tempDir);
            var s1 = hub.AddCustomClip("Ionity Clip Alpha", copyToSystem: false, pin: true);
            Assert.Single(s1.History);
            Assert.True(s1.History[0].IsPinned);

            // Deduplicates consecutive identical clip
            var s2 = hub.AddCustomClip("Ionity Clip Alpha", copyToSystem: false, pin: false);
            Assert.Single(s2.History);

            var s3 = hub.AddCustomClip("Ionity Clip Beta", copyToSystem: false, pin: false);
            Assert.Equal(2, s3.History.Count);

            hub.ClearSystemAndHistoryClipboard(clearHistory: true);
            // Pinned entry survives clear
            var afterClear = hub.PollClipboardSnapshot();
            Assert.Contains(afterClear.History, h => h.IsPinned && h.FullText == "Ionity Clip Alpha");

            var display = hub.GetDisplayOverview();
            Assert.True(display.CurrentMode.Width >= 800);
            Assert.True(display.CurrentMode.Height >= 600);
            Assert.NotEmpty(display.SupportedModes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        using var vm = new Fanzi.FanControl.ViewModels.OmniSuiteViewModel();
        vm.FanziViewportScale = 2.5;
        Assert.Equal(1.35, vm.FanziViewportScale);
        vm.FanziViewportScale = 0.2;
        Assert.Equal(0.80, vm.FanziViewportScale);
    }

    [Fact]
    public void NeonRgbEdgeFrame_AdvancesPhaseAndShiftsPerimeterColorsClockwise()
    {
        var c0 = Fanzi.FanControl.Controls.NeonRgbEdgeFrame.SampleSpectrum(0.0, 0.0);
        var cShifted = Fanzi.FanControl.Controls.NeonRgbEdgeFrame.SampleSpectrum(0.25, 0.25);
        // Moving clockwise: position 0.25 at phase 0.25 matches position 0.0 at phase 0.0
        Assert.Equal(c0, cShifted);

        var cLater = Fanzi.FanControl.Controls.NeonRgbEdgeFrame.SampleSpectrum(0.0, 0.35);
        Assert.NotEqual(c0, cLater);

        // v9.0: LightBlue & CustomColor border tracer modes
        var blueCrest = Fanzi.FanControl.Controls.NeonRgbEdgeFrame.SampleModeColor(0.25, 0.25, "LightBlue", "#38BDF8");
        var blueTail = Fanzi.FanControl.Controls.NeonRgbEdgeFrame.SampleModeColor(0.02, 0.25, "LightBlue", "#38BDF8");
        Assert.True(blueCrest.B >= blueTail.B && blueCrest.G > blueTail.G);

        var customViolet = Fanzi.FanControl.Controls.NeonRgbEdgeFrame.SampleModeColor(0.10, 0.10, "CustomColor", "#8B5CF6");
        Assert.True(customViolet.B > 180 && customViolet.R > 120);
    }

    [Fact]
    public void OmniSuiteViewModel_PulloutSidebar_Dropdowns_Sliders_AndRelations_Work()
    {
        using var vm = new Fanzi.FanControl.ViewModels.OmniSuiteViewModel();
        Assert.False(vm.IsSidebarOpen);
        vm.ToggleSidebarCommand.Execute(null);
        Assert.True(vm.IsSidebarOpen);

        vm.SelectedSidebarFilter = "Network & RF";
        Assert.True(vm.ShowNetGroup);
        Assert.False(vm.ShowMobileGroup);
        Assert.False(vm.ShowStorageGroup);
        Assert.False(vm.ShowSecurityGroup);

        vm.AutomationIntervalSeconds = 45;
        Assert.Equal("45s", vm.AutomationIntervalLabel);
        vm.PhoneChargeAlarmLimit = 85;
        Assert.Equal("85%", vm.PhoneChargeAlarmLabel);

        int jumpedTab = -1;
        vm.NavigateCoreTabCallback = idx => jumpedTab = idx;
        vm.JumpToCoreTabCommand.Execute("5");
        Assert.Equal(5, jumpedTab);
        Assert.False(vm.IsSidebarOpen); // Auto-tucks when unpinned

        Assert.True(vm.QuickJumpOptions.Count >= 15);
        vm.SelectedQuickJump = vm.QuickJumpOptions.First(o => o.Target == "tab:6");
        Assert.Equal(6, jumpedTab);
    }

    [Fact]
    public void CpuMotherboardCooling_AndSafetyGuard_EnforceFloorAndCeilings_AndUniversalRgbPacksArgb()
    {
        Assert.Equal("Motherboard VRM / MOS (#3)", CpuMotherboardCoolingService.FormatSuperIoBoardZoneLabel("Temperature #3"));

        var svc = new CpuMotherboardCoolingService();
        var cfg = new SafetyGuardConfig(Enabled: true, MinFanFloorPercent: 25, CpuCeilingC: 92, BoardCeilingC: 82, LinkBoardToVrmTemp: true);

        // Normal idle: enforces 25% anti-stall floor even if 10% requested
        var idle = svc.EvaluateSafetyGuard(42, 46, 38, 2400, true, requestedCpuDutyPct: 10, requestedBoardDutyPct: 15, cfg);
        Assert.False(idle.EmergencyOverride);
        Assert.Equal(25, idle.RecommendedCpuDutyPercent);
        Assert.True(idle.RecommendedBoardDutyPercent >= 25);

        // VRM breach (>= 82 °C): triggers 100% emergency override
        var vrmHot = svc.EvaluateSafetyGuard(68, 84, 55, 2400, true, 50, 50, cfg);
        Assert.True(vrmHot.EmergencyOverride);
        Assert.Equal(100, vrmHot.RecommendedBoardDutyPercent);

        // Universal Global RGB ARGB packing
        int dword = Fanzi.FanControl.Services.Rgb.UniversalRgbGlobalService.ToDynamicLightingArgbDword(new Fanzi.FanControl.Models.RgbColor(56, 189, 248), 1.0);
        Assert.Equal(unchecked((int)0xFF38BDF8u), dword);
    }

    [Fact]
    public void AutomatedClipboardEngine_ClassifiesTransformsExportsAndGuardsSecrets()
    {
        string tsvSample = "Domain\tVerified Data & Notes\tPhase 3 Connection\nAll 28 Systems\tSaved R500k/yr & R1,314,000/yr\tWave 1-4 onboarding";
        Assert.Equal("Table / TSV", SystemControlHubService.ClassifyClipboardContent("Text", tsvSample));
        Assert.Equal("Secret / Key", SystemControlHubService.ClassifyClipboardContent("Text", "sk-1234567890abcdefghijklmnop"));
        Assert.Equal("JSON", SystemControlHubService.ClassifyClipboardContent("Text", "{\"ok\":true}"));

        string md = SystemControlHubService.TransformTextStatic(tsvSample, "TsvToMarkdown", out _);
        Assert.Contains("| Domain | Verified Data & Notes | Phase 3 Connection |", md);
        Assert.Contains("| --- | --- | --- |", md);

        string cleaned = SystemControlHubService.TransformTextStatic("https://www.ionity.co.za/?utm_source=test&fbclid=123   hello   world", "CleanText", out _);
        Assert.DoesNotContain("utm_source", cleaned);
        Assert.DoesNotContain("fbclid", cleaned);

        string entities = SystemControlHubService.TransformTextStatic("Contact ai@ionity.today or https://www.ionity.co.za saving R500k/yr", "ExtractEntities", out _);
        Assert.Contains("ai@ionity.today", entities);
        Assert.Contains("https://www.ionity.co.za", entities);
        Assert.Contains("R500k/yr", entities);

        string tempDir = Path.Combine(Path.GetTempPath(), "fanzi_autoclip_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using var hub = new SystemControlHubService(tempDir);
            hub.AddCustomClip("Pinned Architecture Note", copyToSystem: false, pin: true);
            hub.AddCustomClip("Temporary Unpinned Note", copyToSystem: false, pin: false);
            string exportPath = Path.Combine(tempDir, "export.md");
            var ex = hub.ExportHistoryMarkdown(exportPath);
            Assert.True(ex.Ok);
            Assert.True(File.Exists(exportPath));
            Assert.Contains("Pinned Architecture Note", File.ReadAllText(exportPath));

            // Pinned-Only mode (-1) purges unpinned while preserving pinned
            Assert.True(hub.PurgeExpiredUnpinned(-1));
            var snap = hub.AddCustomClip("", copyToSystem: false, pin: false);
            Assert.Contains(snap.History, h => h.IsPinned && h.FullText == "Pinned Architecture Note");
            Assert.DoesNotContain(snap.History, h => h.FullText == "Temporary Unpinned Note");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        // Verify MarioSoundService WAV mapping & PCM gain scaler
        Assert.Equal("smb_coin.wav", MarioSoundService.MapEffectToWav("coin"));
        Assert.Equal("smb_powerup.wav", MarioSoundService.MapEffectToWav("powerup"));
        Assert.Equal("smb_1-up.wav", MarioSoundService.MapEffectToWav("1up"));
        Assert.Equal("smb_pipe.wav", MarioSoundService.MapEffectToWav("pipe"));

        string sfxDisk = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Fanzi.FanControl", "Assets", "Sfx", "smb_coin.wav"));
        Assert.True(File.Exists(sfxDisk), $"Expected downloaded Mario WAV at {sfxDisk}");
        byte[] rawCoin = File.ReadAllBytes(sfxDisk);
        byte[] scaledCoin = MarioSoundService.ScaleWavPcmGain(rawCoin, 0.25);
        Assert.Equal(rawCoin.Length, scaledCoin.Length);

        Assert.True(Fanzi.FanControl.Controls.MouseSensingAuraControl.AuraEnabledProperty.GetDefaultValue(typeof(Fanzi.FanControl.Controls.MouseSensingAuraControl)));
    }
}
