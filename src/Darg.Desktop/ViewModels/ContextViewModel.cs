using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class ContextViewModel(ProjectConfig project, IShellOpen shell, IFileStore fileStore, DesktopSeams services) : ObservableObject
{
    internal DesktopSeams Services { get; } = services;
    public ObservableCollection<ContextItem> Items { get; } = [];
    [ObservableProperty] public partial ContextItem? Selected { get; set; }
    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial bool CanOpen { get; set; }
    public ObservableCollection<McpTick> Servers { get; } = [];
    [ObservableProperty] public partial string ServersNote { get; set; } = "";

    public void Reload()
    {
        var keep = Selected;
        var items = ContextFiles.List(project, fileStore, userHome: Services.Home, instanceFolder: Services.InstanceFolder, mcpSources: McpServers.Sources.Here(Services.Environment, Services.Files, Services.Clock));
        Items.Clear();
        foreach (var i in items) Items.Add(i);
        Selected = Items.FirstOrDefault(i => keep is not null && i.Path == keep.Path && i.Name == keep.Name) ?? Items.FirstOrDefault();
        var n = Items.Count(i => i.Group == ContextFiles.InstructionsGroup);
        var m = Items.Count(i => i.Group == ContextFiles.MemoryGroup);
        Status = $"{n} instruction file{(n == 1 ? "" : "s")}, {m} memory file{(m == 1 ? "" : "s")} for {project.WorkingFolder(home: Services.Home, files: Services.Files)}";
        ReloadServers();
    }

    void ReloadServers()
    {
        List<McpServers.Row> rows;
        try { rows = McpServers.Rows(project, McpServers.Sources.Here(Services.Environment, Services.Files, Services.Clock)); }
        catch (Exception e) { rows = []; ServersNote = $"Couldn't read the MCP servers: {e.Message}"; }
        Servers.Clear();
        foreach (var r in rows) Servers.Add(new McpTick(this, r));
        Count();
    }

    void Count()
    {
        var on = Servers.Count(s => s.On);
        ServersNote = Servers.Count == 0 ? "None set up here. Agents start with no MCP servers."
            : on == 0 ? "None ticked: agents start with no MCP servers."
            : $"{on} of {Servers.Count} ticked: new agents start with {(on == 1 ? "that one" : "those")} only.";
    }

    internal void Ticked(McpTick tick)
    {
        McpServers.Tick(project, tick.Server, tick.On);
        try
        {
            var config = InstanceConfig.Load(Services.InstanceFolder, Services.Files);
            if (config.Projects.FirstOrDefault(p => string.Equals(p.Id, project.Id, StringComparison.OrdinalIgnoreCase)) is { } saved)
            {
                saved.Mcp = project.Mcp;
                config.Save(Services.InstanceFolder, Services.Files);
            }
            Count();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ServersNote = $"Couldn't save the pick: {e.Message}";
        }
        if (tick.Kept && !tick.On) Servers.Remove(tick);
    }

    partial void OnSelectedChanged(ContextItem? value)
    {
        Text = value is null ? "" : ContextFiles.Read(value, fileStore);
        CanOpen = value is { Path.Length: > 0 };
    }

    [RelayCommand]
    void Open()
    {
        if (Selected is not { Path.Length: > 0 } s) return;
        if (!shell.Open(s.Path)) Status = $"Can't open {s.Path}";
    }
}

public partial class McpTick : ObservableObject
{
    readonly ContextViewModel _owner;
    readonly bool _loading;
    public McpServer Server { get; }
    public bool Kept { get; }
    public string Name => Server.Name;
    public string Source => Server.Source + (Server.DefaultOn && Server.Why is { } why ? $" · on by default: {why}" : "");
    public string Tip => Server.Runs.Length > 0 ? $"{Server.Name}: {Server.Runs}" : Server.Name;
    [ObservableProperty] public partial bool On { get; set; }

    public McpTick(ContextViewModel owner, McpServers.Row row)
    {
        _owner = owner;
        Server = row.Server;
        Kept = row.Kept;
        _loading = true;
        On = row.On;
        _loading = false;
    }

    partial void OnOnChanged(bool value)
    {
        if (!_loading) _owner.Ticked(this);
    }
}
