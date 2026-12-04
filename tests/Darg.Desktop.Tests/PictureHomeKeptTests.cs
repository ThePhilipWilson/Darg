using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0279: every tool call and result asked for the agent's picture home, which read the instance config's stamp and
/// every repo folder on the UI thread. It is kept per store folder, so a burst of steps shares one lookup.</summary>
public class PictureHomeKeptTests
{
    [AvaloniaFact]
    public void A_tool_step_reuses_the_picture_home_until_the_store_folder_changes()
    {
        using var app = DargApp.Make();
        var a = Directory.CreateTempSubdirectory("wb-home-a-").FullName;
        var b = Directory.CreateTempSubdirectory("wb-home-b-").FullName;
        try
        {
            var agent = new AgentViewModel(new AgentRecord { Id = "p1", Name = "x", Cwd = a }, a);
            var first = agent.PictureHome();
            Assert.NotNull(first);
            Assert.Same(first, agent.PictureHome()); // not made again per step
            agent.StoreFolder = b;
            var moved = agent.PictureHome();
            Assert.NotSame(first, moved);
            Assert.Contains(Path.GetFileName(b), moved!.AgentFolder, StringComparison.OrdinalIgnoreCase);
            Assert.Same(moved, agent.PictureHome());
            agent.PictureHomeKeptMs = 0; // kept for no time: made afresh each ask, as it is once the 30 s have passed
            Assert.NotSame(moved, agent.PictureHome());
        }
        finally { AgentStore.Flush(); Directory.Delete(a, true); Directory.Delete(b, true); }
    }
}
