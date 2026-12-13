using Fanzi.FanControl.Services.Tools;

namespace Fanzi.FanControl.Tests;

public sealed class DriverUpdaterTests
{
    [Theory]
    [InlineData("PCI\\VEN_10DE&DEV_2684", "NVIDIA", "GeForce RTX 4090", "nvidia")]
    [InlineData("PCI\\VEN_1002&DEV_744C", "AMD", "AMD Radeon RX 7900 XTX", "amd-gpu")]
    [InlineData("PCI\\VEN_1022&DEV_14E0", "AMD", "AMD PSP 11.0 Device", "amd-chipset")]
    [InlineData("PCI\\VEN_8086&DEV_2725", "Intel Corporation", "Intel Wi-Fi 6E AX210", "intel")]
    [InlineData("PCI\\VEN_10EC&DEV_8125", "Realtek", "Realtek PCIe 2.5GbE Family Controller", "realtek")]
    [InlineData("PCI\\VEN_144D&DEV_A80A", "Samsung", "Samsung NVMe Controller", "samsung")]
    [InlineData("USB\\VID_1B1C&PID_0C10", "Corsair", "Corsair Commander PRO", "corsair")]
    [InlineData("USB\\VID_046D&PID_C547", "Logitech", "Logitech LIGHTSPEED Receiver", "logitech")]
    public void KnownDriverCatalog_MatchesHardwareIdOrVendor(string hwId, string mfg, string name, string expectedId)
    {
        var match = KnownDriverCatalog.Match(hwId, mfg, name);
        Assert.NotNull(match);
        Assert.Equal(expectedId, match!.Id);
        Assert.StartsWith("https://", match.OfficialUrl);
    }

    [Fact]
    public void KnownDriverCatalog_ReturnsNullForUnknownGenericDevice()
    {
        var match = KnownDriverCatalog.Match("ACPI\\PNP0C02", "Generic", "Motherboard resources");
        Assert.Null(match);
    }

    [Fact]
    public void ParseWindowsUpdateJson_ParsesArrayAndSingleObject()
    {
        const string json = """
        [
          {
            "Title": "NVIDIA - Display - 32.0.15.6636",
            "DriverModel": "NVIDIA GeForce RTX 4080 SUPER",
            "Manufacturer": "NVIDIA",
            "DriverClass": "Display",
            "DriverDate": "2025-11-12",
            "SizeMb": 642.5,
            "UpdateId": "abc-123"
          }
        ]
        """;

        var list = DriverUpdaterService.ParseWindowsUpdateJson(json);
        Assert.Single(list);
        Assert.Equal("NVIDIA - Display - 32.0.15.6636", list[0].Title);
        Assert.Equal("642.5 MB", list[0].SizeDisplay);
        Assert.Equal("abc-123", list[0].UpdateId);
    }

    [Fact]
    public void ParseWmiDriverDate_FormatsValidDateAndComputesAge()
    {
        var (formatted, age) = DriverUpdaterService.ParseWmiDriverDate("20220115000000.******+***");
        Assert.Equal("2022-01-15", formatted);
        Assert.NotNull(age);
        Assert.True(age > 365);
    }
}
