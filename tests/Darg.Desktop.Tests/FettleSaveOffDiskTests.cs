using System.Collections.Concurrent;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0361: every save of a Fettle chat asked <c>MascotViewModel.StoreOf</c> where it lives, which went through
/// <see cref="AgentStore.ChatsFolder"/> and <see cref="ProjectData.Root"/> (instance.json's stamp, each repo's folder, the
/// .darg folder) on the UI thread. Each project's folder is now kept per project list, so a save reads nothing.</summary>
public class FettleSaveOffDiskTests
{
    [AvaloniaFact]
    public async Task A_chats_save_works_out_its_folder_without_the_disk_and_still_moves_when_it_joins_a_project()
    {
        using var app = DargApp.Make();
        var loose = AgentStore.ChatsFolder(null, app.Home, app.UserHomeFolder);
        AgentStore.Save(loose, new AgentRecord { Id = "drifter", Name = "A drifting chat", Cwd = app.Home, Created = DateTime.Now, Updated = DateTime.Now,
            Items = [new ItemRecord { Kind = "user", Text = "hello" }] });
        await app.Start();
        var fettle = app.Main.Mascot;
        fettle.SelectedChat = fettle.Chats.Single(c => c.Id == "drifter");
        var chat = fettle.Agent!;
        Assert.Equal("drifter", chat.Id);
        Assert.Null(chat.Project);

        var key = Path.GetFullPath(app.Home).TrimEnd('\\', '/');
        var reads = new ConcurrentQueue<(string What, bool OnUi)>();
        void Seen(string what, string folder)
        {
            if (string.Equals(Path.GetFullPath(folder).TrimEnd('\\', '/'), key, StringComparison.OrdinalIgnoreCase))
                reads.Enqueue((what, Dispatcher.UIThread.CheckAccess()));
        }
        FileReads.Reading += Seen;
        try
        {
            chat.Save(); // of no project: stays in the instance's folder
            chat.Project = "proj";
            chat.Save(); // joins the project: moves to its .darg/chats
            chat.Save();
        }
        finally { FileReads.Reading -= Seen; }
        Assert.DoesNotContain(reads, r => r.What == "project root" && r.OnUi);

        AgentStore.Flush();
        var home = AgentStore.ChatsFolder("proj", app.Home, app.UserHomeFolder);
        Assert.Equal(Path.GetFullPath(home).TrimEnd('\\', '/'), Path.GetFullPath(chat.StoreFolder!).TrimEnd('\\', '/'));
        Assert.True(File.Exists(AgentStore.PathOf(home, "drifter")), "saved in the project's .darg/chats");
        Assert.False(Directory.Exists(AgentStore.AgentFolder(loose, "drifter")), "and no longer in the instance's");
        Assert.Equal("", app.Crashes());
    }
}
