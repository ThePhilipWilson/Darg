namespace Darg.Core.Tests;

public class SyncedFolderTests : IDisposable
{
    readonly string _instance = Path.Combine(Path.GetTempPath(), "darg-synced-" + Guid.NewGuid().ToString("N"), "home");

    public SyncedFolderTests() => Directory.CreateDirectory(_instance);

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_instance)!, true); } catch (IOException) { }
    }

    string Old(string name) => Path.Combine(_instance, name);
    string Synced(string name) => Path.Combine(_instance, "synced", name);

    void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void TheSettingsPathsAreInSynced()
    {
        Assert.Equal(Synced("settings.json"), AppSettings.FilePath(_instance));
        Assert.Equal(Synced("profiles.md"), ModelProfiles.FilePath(_instance));
        Assert.Equal(Synced("flows"), FlowStore.Folder(_instance));
        Assert.Equal(Path.Combine(_instance, "synced"), SyncedFolder.Path(_instance));
    }

    [Fact]
    public void AnOldInstanceFolderIsMovedInAndASecondRunDoesNothing()
    {
        Write(Old("settings.json"), """{ "theme": "girlypop", "optimiseTokens": true }""");
        Write(Old("profiles.md"), "## Only\nModel: sonnet\n");
        Write(Old(Path.Combine("flows", "solo.md")), "# Solo\n\n## Builder\nBuild it.\n");
        Write(Old(Path.Combine("flows", ".starters")), "designer-engineer-qa.md\n");
        Write(Old("instance.json"), "{}");

        var line = SyncedFolder.Migrate(DiskFileStore.Instance, _instance);

        Assert.Equal("Moved settings.json, profiles.md and 2 files in flows/ into synced/.", line);
        Assert.False(File.Exists(Old("settings.json")));
        Assert.False(File.Exists(Old("profiles.md")));
        Assert.False(Directory.Exists(Old("flows")), "the old flows folder goes once empty");
        Assert.True(File.Exists(Old("instance.json")));
        Assert.Equal("girlypop", AppSettings.Load(_instance, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Theme);
        Assert.True(AppSettings.Load(_instance, Darg.Core.Platform.Adapters.DiskFileStore.Instance).OptimiseTokens);
        Assert.Equal("## Only\nModel: sonnet\n", File.ReadAllText(ModelProfiles.FilePath(_instance)));
        Assert.Contains(FlowStore.List(Darg.Core.Platform.Adapters.DiskFileStore.Instance, FlowStore.Folder(_instance)), f => f.Name == "Solo");

        var before = Snapshot();
        Assert.Equal("", SyncedFolder.Migrate(DiskFileStore.Instance, _instance));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void AFileAlreadyInSyncedIsKeptAndTheOldOneGoesBesideItAsMine()
    {
        Write(Synced("settings.json"), """{ "theme": "light" }""");
        Write(Synced(Path.Combine("flows", "solo.md")), "# Solo\n\n## Theirs\nKeep me.\n");
        Write(Synced("profiles.md"), "same\n");
        Write(Old("settings.json"), """{ "theme": "girlypop" }""");
        Write(Old(Path.Combine("flows", "solo.md")), "# Solo\n\n## Mine\nOld one.\n");
        Write(Old("profiles.md"), "same\n");

        var line = SyncedFolder.Migrate(DiskFileStore.Instance, _instance);

        Assert.Equal("light", AppSettings.Load(_instance, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Theme);
        Assert.Equal("""{ "theme": "girlypop" }""", File.ReadAllText(Synced("settings.mine.json")));
        Assert.Contains("## Theirs", File.ReadAllText(Synced(Path.Combine("flows", "solo.md"))));
        Assert.Contains("## Mine", File.ReadAllText(Synced(Path.Combine("flows", "solo.mine.md"))));
        Assert.False(File.Exists(Synced("profiles.mine.md")), "an identical file leaves no copy");
        Assert.False(File.Exists(Old("settings.json")));
        Assert.False(File.Exists(Old("profiles.md")));
        Assert.False(Directory.Exists(Old("flows")));
        Assert.Contains("2 files already there differed", line);
        Assert.Contains(".mine", line);
        Assert.Single(FlowStore.List(Darg.Core.Platform.Adapters.DiskFileStore.Instance, FlowStore.Folder(_instance)), f => f.Name == "Solo");

        Write(Old("settings.json"), """{ "theme": "dark" }""");
        SyncedFolder.Migrate(DiskFileStore.Instance, _instance);
        Assert.Equal("""{ "theme": "girlypop" }""", File.ReadAllText(Synced("settings.mine.json")));
        Assert.Equal("""{ "theme": "dark" }""", File.ReadAllText(Synced("settings.mine.2.json")));

        var before = Snapshot();
        Assert.Equal("", SyncedFolder.Migrate(DiskFileStore.Instance, _instance));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void TheStartersListsAreMergedNotCopiedBeside()
    {
        Write(Synced(Path.Combine("flows", ".starters")), "full-sweep.md\n");
        Write(Old(Path.Combine("flows", ".starters")), "designer-engineer-qa.md\n");

        SyncedFolder.Migrate(DiskFileStore.Instance, _instance);

        Assert.Equal(["designer-engineer-qa.md", "full-sweep.md"], File.ReadAllLines(Synced(Path.Combine("flows", ".starters"))));
        Assert.Empty(Directory.GetFiles(Synced("flows"), "*.mine*"));
    }

    [Fact]
    public void ANewInstanceMovesNothingAndMakesNoFolder()
    {
        Assert.Equal("", SyncedFolder.Migrate(DiskFileStore.Instance, _instance));
        Assert.False(Directory.Exists(SyncedFolder.Path(_instance)));
    }

    [Fact]
    public void TheLineFromTheEarlyRunIsTakenOnce()
    {
        Write(Old("profiles.md"), "x\n");
        SyncedFolder.MigrateEarly(DiskFileStore.Instance, _instance);
        Assert.False(File.Exists(Old("profiles.md")), "the early run moves at once");
        Assert.Equal("Moved profiles.md into synced/.", SyncedFolder.TakeMigrated(DiskFileStore.Instance, _instance));
        Assert.Equal("", SyncedFolder.TakeMigrated(DiskFileStore.Instance, _instance));
    }

    Dictionary<string, string> Snapshot() =>
        Directory.GetFiles(_instance, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);
}
