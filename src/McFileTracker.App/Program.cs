using Avalonia;

namespace McFileTracker.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogError("Unhandled (the app stops)", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { LogError("Background task", e.Exception); e.SetObserved(); };
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static string ErrorLogPath => Path.Combine(
        Environment.GetEnvironmentVariable("MCFT_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MCFileTracker"),
        "errors.log");

    public static void LogError(string where, Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ErrorLogPath)!);
            var fi = new FileInfo(ErrorLogPath);
            if (fi.Exists && fi.Length > 400_000)
            {
                var keep = File.ReadAllText(ErrorLogPath);
                File.WriteAllText(ErrorLogPath, keep[^200_000..]);
            }
            File.AppendAllText(ErrorLogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}: {ex}\n\n");
        }
        catch { /* logging must never cause a crash itself */ }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
