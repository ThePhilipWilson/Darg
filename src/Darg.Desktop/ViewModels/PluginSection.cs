using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class PluginSection(string project, PluginInfo info, IShellOpen shell, TimeProvider? time = null) : ObservableObject
{
    public PluginInfo Info { get; } = info;
    public string Project { get; } = project;
    public string Name => Info.Name;
    public string Icon => Info.Icon;
    public string Tip => $"{Info.Name}: {Info.Tip}";

    [ObservableProperty] public partial bool Showing { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPage))] public partial Uri? Page { get; set; }
    public bool HasPage => Page is not null;

    public string Address => ArtifactHost.Server?.PluginUrl(Project, Info) ?? "";
    public string Problem => Address.Length == 0
        ? $"{Info.Name} can't be shown: Darg's page server didn't start (another program may hold port {ArtifactServer.PreferredPort})."
        : "";

    partial void OnShowingChanged(bool value)
    {
        if (value && Page is null && Address.Length > 0) Page = new Uri(Address);
    }

    [RelayCommand]
    public void Reload()
    {
        if (Address.Length > 0) Page = new Uri(Address + $"?r={(time ?? TimeProvider.System).GetLocalNow().Ticks}");
    }

    [RelayCommand]
    void OpenInBrowser()
    {
        if (Address.Length == 0) return;
        shell.Open(Address);
    }

    [RelayCommand]
    void OpenFolder()
    {
        shell.Open(Info.Folder);
    }
}
