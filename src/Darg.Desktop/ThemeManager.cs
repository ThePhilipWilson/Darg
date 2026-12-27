using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Darg.Core;

namespace Darg.Desktop;

public static class ThemeManager
{
    public static Theme Current { get; private set; } = Themes.Dark;

    public static event Action? Changed;

    public static void ApplySaved(string instanceFolder, Darg.Core.Platform.IFileStore files) => Apply(Themes.Get(AppSettings.Load(instanceFolder, files).Theme));

    public static void Apply(Theme theme)
    {
        if (Application.Current is not { } app) return;
        foreach (var (key, hex) in theme.Colours)
            app.Resources[key] = new SolidColorBrush(Color.Parse(hex));

        var variant = theme.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;
        if (app.Styles.OfType<FluentTheme>().FirstOrDefault() is { } fluent
            && (theme.FluentAccent is not null || fluent.Palettes.ContainsKey(variant)))
        {
            if (!fluent.Palettes.TryGetValue(variant, out var palette)) fluent.Palettes[variant] = palette = new ColorPaletteResources();
            palette.Accent = theme.FluentAccent is { } hex ? Color.Parse(hex) : default;
        }
        app.RequestedThemeVariant = variant;
        Current = theme;
        Changed?.Invoke();
    }

    public static IBrush Brush(string key) =>
        Application.Current?.Resources.TryGetResource(key, null, out var v) == true && v is IBrush b ? b : Brushes.Magenta;
}
