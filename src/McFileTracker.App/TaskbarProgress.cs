using System.Runtime.InteropServices;

namespace McFileTracker.App;

/// <summary>Progress shown on the app's taskbar button (Windows' ITaskbarList3), so a running task can be followed
/// even with the window minimized. Does nothing when there's no real window (tests) or the call fails.</summary>
static class TaskbarProgress
{
    static ITaskbarList3? _list;
    static bool _failed;

    /// <param name="state">0 none, 1 busy (no amount yet), 2 normal (green), 4 error (red), 8 paused (yellow).</param>
    public static void Set(IntPtr hwnd, int state, int done, int total)
    {
        if (hwnd == IntPtr.Zero || _failed || !OperatingSystem.IsWindows()) return;
        try
        {
            if (_list == null)
            {
                _list = (ITaskbarList3)new TaskbarListClass();
                _list.HrInit();
            }
            _list.SetProgressState(hwnd, state);
            if (state is 2 or 4 or 8) _list.SetProgressValue(hwnd, (ulong)Math.Clamp(done, 0, total), (ulong)total);
        }
        catch { _failed = true; }
    }

    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList3
    {
        // ITaskbarList
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        // ITaskbarList2
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        // ITaskbarList3
        void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        void SetProgressState(IntPtr hwnd, int flags);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
    class TaskbarListClass { }
}
