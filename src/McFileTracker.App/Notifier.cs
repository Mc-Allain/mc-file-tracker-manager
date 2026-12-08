using System.Windows.Forms;

namespace McFileTracker.App;

/// <summary>Windows notifications (shown as toasts on Windows 10/11). The tray icon only exists while a notification shows.</summary>
public sealed class Notifier : IDisposable
{
    NotifyIcon? _icon;
    System.Threading.Timer? _hide;

    public void Show(string title, string text, bool error = false)
    {
        if (!App.Instance.Store.Settings.Notifications) return;
        try
        {
            if (_icon == null)
            {
                using var s = Avalonia.Platform.AssetLoader.Open(new Uri("avares://MCFileTracker/Assets/icon.ico"));
                _icon = new NotifyIcon { Icon = new System.Drawing.Icon(s), Text = "MC File Tracker Manager" };
                _icon.BalloonTipClicked += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => MainWindow.Current?.BringToFront());
            }
            _icon.Visible = true;
            _icon.ShowBalloonTip(6000, title, text.Length > 250 ? text[..250] + "…" : text, error ? ToolTipIcon.Warning : ToolTipIcon.Info);
            _hide?.Dispose();
            _hide = new System.Threading.Timer(_ => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_icon != null) _icon.Visible = false; }), null, 15000, Timeout.Infinite);
        }
        catch (Exception ex) { Program.LogError("Notification", ex); }
    }

    public void Dispose()
    {
        _hide?.Dispose();
        if (_icon != null) { _icon.Visible = false; _icon.Dispose(); _icon = null; }
    }
}
