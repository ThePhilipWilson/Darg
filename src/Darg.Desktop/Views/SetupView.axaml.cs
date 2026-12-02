using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

public partial class SetupView : UserControl
{
    public SetupView()
    {
        InitializeComponent();
        AddFolder.Click += async (_, _) =>
        {
            if (DataContext is not SetupViewModel setup || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Pick the project's root folder", AllowMultiple = false });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { } path) setup.AddFolder(path);
        };
        // where Clone (PRO-0008) asks for a folder, starting beside the project's first repo
        DataContextChanged += (_, _) => { if (DataContext is SetupViewModel setup) setup.PickFolder ??= Pick; };
    }

    async Task<string?> Pick(string title, string? start)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (start is not null && Directory.Exists(start)) options.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(start);
        var picked = await storage.OpenFolderPickerAsync(options);
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }
}
