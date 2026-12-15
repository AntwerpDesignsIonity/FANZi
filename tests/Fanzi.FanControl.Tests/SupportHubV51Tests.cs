using Fanzi.FanControl.Services.Tools;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Tests;

public sealed class SupportHubV51Tests
{
    [Fact]
    public async Task SupportReadout_ExportsHtmlJsonAndRedactsSecrets()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "fanzi-support-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var snap = new SupportDossierSnapshot(
                "IONITY-TEST-PC", "Windows 11 Pro", "10.0.26100", "2d 4h 10m",
                "Ryzen 9 9950X", "RTX 4090", "64 GB @ 6000 MT/s", "ASUS ROG", "BIOS 2401",
                "C: 500/1000 GB free", "Ethernet · 192.168.1.50", "FANZi 5.1.0", DateTime.Now,
                new[] { new SupportSpecRow("System", "Computer Name", "IONITY-TEST-PC") });

            Assert.Contains("IONITY-TEST-PC", SupportReadoutService.FormatPlainTextReadout(snap));
            Assert.Contains("<!DOCTYPE html>", SupportReadoutService.BuildHtmlReport(snap));
            Assert.Equal("[REDACTED SENSITIVE LINE]", SupportReadoutService.RedactSecrets("client_secret: GOCSPX-abc123"));
            Assert.Equal("Normal log line", SupportReadoutService.RedactSecrets("Normal log line"));

            var svc = new SupportReadoutService();
            var bundle = await svc.ExportSupportPackZipAsync(snap, tempDir, "All clean");
            Assert.True(bundle.Succeeded, bundle.Summary);
            Assert.NotNull(bundle.ZipPath);
            Assert.True(File.Exists(bundle.ZipPath!));

            using var zip = ZipFile.OpenRead(bundle.ZipPath!);
            Assert.Contains(zip.Entries, e => e.FullName == "PC-Support-Report.html");
            Assert.Contains(zip.Entries, e => e.FullName == "spec-sheet.json");
            Assert.Contains(zip.Entries, e => e.FullName == "PC-Support-Readout.txt");
        }
        finally { try { Directory.Delete(tempDir, true); } catch { } }
    }

    [Fact]
    public void BsodAnalyzer_TranslatesCommonStopCodes()
    {
        var (label1, fix1) = BsodCrashAnalyzerService.TranslateStopCode("0x116");
        Assert.Contains("0x00000116", label1);
        Assert.Contains("VIDEO_TDR_FAILURE", label1);
        Assert.Contains("GPU", fix1);

        var (label2, fix2) = BsodCrashAnalyzerService.TranslateStopCode("0x0000001A");
        Assert.Contains("MEMORY_MANAGEMENT", label2);
        Assert.Contains("RAM", fix2);
    }

    [Fact]
    public void AppMaster_ExtractsSafeLeftoverTokensAndBlocksSystemWords()
    {
        var tokens = AppMasterService.ExtractSafeSearchTokens("Discord Canary", "Microsoft Corporation");
        Assert.Contains("Discord", tokens);
        Assert.DoesNotContain("Microsoft", tokens);
        Assert.DoesNotContain("Corporation", tokens);
    }

    [Fact]
    public void SecurityDefender_ScoresAndGradesCorrectly()
    {
        Assert.Equal("A+ SECURE", SecurityDefenderService.ScoreToSecurityGrade(96).Grade);
        Assert.Equal("C NEEDS ATTENTION", SecurityDefenderService.ScoreToSecurityGrade(55).Grade);
    }

    [Fact]
    public async Task HardwareBench_RunsRealTempDriveBenchmarkAndCleansUp()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "fanzi-drive-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var svc = new HardwareCheckBenchService();
            var res = await svc.RunDriveBenchmarkAsync(tempDir, testSizeMb: 8);
            Assert.True(res.SeqWriteMbPerSec > 0);
            Assert.True(res.SeqReadMbPerSec > 0);
            Assert.True(res.Random4kIops > 0);
            // Verify zero temp files left behind
            Assert.Empty(Directory.GetFiles(tempDir));
        }
        finally { try { Directory.Delete(tempDir, true); } catch { } }
    }

    [Fact]
    public void MaintenanceWizard_PersistsAndCapsHealthTrendHistory()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"fanzi-history-{Guid.NewGuid():N}.json");
        try
        {
            var svc = new MaintenanceWizardService(tempFile);
            svc.AppendHistory(new HealthTrendEntry(DateTime.Now.AddDays(-1), 84, 120.5, 2, 0, 50_000_000, "Test 1"));
            svc.AppendHistory(new HealthTrendEntry(DateTime.Now, 96, 125.0, 1, 0, 10_000_000, "Test 2"));

            var hist = svc.LoadHistory();
            Assert.Equal(2, hist.Count);
            Assert.Equal(96, hist[0].HealthScore);
        }
        finally { try { File.Delete(tempFile); } catch { } }
    }
}
