using System.Runtime.InteropServices;

namespace AMCL.Core;

/// <summary>
/// 内存分配策略（单点定义，设置页、实例启动共用）。
/// <para>哥哥 2026-12-13：实例默认跟随全局，全局默认按「系统内存 + 当前空闲」动态算。
/// 「不是说会自动调整吗？我这么宽裕的内存要限到这么小吗」——原策略「总内存/4、上限 8192」
/// 且实例里写死 2048，自动形同虚设。</para>
/// <para>现策略：上限 = 总内存/2（最多 16 GB）；再按当前空闲收紧 = 空闲 - 2 GB 保留；
/// 两者取小，下限 2 GB。内存吃紧时不会硬抢，玩完退出后下次自动回升。</para>
/// </summary>
public static class MemoryPlan
{
    [DllImport("kernel32.dll")]
    private static extern bool GetPhysicallyInstalledSystemMemory(out long totalKb);

    /// <summary>系统物理内存（MB）；读不到返回 8192 这个保守值。</summary>
    public static int TotalMb()
    {
        try
        {
            if (GetPhysicallyInstalledSystemMemory(out var kb) && kb > 0)
                return (int)Math.Min(kb / 1024, 1 << 20);
        }
        catch
        {
            // 忽略，走保守值
        }
        return 8192;
    }

    /// <summary>当前可用物理内存（MB）；读不到返回总内存的一半。</summary>
    public static int AvailableMb()
    {
        try
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref status) && status.ullAvailPhys > 0)
                return (int)Math.Min(status.ullAvailPhys / 1024 / 1024, 1 << 20);
        }
        catch
        {
            // 忽略
        }
        return TotalMb() / 2;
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
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    /// <summary>
    /// 自动内存值（MB）：总内存/2（最多 16 GB）与「当前空闲 - 2 GB 保留」取小，下限 2 GB。
    /// 这样内存宽裕时给足，开着一堆程序时自动收敛，不会把系统压到换页。
    /// </summary>
    public static int AutoMb()
    {
        var ram = TotalMb();
        var byTotal = Math.Min(ram / 2, 16384);
        var byFree = Math.Max(AvailableMb() - 2048, 2048);
        return Math.Clamp(Math.Min(byTotal, byFree), 2048, 16384);
    }
}
