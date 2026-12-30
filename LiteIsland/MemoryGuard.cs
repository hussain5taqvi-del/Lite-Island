using System;
using System.Runtime;
using System.Runtime.InteropServices;

namespace LiteIsland;

/// <summary>
/// RAM target for the island process (default 30 MB at rest): the island gives its memory back to Windows a few seconds after it
/// has been closed, and Windows trims it when the PC is short of RAM. There is no hard wall while the island moves (it caused lag). Heavy work (ffmpeg, yt-dlp, OCR, background removal)
/// always runs in separate short-lived processes, so it never counts against this limit.
/// </summary>
internal static class MemoryGuard
{
    public static int LimitMb { get; private set; } = 30;

    /// <summary>
    /// The island itself: a SOFT limit. Windows only trims toward it when the PC is short of RAM, and the island gives memory back
    /// by itself after it has rested (see TrimMemory). A hard wall made Windows push the animation's own memory out and in again
    /// on every move, which showed as lag on slower PCs, so there is none for the island.
    /// </summary>
    public static void Apply(int limitMb)
    {
        LimitMb = Math.Clamp(limitMb, 20, 400);
        try
        {
            ulong max = (ulong)LimitMb * 1024UL * 1024UL;
            // 0x2 = QUOTA_LIMITS_HARDWS_MIN_DISABLE, 0x8 = QUOTA_LIMITS_HARDWS_MAX_DISABLE (the maximum is only a hint)
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), new UIntPtr(256UL * 1024UL), new UIntPtr(max), 0x2 | 0x8);
        }
        catch { }
    }

    /// <summary>Helper processes without a window of their own (wallpaper): a hard ceiling is fine there.</summary>
    private static void Hard(int limitMb)
    {
        try
        {
            ulong max = (ulong)Math.Clamp(limitMb, 20, 400) * 1024UL * 1024UL;
            // 0x2 = QUOTA_LIMITS_HARDWS_MIN_DISABLE, 0x4 = QUOTA_LIMITS_HARDWS_MAX_ENABLE (hard maximum)
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), new UIntPtr(256UL * 1024UL), new UIntPtr(max), 0x2 | 0x4);
        }
        catch { }
    }

    /// <summary>Nothing to do any more: the island has no hard cap that would need headroom while it moves.</summary>
    public static void Burst() { }

    private static System.Threading.Timer? _lean;

    /// <summary>
    /// For the helper processes: keeps the resident memory (what Task Manager shows) small. Trims right away and then every
    /// few seconds; pages that are needed again come back by themselves. hardMaxMb > 0 also sets a hard ceiling.
    /// </summary>
    public static void Lean(int hardMaxMb, int everySec)
    {
        try { if (hardMaxMb > 0) Hard(hardMaxMb); } catch { }
        Trim();
        _lean = new System.Threading.Timer(_ => Trim(), null, everySec * 1000, everySec * 1000);
    }

    /// <summary>Collects garbage and gives the memory back to Windows.</summary>
    public static void Trim()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
            EmptyWorkingSet(GetCurrentProcess());
        }
        catch
        {
        }
    }

    public static double WorkingSetMb()
    {
        try { return Environment.WorkingSet / 1048576.0; }
        catch { return 0; }
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(IntPtr process, UIntPtr min, UIntPtr max, uint flags);

    [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr process);
}
