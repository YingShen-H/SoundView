using System.Runtime.InteropServices;

namespace SoundView.App.Services;

/// <summary>
/// 空闲内存管家：窗口隐藏或空闲时执行一次完整 GC（含 LOH 压缩）并修剪工作集。
/// 应用常驻托盘，启动与每次刷新都会产生分配；若无后续分配压力，Gen2 回收可能
/// 长期不触发，工作集停留在峰值。此管家只在隐藏/空闲时运行，可见期间零打扰；
/// 修剪后的页面留在系统待备列表，按需即回，功能不受影响。
/// Idle memory caretaker: while hidden to tray or idle, runs a full compacting GC
/// and trims the working set. The app lives in the tray and allocates on every
/// refresh; without further allocation pressure Gen2 may never run and the working
/// set stays at its peak. Runs only while hidden or idle, so visible frames are
/// untouched; trimmed pages stay in the OS standby list and return on demand.
/// </summary>
internal static class MemoryCaretaker
{
    private static readonly object SyncRoot = new();
    private static bool _running;

    public static void CollectAndTrim()
    {
        lock (SyncRoot)
        {
            if (_running)
            {
                return;
            }

            _running = true;
        }

        try
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            _ = SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }
        catch
        {
            // 内存修剪失败不能影响功能。 / Memory trimming must never break functionality.
        }
        finally
        {
            lock (SyncRoot)
            {
                _running = false;
            }
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);
}
