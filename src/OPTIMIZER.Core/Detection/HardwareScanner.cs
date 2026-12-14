using System;
using System.Management;
using OPTIMIZER.Core.Optimization;
using Serilog;

namespace OPTIMIZER.Core.Detection;

/// <summary>
/// Lightweight hardware scanner for detecting GPU vendor, RAM, CPU topology, and laptop form factor.
/// </summary>
public class HardwareScanner
{
    public string GpuName { get; private set; } = "Unknown";
    public double TotalRamGb { get; private set; }
    public bool IsComplete { get; private set; }
    public HardwareScanResult? Result { get; private set; }

    public void DetectHardwareQuick()
    {
        GpuName = GpuDetector.GetGpuName();
        TotalRamGb = DetectTotalRam();
        var topology = HybridCpuDetector.DetectTopology();

        Result = new HardwareScanResult
        {
            GpuVendor = DetectGpuVendor(),
            GpuName = GpuName,
            TotalCores = Environment.ProcessorCount,
            TotalLogicalProcessors = Environment.ProcessorCount,
            IsHybridCpu = topology.IsHybrid,
            TotalRamGb = TotalRamGb,
            IsLaptop = DetectIsLaptop()
        };

        IsComplete = true;
        Log.Information(
            "HardwareScanner: Quick detect - Vendor={Vendor}, Hybrid={Hybrid}, Laptop={Laptop}",
            Result.GpuVendor, Result.IsHybridCpu, Result.IsLaptop);
    }

    private static GpuVendor DetectGpuVendor()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT AdapterCompatibility, Name FROM Win32_VideoController");

            foreach (ManagementObject obj in searcher.Get())
            {
                var text = $"{obj["AdapterCompatibility"]} {obj["Name"]}";
                if (text.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Nvidia;
                if (text.Contains("AMD", StringComparison.OrdinalIgnoreCase) || text.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Amd;
                if (text.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Intel;
            }
        }
        catch { }

        return GpuVendor.Unknown;
    }

    private static double DetectTotalRam()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");
            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["TotalPhysicalMemory"] is ulong bytes)
                    return Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 1);
            }
        }
        catch { }

        return 0;
    }

    private static bool DetectIsLaptop()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT BatteryStatus FROM Win32_Battery");
            foreach (var _ in searcher.Get())
                return true;
        }
        catch { }

        return false;
    }
}
