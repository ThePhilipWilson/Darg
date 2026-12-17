using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class AgentBoardTabsTests
{
    static string Listed(DargApp app) => string.Join(",", app.Agents.Listed.Select(a => a.CardId).Order());
    static string Lit(DargApp app) => string.Join(",", app.Agents.Tabs.Where(t => t.IsShown).Select(t => t.Name));
    static void Click(DargApp app, string name, bool ctrl = false)
    {
        app.Agents.TabCtrl = ctrl;
        app.Agents.Tabs.Single(t => t.Name == name).PickCommand.Execute(null);
    }

    [AvaloniaFact]
    public async Task Tabs_filter_the_agents_by_their_cards_board_plain_click_one_ctrl_click_several()
    {
        Environment.SetEnvironmentVariable("FAKE_SECONDS", "30");
        try
        {
            using var app = DargApp.Make();
            BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
            BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Site", DargApp.Columns, "S");
            var main = app.Card("on main", "In Progress");
            var android = BoardStore.Create(DiskFileStore.Instance, Path.Combine(app.Boards, "Android"), "on android", "");
            var site = BoardStore.Create(DiskFileStore.Instance, Path.Combine(app.Boards, "Site"), "on site", "");
            await app.Start();
            await app.Api("show", new { project = "proj", section = "Agents" });
            foreach (var c in new[] { main.Id, android.Id, site.Id }) await app.Api("work-on", new { project = "proj", card = c });
            await DargApp.Settle(300);
            app.Agents.NewPrompt = "a chat with no card";
            app.Agents.StartAgentCommand.Execute(null);
            await DargApp.Settle(300);
            Assert.Equal(4, app.Agents.Listed.Count);

            Assert.Equal(["All", "Android", "Main", "Site"], app.Agents.Tabs.Select(t => t.Name));
            Assert.Equal("All", Lit(app));

            Click(app, "Android");
            Assert.Equal(android.Id, Listed(app));
            Assert.Equal("Android", Lit(app));

            Click(app, "Site", ctrl: true);
            Assert.Equal(string.Join(",", new[] { android.Id, site.Id }.Order()), Listed(app));
            Assert.Equal("Android,Site", Lit(app));

            Click(app, "Android", ctrl: true);
            Assert.Equal(site.Id, Listed(app));

            Click(app, "Main");
            Assert.Equal(main.Id, Listed(app));

            Click(app, "Main", ctrl: true);
            Assert.Equal(4, app.Agents.Listed.Count);
            Assert.Equal("All", Lit(app));

            Assert.Equal("", app.Crashes());
        }
        finally { Environment.SetEnvironmentVariable("FAKE_SECONDS", "1"); }
    }

    [AvaloniaFact]
    public async Task The_tabs_are_drawn_above_the_agents_list()
    {
        Environment.SetEnvironmentVariable("FAKE_SECONDS", "30");
        try
        {
            using var app = DargApp.Make();
            BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
            var main = app.Card("on main", "In Progress");
            var android = BoardStore.Create(DiskFileStore.Instance, Path.Combine(app.Boards, "Android"), "on android", "");
            await app.Start();
            await app.Api("show", new { project = "proj", section = "Agents" });
            await app.Api("work-on", new { project = "proj", card = main.Id });
            await app.Api("work-on", new { project = "proj", card = android.Id });
            await DargApp.Settle(300);
            var names = app.Window.GetVisualDescendants().OfType<Button>().Select(b => b.GetValue(Avalonia.Automation.AutomationProperties.NameProperty)).ToList();
            Assert.Contains("Agents All boards", names);
            Assert.Contains("Agents boards dropdown", names);
            app.Shot("agent-board-tabs");
        }
        finally { Environment.SetEnvironmentVariable("FAKE_SECONDS", "1"); }
    }

    [AvaloniaFact]
    public async Task The_dropdown_hides_and_shows_boards_per_option_and_All_toggles_everything()
    {
        Environment.SetEnvironmentVariable("FAKE_SECONDS", "30");
        try
        {
            using var app = DargApp.Make();
            BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
            BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Site", DargApp.Columns, "S");
            var main = app.Card("on main", "In Progress");
            var android = BoardStore.Create(DiskFileStore.Instance, Path.Combine(app.Boards, "Android"), "on android", "");
            var site = BoardStore.Create(DiskFileStore.Instance, Path.Combine(app.Boards, "Site"), "on site", "");
            await app.Start();
            await app.Api("show", new { project = "proj", section = "Agents" });
            foreach (var c in new[] { main.Id, android.Id, site.Id }) await app.Api("work-on", new { project = "proj", card = c });
            await DargApp.Settle(300);
            var vm = app.Agents;
            void Toggle(string name) => vm.Choices.Single(t => t.Name == name).ToggleCommand.Execute(null);
            Assert.Equal(3, vm.Listed.Count);
            Assert.True(vm.ShowingAll);
            Assert.Equal("−,−,−", string.Join(",", vm.Choices.Select(t => t.Sign)));

            Toggle("Android");
            Assert.Equal(string.Join(",", new[] { main.Id, site.Id }.Order()), Listed(app));
            Assert.Equal("+", vm.Choices.Single(t => t.Name == "Android").Sign);
            Assert.False(vm.ShowingAll);
            Toggle("Android");
            Assert.Equal(3, vm.Listed.Count);
            Assert.True(vm.ShowingAll);

            vm.ToggleAllBoardsCommand.Execute(null);
            Assert.Empty(vm.Listed);
            Assert.Equal("+,+,+", string.Join(",", vm.Choices.Select(t => t.Sign)));
            Toggle("Site");
            Assert.Equal(site.Id, Listed(app));
            vm.ToggleAllBoardsCommand.Execute(null);
            Assert.Equal(3, vm.Listed.Count);
            Toggle("Android"); Toggle("Main"); Toggle("Site");
            Assert.Empty(vm.Listed);
            Assert.Equal("", app.Crashes());
        }
        finally { Environment.SetEnvironmentVariable("FAKE_SECONDS", "1"); }
    }
}
