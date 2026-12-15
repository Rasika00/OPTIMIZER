using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OPTIMIZER.Core.Models;

namespace OPTIMIZER.Core.Hardware;

/// <summary>
/// Queries real hardware specifications via DXGI (exact 64-bit dedicated VRAM & GPU adapter),
/// Win32 GlobalMemoryStatusEx (total & available RAM), and Registry/WMI (CPU model, cores, clock),
/// then classifies the PC into a performance tier and calculates a baseline tuning profile.
/// </summary>
public sealed class HardwareProfiler
{
    private const uint VendorIntel = 0x8086;
    private const uint VendorNvidia = 0x10DE;
    private const uint VendorAmd = 0x1002;
    private const uint VendorMicrosoftBasic = 0x1414;

    public HardwareProfile ProfileSystem()
    {
        var gpu = QueryPrimaryGpuViaDxgi();
        var (cpuName, physicalCores, logicalCores, maxClockMhz) = QueryCpuInfo();
        var (totalRamGb, availableRamGb) = QueryMemoryInfo();
        var gameModeEnabled = ReadGameModeEnabled();
        var (hagsSupported, hagsEnabled) = ReadHagsStatus();

        var tier = ClassifyTier(gpu.IsIntegrated, gpu.DedicatedVramGb, totalRamGb, availableRamGb, physicalCores);
        var (recOptTier, recFps) = CalculateBaseline(tier);

        return new HardwareProfile
        {
            GpuName = gpu.Name,
            GpuVendorId = gpu.VendorId,
            IsIntegratedGpu = gpu.IsIntegrated,
            DedicatedVramGb = Math.Round(gpu.DedicatedVramGb, 2),
            SharedMemoryGb = Math.Round(gpu.SharedMemoryGb, 2),
            CpuName = cpuName,
            PhysicalCores = physicalCores,
            LogicalProcessors = logicalCores,
            CpuMaxClockMhz = maxClockMhz,
            TotalRamGb = Math.Round(totalRamGb, 1),
            AvailableRamGb = Math.Round(availableRamGb, 1),
            IsGameModeEnabled = gameModeEnabled,
            IsHagsSupported = hagsSupported,
            IsHagsEnabled = hagsEnabled,
            Tier = tier,
            RecommendedOptimizationTier = recOptTier,
            RecommendedTargetFps = recFps
        };
    }

    public static HardwareTier ClassifyTier(
        bool isIntegratedGpu,
        double dedicatedVramGb,
        double totalRamGb,
        double availableRamGb,
        int physicalCores)
    {
        if (isIntegratedGpu || dedicatedVramGb < 2.0)
            return HardwareTier.IntegratedLowEnd;

        if (dedicatedVramGb < 4.5 || totalRamGb < 10.0 || physicalCores <= 4)
            return HardwareTier.LowEnd;

        if (dedicatedVramGb < 8.0 || availableRamGb < 5.0)
            return HardwareTier.MidRange;

        return HardwareTier.HighEnd;
    }

    public static (OptimizationTier Tier, int TargetFps) CalculateBaseline(HardwareTier hardwareTier) => hardwareTier switch
    {
        HardwareTier.IntegratedLowEnd => (OptimizationTier.UltraLow, 30),
        HardwareTier.LowEnd => (OptimizationTier.Low, 30),
        HardwareTier.MidRange => (OptimizationTier.Low, 60),
        HardwareTier.HighEnd => (OptimizationTier.Balanced, 60),
        _ => (OptimizationTier.Low, 30)
    };

    public static TuningPlan BuildTuningPlan(
        HardwareProfile hardware,
        OptimizationTier tier,
        int targetFps,
        int? customResolutionScalePercent = null)
    {
        int defaultScale = tier switch
        {
            OptimizationTier.Balanced => 100,
            OptimizationTier.Low => 80,
            OptimizationTier.UltraLow => 65,
            OptimizationTier.Potato => 50,
            _ => 80
        };

        int resScale = Math.Clamp(customResolutionScalePercent ?? defaultScale, 50, 100);
        bool lowVramOrIntegrated = hardware.IsIntegratedGpu || hardware.DedicatedVramGb < 2.0;

        int? targetW = null;
        int? targetH = null;
        if (lowVramOrIntegrated)
        {
            if (tier == OptimizationTier.UltraLow)
            {
                targetW = 1280;
                targetH = 720;
            }
            else if (tier == OptimizationTier.Potato)
            {
                targetW = 960;
                targetH = 540;
            }
        }

        return new TuningPlan
        {
            Tier = tier,
            TargetFps = Math.Clamp(targetFps, 24, 240),
            ResolutionScalePercent = resScale,
            TargetWidth = targetW,
            TargetHeight = targetH,
            DisableShadows = tier >= OptimizationTier.UltraLow,
            DisableFoliage = tier >= OptimizationTier.UltraLow,
            DisablePostProcessing = tier >= OptimizationTier.UltraLow,
            DisableAntiAliasing = tier >= OptimizationTier.UltraLow,
            DisableVolumetricFogAndBloom = tier >= OptimizationTier.Low,
            UsePotatoOverrides = tier == OptimizationTier.Potato
        };
    }

    // ── DXGI Native GPU Query (accurate 64-bit VRAM) ─────────────────────────

    private sealed record GpuInfo(string Name, uint VendorId, double DedicatedVramGb, double SharedMemoryGb, bool IsIntegrated);

    private static GpuInfo QueryPrimaryGpuViaDxgi()
    {
        try
        {
            var iidFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            int hr = CreateDXGIFactory1(ref iidFactory1, out var factoryPtr);
            if (hr == 0 && factoryPtr != IntPtr.Zero)
            {
                try
                {
                    var factory = (IDXGIFactory1)Marshal.GetObjectForIUnknown(factoryPtr);
                    try
                    {
                        GpuInfo? best = null;
                        for (uint i = 0; ; i++)
                        {
                            int enumHr = factory.EnumAdapters1(i, out var adapter);
                            if (enumHr != 0 || adapter == null)
                                break;

                            try
                            {
                                adapter.GetDesc1(out var desc);
                                // Skip software adapters (Microsoft Basic Render Driver)
                                if ((desc.Flags & 2) != 0 || desc.VendorId == VendorMicrosoftBasic)
                                    continue;

                                double vramGb = desc.DedicatedVideoMemory.ToUInt64() / (1024.0 * 1024.0 * 1024.0);
                                double sharedGb = desc.SharedSystemMemory.ToUInt64() / (1024.0 * 1024.0 * 1024.0);
                                var name = (desc.Description ?? "Unknown GPU").Trim();
                                bool integrated = IsIntegratedAdapter(name, desc.VendorId, vramGb);

                                var candidate = new GpuInfo(name, desc.VendorId, vramGb, sharedGb, integrated);

                                // Prefer highest dedicated VRAM (picks discrete dGPU over iGPU on laptops with both)
                                if (best == null ||
                                    (best.IsIntegrated && !candidate.IsIntegrated) ||
                                    candidate.DedicatedVramGb > best.DedicatedVramGb)
                                {
                                    best = candidate;
                                }
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(adapter);
                            }
                        }

                        if (best != null)
                            return best;
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(factory);
                    }
                }
                finally
                {
                    Marshal.Release(factoryPtr);
                }
            }
        }
        catch
        {
            // Fall through to WMI fallback
        }

        return QueryGpuFallbackWmi();
    }

    private static bool IsIntegratedAdapter(string name, uint vendorId, double dedicatedVramGb)
    {
        if (vendorId == VendorIntel && !name.Contains("Arc", StringComparison.OrdinalIgnoreCase))
            return true;

        if (dedicatedVramGb < 1.0)
            return true;

        if (name.Contains("Iris", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("UHD Graphics", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("HD Graphics", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Vega 8", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Vega 7", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Vega 6", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static GpuInfo QueryGpuFallbackWmi()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString()?.Trim() ?? "Unknown GPU";
                double vramGb = obj["AdapterRAM"] is uint bytes ? bytes / (1024.0 * 1024.0 * 1024.0) : 0;
                uint vendor = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? VendorNvidia
                    : name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? VendorAmd
                    : name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? VendorIntel : 0;
                return new GpuInfo(name, vendor, vramGb, 0, IsIntegratedAdapter(name, vendor, vramGb));
            }
        }
        catch { }

        return new GpuInfo("Unknown GPU", 0, 0, 0, true);
    }

    // ── CPU & RAM Queries ────────────────────────────────────────────────────

    private static (string Name, int PhysicalCores, int LogicalCores, int MaxClockMhz) QueryCpuInfo()
    {
        string cpuName = "Unknown CPU";
        int maxClockMhz = 0;
        int logical = Environment.ProcessorCount;
        int physical = Math.Max(1, logical / 2);

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key != null)
            {
                cpuName = (key.GetValue("ProcessorNameString")?.ToString() ?? cpuName).Trim();
                if (key.GetValue("~MHz") is int mhz)
                    maxClockMhz = mhz;
            }
        }
        catch { }

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT NumberOfCores, MaxClockSpeed, Name FROM Win32_Processor");
            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["NumberOfCores"] is uint cores && cores > 0)
                    physical = (int)cores;
                if (obj["MaxClockSpeed"] is uint clock && clock > 0)
                    maxClockMhz = (int)clock;
                if (cpuName == "Unknown CPU" && obj["Name"] is string n && !string.IsNullOrWhiteSpace(n))
                    cpuName = n.Trim();
                break;
            }
        }
        catch { }

        return (cpuName, physical, logical, maxClockMhz);
    }

    private static (double TotalGb, double AvailableGb) QueryMemoryInfo()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            double total = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            double avail = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
            return (total, avail);
        }

        return (0, 0);
    }

    public static bool ReadGameModeEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar");
            if (key?.GetValue("AutoGameModeEnabled") is int val)
                return val == 1;
            return true; // Windows 10/11 defaults Game Mode ON when absent
        }
        catch
        {
            return false;
        }
    }

    public static (bool Supported, bool Enabled) ReadHagsStatus()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            if (key?.GetValue("HwSchMode") is int mode)
                return (true, mode == 2);
            return (false, false);
        }
        catch
        {
            return (false, false);
        }
    }

    // ── Win32 & DXGI Interop ─────────────────────────────────────────────────

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();
        [PreserveSig] int EnumAdapters(uint adapter, out IntPtr ppAdapter);
        void MakeWindowAssociation();
        void GetWindowAssociation();
        void CreateSwapChain();
        void CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint adapter, [MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1 ppAdapter);
        [PreserveSig] int IsCurrent();
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();
        void EnumOutputs();
        void GetDesc();
        void CheckInterfaceSupport();
        [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 pDesc);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
