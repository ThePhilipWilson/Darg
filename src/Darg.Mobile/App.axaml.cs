using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Darg.Core;
using Darg.Mobile.ViewModels;
using Darg.Mobile.Views;

namespace Darg.Mobile;

public partial class App : Application
{
    public static string? ConnectionFile { get; set; }

    public static Func<Task<string?>>? Scanner { get; set; }

    public static IEnvironment Env { get; set; } = new SystemEnvironment();

    public static string DeviceName { get; set; } = Env.MachineName;

    public static ShellViewModel? Shell { get; private set; }

    static string? _pendingLink;

    public static void OpenLink(string link)
    {
        if (Shell is { } shell) _ = shell.PairWith(link);
        else _pendingLink = link;
    }

    static ShellViewModel NewShell()
    {
        var shell = Shell = new ShellViewModel(Store());
        if (_pendingLink is { } link) { _pendingLink = null; _ = shell.PairWith(link); }
        return shell;
    }

    static ConnectionStore Store() => ConnectionFile is { } f ? new ConnectionStore(f, Darg.Core.Platform.Adapters.DiskFileStore.Instance) : ConnectionStore.Default(Env, Darg.Core.Platform.Adapters.DiskFileStore.Instance);

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ApplyTheme(this, PhoneData.Beside(Store()).LoadTheme());
    }

    public static void ApplyTheme(Application app, Theme theme)
    {
        foreach (var (key, hex) in theme.Colours) app.Resources[key] = new SolidColorBrush(Color.Parse(hex));
        app.RequestedThemeVariant = theme.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IActivityApplicationLifetime activity)
            activity.MainViewFactory = () => new ShellView { DataContext = NewShell() };
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new ShellView { DataContext = NewShell() };
        base.OnFrameworkInitializationCompleted();
    }
}
