using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using McFileTracker.Core;

namespace McFileTracker.App;

public partial class App : Application
{
    public static App Instance => (App)Current!;
    public DataStore Store { get; private set; } = null!;
    public Notifier Notifier { get; } = new();
    /// <summary>Keeps each target's settings and history copied onto the target itself.</summary>
    public DriveSync Sync { get; private set; } = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Store = new DataStore();
        ColumnSet.Settings = Store.Settings; // table column widths are remembered there
        ColumnSet.Save = Store.SaveSettings;
        Sync = new DriveSync(Store, () => MainWindow.Current?.Volumes ?? VolumeInfo.All());
        Task.Run(() => ReadOnlyCopy.CleanUp(TimeSpan.FromDays(1))); // read-only copies of opened backup files
        ApplyTheme(Store.Settings.Theme);
        // an error in a UI callback is logged and shown, instead of closing the app in the middle of a copy
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Program.LogError("UI", e.Exception);
            e.Handled = true;
            MainWindow.Current?.ShowToast("Something went wrong: " + e.Exception.Message, error: true);
        };
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
            Sync.Schedule(allHistory: true); // bring the copies on connected drives up to date
            desktop.Exit += (_, _) => Notifier.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }

    public void ApplyTheme(string theme) =>
        RequestedThemeVariant = theme switch { "Light" => ThemeVariant.Light, "Dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };
}
