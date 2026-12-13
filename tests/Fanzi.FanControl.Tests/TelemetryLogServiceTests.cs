using Fanzi.FanControl.Services;
using System.IO;
using System.Text;

namespace Fanzi.FanControl.Tests;

public sealed class TelemetryLogServiceTests
{
    [Fact]
    public void BuildFirestoreDocumentJson_StaysStrictlyUnder4KbCap()
    {
        var sample = new TelemetrySample(
            TimestampUtc: new DateTime(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc),
            AppVersion: "4.8.0",
            OsVersion: "Microsoft Windows NT 10.0.26300.0",
            CpuModel: "AMD Ryzen 7 7800X3D 8-Core Processor",
            GpuModel: "NVIDIA GeForce RTX 4080 SUPER",
            CpuTempC: 64.5,
            GpuTempC: 58.2,
            FanCount: 5,
            HealthGrade: "A",
            WarningCount: 1,
            ErrorCount: 0);

        var issues = Enumerable.Repeat(new string('X', 300), 10).ToList();
        string json = TelemetryLogService.BuildFirestoreDocumentJson("a1b2c3d4e5f60718", sample, issues);
        int bytes = Encoding.UTF8.GetByteCount(json);

        Assert.True(bytes < TelemetryLogService.MaxFirebasePayloadBytes, $"Payload was {bytes} bytes");
        Assert.True(bytes < 2048, $"Compact payload should stay under 2 KB, got {bytes} B");
        Assert.Contains("\"appVersion\":{\"stringValue\":\"4.8.0\"}", json);
        Assert.Contains("\"installHash\":{\"stringValue\":\"a1b2c3d4e5f60718\"}", json);
    }

    [Fact]
    public void EnforceRollingCap_TrimsOldEntriesToStayUnderKbCap()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "fanzi-tel-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string file = Path.Combine(tempDir, "telemetry.jsonl");
            var sb = new StringBuilder();
            for (int i = 0; i < 40; i++)
                sb.AppendLine($"{{\"seq\":{i},\"pad\":\"{new string('a', 100)}\"}}");
            File.WriteAllText(file, sb.ToString(), Encoding.UTF8);

            Assert.True(new FileInfo(file).Length > 2048);
            TelemetryLogService.EnforceRollingCap(file, 2048);
            Assert.True(new FileInfo(file).Length < 3000);
            string remaining = File.ReadAllText(file, Encoding.UTF8);
            Assert.DoesNotContain("\"seq\":0,", remaining);
            Assert.Contains("\"seq\":39,", remaining);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CreateAnonymousInstallId_Returns16LowercaseHexChars()
    {
        string id = TelemetryLogService.CreateAnonymousInstallId();
        Assert.Equal(16, id.Length);
        Assert.All(id, c => Assert.True((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')));
    }
}
