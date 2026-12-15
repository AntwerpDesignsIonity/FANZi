using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Tools;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Tests;

public sealed class PowerSuiteV49Tests
{
    [Fact]
    public async Task ArchiveStudio_CompressZipAndBatchExtractMultiple_WorksEndToEnd()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "fanzi-v49-archive-" + Guid.NewGuid().ToString("N"));
        var srcA = Path.Combine(tempRoot, "FolderA");
        var srcB = Path.Combine(tempRoot, "FolderB");
        var outDir = Path.Combine(tempRoot, "Extracted");
        Directory.CreateDirectory(srcA);
        Directory.CreateDirectory(srcB);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(srcA, "alpha.txt"), new string('A', 4096));
            await File.WriteAllTextAsync(Path.Combine(srcB, "beta.txt"), new string('B', 4096));

            var svc = new ArchiveStudioService();
            var zip1 = Path.Combine(tempRoot, "pack1.zip");
            var tgz2 = Path.Combine(tempRoot, "pack2.tar.gz");

            var c1 = await svc.CompressAsync(new[] { srcA }, zip1, ArchiveFormat.Zip, ArchiveCompressionPreset.Optimal);
            var c2 = await svc.CompressAsync(new[] { srcB }, tgz2, ArchiveFormat.TarGz, ArchiveCompressionPreset.Fast);

            Assert.True(c1.Succeeded, c1.Summary);
            Assert.True(c2.Succeeded, c2.Summary);
            Assert.True(File.Exists(zip1));
            Assert.True(File.Exists(tgz2));
            Assert.True(c1.SavedBytes > 0);

            var entries = await svc.InspectArchiveAsync(zip1);
            Assert.Contains(entries, e => e.Path.EndsWith("alpha.txt", StringComparison.OrdinalIgnoreCase));

            var extract = await svc.ExtractMultipleAsync(new[] { zip1, tgz2 }, outDir, subfolderPerArchive: true);
            Assert.True(extract.Succeeded, extract.Summary);
            Assert.Equal(2, extract.ItemsProcessed);
            Assert.True(File.Exists(Path.Combine(outDir, "pack1", "FolderA", "alpha.txt")));
            Assert.True(File.Exists(Path.Combine(outDir, "pack2", "FolderB", "beta.txt")));
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task FolderTree_ScansSizesAndBlocksProtectedSystemPaths()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "fanzi-v49-tree-" + Guid.NewGuid().ToString("N"));
        var bigSub = Path.Combine(tempRoot, "BigFolder");
        var smallSub = Path.Combine(tempRoot, "SmallFolder");
        Directory.CreateDirectory(bigSub);
        Directory.CreateDirectory(smallSub);

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(bigSub, "large.bin"), new byte[120_000]);
            await File.WriteAllBytesAsync(Path.Combine(smallSub, "tiny.bin"), new byte[20_000]);

            var svc = new FolderTreeService();
            var result = await svc.ScanAsync(tempRoot);

            Assert.Equal(140_000, result.Root.SizeBytes);
            Assert.Equal(2, result.Root.FileCount);
            Assert.Equal(2, result.Root.FolderCount);
            Assert.Equal("BigFolder", result.Root.Children[0].Name);
            Assert.True(result.Root.Children[0].PercentOfParent > 80.0);

            // Guardrail: never allow recycling Windows or root drive
            var (okRoot, _) = FolderTreeService.SendToRecycleBin(@"C:\");
            var (okWin, _) = FolderTreeService.SendToRecycleBin(@"C:\Windows");
            Assert.False(okRoot);
            Assert.False(okWin);
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    [Fact]
    public void FormatMaster_EnforcesStrictRemovableUsbSafetyAndBuildsValidDiskpartScript()
    {
        var osNvme = new RemovableDriveInfo(0, "Samsung 990 PRO", 1_000_000_000_000L, "NVMe", "GPT", "C:", true);
        var internalSata = new RemovableDriveInfo(1, "WD Blue", 2_000_000_000_000L, "SATA", "GPT", "D:", false);
        var safeUsb = new RemovableDriveInfo(2, "SanDisk Extreme", 64_000_000_000L, "USB", "MBR", "E:", false);

        Assert.False(FormatMasterService.IsSafeRemovableTarget(osNvme));
        Assert.False(FormatMasterService.IsSafeRemovableTarget(internalSata));
        Assert.True(FormatMasterService.IsSafeRemovableTarget(safeUsb));

        Assert.Throws<InvalidOperationException>(() =>
            FormatMasterService.BuildDiskpartScript(new FormatMasterRequest(osNvme, "BAD", "NTFS", "GPT", "Default", true, null)));

        var script = FormatMasterService.BuildDiskpartScript(
            new FormatMasterRequest(safeUsb, "IONITY_BOOT_12345", "FAT32", "MBR", "4096", true, null));

        Assert.Contains("select disk 2", script);
        Assert.Contains("convert mbr", script);
        Assert.Contains("active", script);
        Assert.Contains("format fs=fat32 label=\"IONITY_BOOT\" unit=4096 quick", script);
    }

    [Fact]
    public void NetworkAdvisor_ValidatesIpv4ParsesWifiAndRatesSecurityAccurately()
    {
        Assert.True(NetworkAdvisorService.IsValidIpv4("192.168.1.42"));
        Assert.False(NetworkAdvisorService.IsValidIpv4("999.1.1.1"));
        Assert.False(NetworkAdvisorService.IsValidIpv4("not-an-ip"));
        Assert.Equal("ASUS", NetworkAdvisorService.LookupMacVendor("04-D9-F5-11-22-33"));

        const string sampleNetsh = """
            SSID 1 : IonityLab-5G
                Network type            : Infrastructure
                Authentication          : WPA3-Personal
                Encryption              : CCMP
                BSSID 1                 : 04:d9:f5:aa:bb:cc
                     Signal             : 92%
                     Channel            : 36

            SSID 2 : FreeAirportWifi
                Network type            : Infrastructure
                Authentication          : Open
                Encryption              : None
                BSSID 1                 : aa:bb:cc:11:22:33
                     Signal             : 45%
                     Channel            : 6
            """;

        var networks = NetworkAdvisorService.ParseNetshWifiOutput(sampleNetsh);
        Assert.Equal(2, networks.Count);
        Assert.Equal("IonityLab-5G", networks[0].Ssid);
        Assert.Contains("A+", networks[0].SecurityGrade);
        Assert.Equal("FreeAirportWifi", networks[1].Ssid);
        Assert.Contains("F", networks[1].SecurityGrade);
    }

    [Fact]
    public void OsDiagnostics_ScoresHealthAndSeparatesKnownVsManualIssues()
    {
        var issues = new[]
        {
            new OsDiagnosticIssue("dism-corrupt", "System", DiagnosticSeverity.Critical, "DISM corrupt", "desc", true, "Fix", ""),
            new OsDiagnosticIssue("hw-whea-disk", "Hardware", DiagnosticSeverity.Critical, "WHEA error", "desc", false, "", "Check disk")
        };

        int score = OsDiagnosticsService.ComputeHealthScore(issues);
        Assert.Equal(60, score);
        Assert.Equal("C FAIR", OsDiagnosticsService.GradeFromScore(score).Grade);
    }

    [Fact]
    public void CaptureDisplay_PurePngEncoderWritesValidPngHeader()
    {
        var tempPng = Path.Combine(Path.GetTempPath(), "fanzi-png-test-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            byte[] bgra = new byte[4 * 4 * 4];
            CaptureDisplayService.WritePngFromBgra(tempPng, 4, 4, bgra);
            byte[] bytes = File.ReadAllBytes(tempPng);
            Assert.True(bytes.Length > 32);
            // Valid PNG signature: 89 50 4E 47 0D 0A 1A 0A
            Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, bytes.Take(8).ToArray());
        }
        finally
        {
            try { File.Delete(tempPng); } catch { }
        }
    }

    [Fact]
    public void BiosFirmware_DescribesBoostAndAspmModes()
    {
        Assert.Contains("Disabled", BiosFirmwareService.DescribeBoostMode(0));
        Assert.Contains("Aggressive", BiosFirmwareService.DescribeBoostMode(2));
        Assert.Contains("Max Performance", BiosFirmwareService.DescribeAspm(0));
    }
}
