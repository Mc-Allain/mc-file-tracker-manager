using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace McFileTracker.App;

/// <summary>Small helpers to build UI in code, with the app's classes.</summary>
public static class Ui
{
    /// <summary>Text for a tickbox or radio button label: shown as is (a plain string would lose its "_", which
    /// marks a keyboard shortcut there, so node_modules would show as "nodemodules").</summary>
    public static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    public static TextBlock Text(string text, params string[] classes)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        foreach (var c in classes) t.Classes.Add(c);
        return t;
    }

    public static SelectableTextBlock Mono(string text)
    {
        var t = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        t.Classes.Add("mono");
        return t;
    }

    static Border Box(string cls, string text, IBrush? _ = null)
    {
        var b = new Border { Child = new TextBlock { Text = text } };
        b.Classes.Add(cls);
        return b;
    }
    public static Border Warn(string text) => Box("warnbox", text);
    public static Border Err(string text) => Box("errbox", text);
    public static Border Ok(string text) => Box("okbox", text);

    public static Button Button(string text, string? cls, EventHandler<Avalonia.Interactivity.RoutedEventArgs> click)
    {
        var b = new Button { Content = text };
        if (cls != null) foreach (var c in cls.Split(' ', StringSplitOptions.RemoveEmptyEntries)) b.Classes.Add(c);
        b.Click += click;
        return b;
    }

    public static Border Chip(string text)
    {
        var b = new Border { Child = new TextBlock { Text = text } };
        b.Classes.Add("chip");
        return b;
    }

    /// <summary>A scrollable monospace list, for file lists in dialogs.</summary>
    public static Border List(IEnumerable<string> lines, double maxHeight = 220)
    {
        var text = string.Join("\n", lines);
        return new Border
        {
            Background = Brush("Panel2"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            Child = new ScrollViewer { MaxHeight = maxHeight, Content = Mono(text), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
    }

    /// <summary>A palette brush for the current theme (safe before the control is on screen).</summary>
    public static IBrush Brush(string key) =>
        Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;

    /// <summary>"1 file", "3 files".</summary>
    public static string N(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";

    public static string? LocalPath(IStorageItem? item) => item?.TryGetLocalPath();
}

/// <summary>A modal dialog: a body and a row of buttons. Esc presses the cancel button; Enter the default one.</summary>
public class DialogWindow : Window
{
    public StackPanel Body { get; } = new() { Spacing = 10 };
    readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
    readonly Grid _footer = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

    public DialogWindow(string title, double width = 480)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://MCFileTracker/Assets/icon.png")));
        var heading = Ui.Text(title, "h");
        heading.FontSize = 16;
        Body.Children.Add(heading);
        Grid.SetColumn(_buttons, 1);
        _footer.Children.Add(_buttons);
        var dock = new DockPanel();
        var footerBorder = new Border { Padding = new Thickness(18, 10, 18, 16), Child = _footer };
        DockPanel.SetDock(footerBorder, Dock.Bottom);
        dock.Children.Add(footerBorder);
        _scroller = new ScrollViewer { MaxHeight = 640, Content = new Border { Padding = new Thickness(18, 16, 18, 4), Child = Body } };
        dock.Children.Add(_scroller);
        Content = dock;
        Opened += (_, _) =>
        {
            // as tall as the screen it's on allows (minus the title bar, the buttons and a margin), not a fixed 640
            var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
            if (screen != null)
            {
                var free = screen.WorkingArea.Height / screen.Scaling;
                _scroller.MaxHeight = Math.Max(320, free - 160);
                MaxHeight = free - 20;
            }
            Open.Add(this);
        };
        Closed += (_, _) => Open.Remove(this);
    }

    /// <summary>Dialogs currently open (newest last). Used by the UI tests to find and answer them.</summary>
    public static List<DialogWindow> Open { get; } = new();

    readonly ScrollViewer _scroller;

    /// <summary>Scrolls a control that just appeared into view (after the dialog has laid it out).</summary>
    public void ShowInView(Control c) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => c.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);

    /// <summary>A control on the left of the footer (e.g. a "do this for the rest" checkbox).</summary>
    public void SetFooterLeft(Control c) { Grid.SetColumn(c, 0); c.VerticalAlignment = VerticalAlignment.Center; _footer.Children.Add(c); }

    public Button AddButton(string text, string? cls, Action click, bool isDefault = false, bool isCancel = false)
    {
        var b = Ui.Button(text, cls, (_, _) => click());
        b.IsDefault = isDefault;
        b.IsCancel = isCancel;
        _buttons.Children.Add(b);
        return b;
    }
}

public static class Dialogs
{
    public static async Task Message(Window owner, string title, string text, bool error = false, IEnumerable<string>? list = null)
    {
        var d = new DialogWindow(title, 500);
        d.Body.Children.Add(error ? Ui.Err(text) : Ui.Text(text));
        if (list != null) d.Body.Children.Add(Ui.List(list));
        d.AddButton("OK", "accent", () => d.Close(), isDefault: true, isCancel: true);
        await d.ShowDialog(owner);
    }

    public static async Task<bool> Confirm(Window owner, string title, string text, string okText = "OK", bool danger = false, string cancelText = "Cancel", IEnumerable<string>? list = null, Control? extra = null)
    {
        var d = new DialogWindow(title, 520);
        d.Body.Children.Add(danger ? Ui.Err(text) : Ui.Text(text));
        if (extra != null) d.Body.Children.Add(extra);
        if (list != null) d.Body.Children.Add(Ui.List(list));
        bool ok = false;
        d.AddButton(cancelText, "ghost", () => d.Close(), isDefault: danger, isCancel: true);
        d.AddButton(okText, danger ? "dangersolid" : "accent", () => { ok = true; d.Close(); }, isDefault: !danger);
        await d.ShowDialog(owner);
        return ok;
    }

    public static async Task<string?> Prompt(Window owner, string title, string label, string initial, Func<string, string?>? validate = null)
    {
        var d = new DialogWindow(title, 460);
        d.Body.Children.Add(Ui.Text(label, "muted"));
        var box = new TextBox { Text = initial };
        d.Body.Children.Add(box);
        var err = Ui.Err("");
        err.IsVisible = false;
        d.Body.Children.Add(err);
        string? result = null;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("OK", "accent", () =>
        {
            var v = (box.Text ?? "").Trim();
            var e = v.Length == 0 ? "Enter a value." : validate?.Invoke(v);
            if (e != null) { ((TextBlock)err.Child!).Text = e; err.IsVisible = true; return; }
            result = v;
            d.Close();
        }, isDefault: true);
        d.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await d.ShowDialog(owner);
        return result;
    }

    public static async Task<string?> PickFolder(Window owner, string title, string? start = null)
    {
        var opts = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (!string.IsNullOrEmpty(start) && Directory.Exists(start))
            opts.SuggestedStartLocation = await owner.StorageProvider.TryGetFolderFromPathAsync(start);
        var res = await owner.StorageProvider.OpenFolderPickerAsync(opts);
        return res.Count > 0 ? Ui.LocalPath(res[0]) : null;
    }

    public static async Task<string?> PickFile(Window owner, string title, string? start = null)
    {
        var opts = new FilePickerOpenOptions { Title = title, AllowMultiple = false };
        if (!string.IsNullOrEmpty(start) && Directory.Exists(start))
            opts.SuggestedStartLocation = await owner.StorageProvider.TryGetFolderFromPathAsync(start);
        var res = await owner.StorageProvider.OpenFilePickerAsync(opts);
        return res.Count > 0 ? Ui.LocalPath(res[0]) : null;
    }
}
