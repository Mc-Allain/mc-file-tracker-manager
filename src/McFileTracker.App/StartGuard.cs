using System.Runtime.InteropServices;
using System.Text;

namespace McFileTracker.App;

/// <summary>Checks before the app starts: it must not run inside another app's container (Windows would put its
/// settings in that app's private copy of AppData), and only one copy may run at a time (two copies would each save
/// their own, older, settings over the other's).</summary>
static class StartGuard
{
    const string MutexName = @"Local\MCFileTracker.SingleInstance.6c1f4a2e";
    const string WindowTitle = "MC File Tracker Manager";
    static Mutex? _mutex;

    /// <summary>True when the app may start. Otherwise it has told the user why (or brought the open copy forward).</summary>
    public static bool MayStart()
    {
        if ((PackageName() ?? RedirectedAppData()) is string pkg)
        {
            Box("MC File Tracker Manager can't start here",
                "It was started from inside another app (" + pkg + ").\n\n"
                + "Windows gives that app its own private copy of AppData, so your targets and settings wouldn't be found, "
                + "and anything saved would go into that hidden copy instead of your real settings.\n\n"
                + "Start MC File Tracker Manager from your own terminal (dotnet run --project src\\McFileTracker.App) "
                + "or from MCFileTracker.exe.", error: true);
            return false;
        }
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool first);
        if (first) return true;
        _mutex.Dispose();
        _mutex = null;
        if (!BringOpenCopyForward())
            Box("MC File Tracker Manager is already open",
                "Only one copy of the app can run at a time, so your settings are never saved over by another copy.\n\n"
                + "Switch to the open window (it may still be starting).", error: false);
        return false;
    }

    /// <summary>Keeps the single-copy lock until the app exits.</summary>
    public static void Release()
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _mutex = null;
    }

    /// <summary>The package this process runs in (e.g. when started from a terminal inside a packaged app), or null.</summary>
    static string? PackageName()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            uint len = 0;
            int rc = GetCurrentPackageFullName(ref len, null);
            if (rc == AppModelErrorNoPackage) return null;
            if (rc != ErrorInsufficientBuffer && rc != 0) return null;
            var sb = new StringBuilder((int)len + 1);
            rc = GetCurrentPackageFullName(ref len, sb);
            return rc == 0 ? sb.ToString() : "a packaged app";
        }
        catch (EntryPointNotFoundException) { return null; } // older Windows: no packages
        catch { return null; }
    }

    /// <summary>Processes started from inside a packaged app (e.g. its terminal) may have no package identity of their
    /// own but still get their AppData writes redirected into that app's private copy. A tiny probe file shows it:
    /// returns the package's folder name when it lands there, otherwise null. The probe is deleted right away.</summary>
    static string? RedirectedAppData()
    {
        if (!OperatingSystem.IsWindows()) return null;
        string? probe = null;
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            if (!Directory.Exists(packages)) return null;
            var name = $"mcfiletracker-probe-{Guid.NewGuid():N}.tmp";
            probe = Path.Combine(appData, name);
            File.WriteAllText(probe, "probe");
            foreach (var pkg in Directory.EnumerateDirectories(packages))
                if (File.Exists(Path.Combine(pkg, "LocalCache", "Roaming", name)))
                    return Path.GetFileName(pkg);
            return null;
        }
        catch { return null; }
        finally { try { if (probe != null) File.Delete(probe); } catch { } }
    }

    static bool BringOpenCopyForward()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var h = FindWindowW(null, WindowTitle);
            if (h == IntPtr.Zero) return false;
            if (IsIconic(h)) ShowWindow(h, SwRestore);
            SetForegroundWindow(h);
            return true;
        }
        catch { return false; }
    }

    static void Box(string title, string text, bool error)
    {
        try { MessageBoxW(IntPtr.Zero, text, title, (error ? MbIconError : MbIconInformation) | MbTopMost); }
        catch { Console.Error.WriteLine(title + ": " + text); }
    }

    const int AppModelErrorNoPackage = 15700;
    const int ErrorInsufficientBuffer = 122;
    const int SwRestore = 9;
    const uint MbIconError = 0x10, MbIconInformation = 0x40, MbTopMost = 0x40000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, StringBuilder? packageFullName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowW(string? className, string windowName);
    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
