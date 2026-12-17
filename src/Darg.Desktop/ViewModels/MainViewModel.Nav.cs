using System.ComponentModel;
using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MainViewModel
{
    readonly NavHistory _nav = new();
    bool _navPending;

    public LastOpenSaver? LastOpen { get; private set; }

    void OpenWhereLast()
    {
        var last = LastProject.Newest(Services.Files, Services.InstanceFolder);
        var project = LastProject.Find(Projects, p => p.Config.Id, last?.Project);
        if (project is null) { last = null; project = Projects.FirstOrDefault(); }
        var section = last?.Section is { } s && Enum.TryParse<Section>(s, out var parsed) && Enum.IsDefined(parsed) && project?.Has(parsed) == true ? parsed : Section.Home;
        if (project is not null) project.Section = section;
        Selected = project;
        LastOpen?.Dispose();
        LastOpen = new LastOpenSaver(Services.Files, Services.Clock, project is null ? null : new LastOpen(project.Config.Id, section.ToString(), null, Services.Clock.GetUtcNow().UtcDateTime), Services.InstanceFolder, Services.Machine.Name);
    }

    void NoteLastOpen()
    {
        if (Selected is { } p) LastOpen?.Note(p.Config.Id, p.Section.ToString());
    }

    void WatchNav(ProjectViewModel p)
    {
        p.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ProjectViewModel.Section)) return;
            NavMoved();
            if (p == Selected) NoteLastOpen();
        };
        void On(INotifyPropertyChanged? vm, string property)
        {
            if (vm is not null) vm.PropertyChanged += (_, e) => { if (e.PropertyName == property) NavMoved(); };
        }
        On(p.Docs, nameof(DocsViewModel.Selected));
        On(p.Agents, nameof(AgentsViewModel.Selected));
        On(p.Artifacts, nameof(ArtifactsViewModel.Selected));
        On(p.Code, nameof(CodeViewModel.Current));
        On(p.Design, nameof(DesignViewModel.Page));
    }

    void NavMoved()
    {
        if (_navPending) return;
        _navPending = true;
        Ui.Post(() =>
        {
            _navPending = false;
            if (Here() is { } place) _nav.Visit(place);
        });
    }

    NavPlace? Here()
    {
        if (Selected is not { } p) return null;
        var item = p.Section switch
        {
            Section.Docs => p.Docs?.Selected?.Path,
            Section.Agents => p.Agents?.Selected?.Id,
            Section.Artifacts => p.Artifacts?.Selected?.Artifact.Path,
            Section.Code => p.Code?.Current?.FullPath,
            Section.Design => p.Design?.Page?.File,
            _ => null,
        };
        return new NavPlace(p.Config.Id, p.Section.ToString(), item);
    }

    public void GoBack() => Walk(back: true);
    public void GoForward() => Walk(back: false);

    void Walk(bool back)
    {
        if (Setup is not null || ToolsPage is not null) return;
        while ((back ? _nav.Back() : _nav.Forward()) is { } place)
            if (Go(place)) return;
    }

    bool Go(NavPlace place)
    {
        var p = Projects.FirstOrDefault(x => string.Equals(x.Config.Id, place.Project, StringComparison.OrdinalIgnoreCase));
        if (p is null || !Enum.TryParse<Section>(place.Section, out var section) || !p.Has(section)) return false;
        Selected = p;
        p.Section = section;
        if (place.Item is { } item)
            switch (section)
            {
                case Section.Docs: p.Docs!.Show(item); break;
                case Section.Agents when p.Agents!.Find(item) is { } a: p.Agents.Selected = a; break;
                case Section.Artifacts: _ = p.Artifacts!.Show(item); break;
                case Section.Code when p.Code!.Tabs.FirstOrDefault(f => string.Equals(f.FullPath, item, StringComparison.OrdinalIgnoreCase)) is { } f:
                    p.Code.Current = f; break;
                case Section.Design: p.Design!.ShowFile(item); break;
            }
        if (Here() is { } landed) _nav.Landed(landed);
        return true;
    }
}
