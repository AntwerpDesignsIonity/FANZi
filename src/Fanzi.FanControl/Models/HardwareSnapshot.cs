using System;
using System.Collections.Generic;

namespace Fanzi.FanControl.Models;

public sealed record HardwareSnapshot(
    DateTimeOffset Timestamp,
    double? CpuPackageTemperature,
    double? CpuAverageTemperature,
    double? CpuHotspotTemperature,
    double? CpuTotalLoadPercent,
    double? CpuAverageClockMhz,
    double? CpuPackagePowerWatts,
    double? CpuCoreVoltage,
    double? GpuCoreTemperature,
    double? GpuHotspotTemperature,
    double? GpuLoadPercent,
    double? GpuCoreClockMhz,
    double? GpuPowerWatts,
    FanChannelSnapshot? CpuFan,
    IReadOnlyList<CpuReadingSnapshot> CpuReadings,
    IReadOnlyList<GpuReadingSnapshot> GpuReadings,
    IReadOnlyList<FanChannelSnapshot> Fans,
    string StatusMessage,
    string? CpuName,
    string? GpuName,
    double? GpuMemoryUsedMb,
    double? GpuMemoryTotalMb)
{
    /// <summary>4.7: liquid-cooler loop readings (coolant temperature, pump RPM, flow); null without a cooler.</summary>
    public Fanzi.FanControl.Services.CoolingLoopSnapshot? CoolingLoop { get; init; }

    /// <summary>4.7: names of the coolers / fan controllers LibreHardwareMonitor opened (Kraken, D5 Next …).</summary>
    public IReadOnlyList<string> CoolerNames { get; init; } = Array.Empty<string>();

    /// <summary>4.7: other temperatures worth watching — drives (NVMe / SSD / HDD), motherboard / VRM / chipset.</summary>
    public IReadOnlyList<SystemReadingSnapshot> SystemReadings { get; init; } = Array.Empty<SystemReadingSnapshot>();
}

/// <summary>4.7: one extra reading for the System monitor ("Storage", "Samsung 990 PRO", "Temperature", 41.0).</summary>
public sealed record SystemReadingSnapshot(string Group, string Source, string Name, double Value, string Unit);