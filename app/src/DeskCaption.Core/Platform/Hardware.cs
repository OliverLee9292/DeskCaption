using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace DeskCaption.Platform
{
    public sealed class Gpu
    {
        public string Name;

        /// Memory of its own, in bytes. Integrated graphics report a small carve-out here and use system memory.
        public long DedicatedMemory,
            SharedMemory;
        public uint VendorId;
        public bool IsNvidia => VendorId == 0x10DE;
        public bool IsIntegrated;
    }

    /// What this PC has, from Windows calls that work for any user on Windows 10 and later without WMI (slow, and its
    /// AdapterRAM stops at 4 GB). Used to suggest models; a short run on the PC itself decides (Setup check).
    public sealed class Hardware
    {
        public long Memory,
            FreeMemory;
        public int Cores; // physical
        public bool Avx,
            Avx2;
        public bool Arm64; // the processor, whatever this process runs as
        public bool Vulkan; // a Vulkan loader is installed (comes with graphics drivers)
        public bool OnBattery;
        public List<Gpu> Gpus = new List<Gpu>();
        public Gpu BestGpu => Gpus.OrderByDescending(g => !g.IsIntegrated).ThenByDescending(g => g.DedicatedMemory).FirstOrDefault();

        public static Hardware Detect()
        {
            var h = new Hardware { Cores = PhysicalCores() };
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            if (GlobalMemoryStatusEx(ref m))
            {
                h.Memory = (long)m.ullTotalPhys;
                h.FreeMemory = (long)m.ullAvailPhys;
            }
            h.Avx = IsProcessorFeaturePresent(39);
            h.Avx2 = IsProcessorFeaturePresent(40);
            try
            {
                if (IsWow64Process2(System.Diagnostics.Process.GetCurrentProcess().Handle, out _, out ushort native))
                    h.Arm64 = native == 0xAA64;
            }
            catch (EntryPointNotFoundException) { } // before Windows 10 1709
            h.Vulkan = File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll"));
            if (GetSystemPowerStatus(out var p))
                h.OnBattery = p.ACLineStatus == 0;
            try
            {
                h.Gpus = Dxgi();
            }
            catch (Exception e) when (e is DllNotFoundException || e is COMException || e is InvalidCastException)
            {
                Log.Write("graphics detection: " + e.Message);
            }
            return h;
        }

        public override string ToString() =>
            $"{(Arm64 ? "arm64" : "x64")}, {Cores} cores{(Avx2 ? "" : Avx ? " (no AVX2)" : " (no AVX)")}, {Memory >> 30} GB memory ({FreeMemory >> 30} free), vulkan={Vulkan}, "
            + (
                Gpus.Count == 0
                    ? "no graphics device"
                    : string.Join("; ", Gpus.Select(g => $"{g.Name} {(g.IsIntegrated ? "integrated" : (g.DedicatedMemory >> 20) + " MB")}"))
            );

        static int PhysicalCores()
        {
            try
            {
                uint size = 0;
                GetLogicalProcessorInformation(IntPtr.Zero, ref size);
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (!GetLogicalProcessorInformation(buf, ref size))
                        return Environment.ProcessorCount;
                    int entry = IntPtr.Size == 8 ? 32 : 24,
                        n = 0;
                    for (int o = 0; o + entry <= size; o += entry)
                        if (Marshal.ReadInt32(buf, o + IntPtr.Size) == 0)
                            n++; // RelationProcessorCore
                    return Math.Max(1, n);
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            catch (Exception)
            {
                return Environment.ProcessorCount;
            }
        }

        // ---------------- DXGI ----------------

        static List<Gpu> Dxgi()
        {
            var list = new List<Gpu>();
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            if (CreateDXGIFactory1(ref iid, out IntPtr factory) != 0)
                return list;
            try
            {
                var enumAdapters1 = Method<EnumAdapters1>(factory, 12);
                for (uint i = 0; enumAdapters1(factory, i, out IntPtr adapter) == 0; i++)
                {
                    try
                    {
                        if (Method<GetDesc1>(adapter, 10)(adapter, out var d) != 0)
                            continue;
                        if ((d.Flags & 2) != 0 || d.VendorId == 0x1414)
                            continue; // software renderer
                        long dedicated = (long)(ulong)d.DedicatedVideoMemory;
                        list.Add(
                            new Gpu
                            {
                                Name = d.Description,
                                VendorId = d.VendorId,
                                DedicatedMemory = dedicated,
                                SharedMemory = (long)(ulong)d.SharedSystemMemory,
                                // Intel (except Arc cards) and AMD/Qualcomm graphics inside the processor have a carve-out of at most 2 GB
                                IsIntegrated = d.VendorId != 0x10DE && dedicated < (3L << 30),
                            }
                        );
                    }
                    finally
                    {
                        Marshal.Release(adapter);
                    }
                }
            }
            finally
            {
                Marshal.Release(factory);
            }
            // the same card appears once per display driver path on some laptops
            return list.GroupBy(g => (g.Name, g.DedicatedMemory)).Select(g => g.First()).ToList();
        }

        static T Method<T>(IntPtr com, int slot) =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), slot * IntPtr.Size));

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId,
                DeviceId,
                SubSysId,
                Revision;
            public UIntPtr DedicatedVideoMemory,
                DedicatedSystemMemory,
                SharedSystemMemory;
            public long Luid;
            public uint Flags;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int EnumAdapters1(IntPtr self, uint index, out IntPtr adapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetDesc1(IntPtr self, out DXGI_ADAPTER_DESC1 desc);

        [DllImport("dxgi.dll")]
        static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength,
                dwMemoryLoad;
            public ulong ullTotalPhys,
                ullAvailPhys,
                ullTotalPageFile,
                ullAvailPageFile,
                ullTotalVirtual,
                ullAvailVirtual,
                ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus,
                BatteryFlag,
                BatteryLifePercent,
                SystemStatusFlag;
            public int BatteryLifeTime,
                BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        [DllImport("kernel32.dll")]
        static extern bool IsProcessorFeaturePresent(int feature);

        [DllImport("kernel32.dll")]
        static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);

        [DllImport("kernel32.dll")]
        static extern bool GetLogicalProcessorInformation(IntPtr buffer, ref uint length);

        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
    }
}
