using System.Runtime.InteropServices;

namespace AFMedia.Services;

/// <summary>
/// 空闲内存管家：窗口不可见或空闲时执行一次完整 GC（含 LOH 压缩）并修剪工作集。
/// WPF 在启动、主题与布局重建期大量分配；此后若无分配压力，Gen2 回收可能长期
/// 不触发，工作集停留在峰值。此管家只在隐藏/空闲时运行，可见期间零打扰；
/// 修剪后的页面留在系统待备列表，按需即回，功能不受影响。
/// Idle memory caretaker: while hidden or idle, runs a full compacting GC and trims
/// the working set. WPF allocates heavily during startup and theme or layout
/// rebuilds; without further allocation pressure Gen2 may never run and the working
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
