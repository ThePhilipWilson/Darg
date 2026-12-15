using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0291: the idle limit is set in Settings (and the API), saved to synced/settings.json, and taken at once by
/// agents already idle; an agent asking the person is never closed as idle.</summary>
public class IdleLimitTests
{
    static bool Alive(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; }
        catch (ArgumentException) { return false; }
    }

    static int StartPid(DargApp app, int n) => (int)app.ClaudeCalls().Where(c => (string?)c["kind"] == "start").ElementAt(n)["pid"]!;

    [AvaloniaFact]
    public async Task Settings_saves_the_idle_minutes_and_refuses_what_isnt_a_number()
    {
        var before = IdleClose.Limit;
        try
        {
            using var app = DargApp.Make();
            await app.Start();
            app.Main.OpenSettingsCommand.Execute(null);
            var page = app.Main.SettingsPage!;
            Assert.Equal(IdleClose.Minutes.ToString(), page.IdleMinutes);

            page.IdleMinutes = "25";
            page.SaveIdleCommand.Execute(null);
            Assert.Equal(TimeSpan.FromMinutes(25), IdleClose.Limit);
            Assert.Equal(25, AppSettings.Load(instanceFolder: app.Home).IdleCloseMinutes);
            Assert.Contains("25 minutes", page.IdleState);
            app.Shot("settings-idle");

            page.IdleMinutes = "soon";
            page.SaveIdleCommand.Execute(null);
            Assert.Contains("isn't a number of minutes", page.IdleState);
            Assert.Equal(TimeSpan.FromMinutes(25), IdleClose.Limit);

            page.IdleMinutes = "0";
            page.SaveIdleCommand.Execute(null);
            Assert.Equal(TimeSpan.Zero, IdleClose.Limit);
            Assert.Equal(0, AppSettings.Load(instanceFolder: app.Home).IdleCloseMinutes);
            Assert.StartsWith("Off", page.IdleState);
            page.CloseCommand.Execute(null);
        }
        finally { IdleClose.Limit = before; }
    }

    [AvaloniaFact]
    public async Task The_api_sets_it_and_an_agent_already_idle_takes_the_new_limit_at_once()
    {
        var before = IdleClose.Limit;
        try
        {
            using var app = DargApp.Make();
            await app.Start();
            IdleClose.Limit = TimeSpan.FromMilliseconds(1500);
            var a = app.Agents.Start("say hello", app.Repo, name: "kept open");
            await app.Until(() => a.State == AgentState.Idle, "the turn to end");
            var pid = StartPid(app, 0);

            // turned off while its timer runs: it keeps its process past the old limit
            Assert.Contains("never", await app.Api("idle-close", new { minutes = 0 }));
            Assert.Equal(0, AppSettings.Load(instanceFolder: app.Home).IdleCloseMinutes);
            await Task.Delay(2500);
            await DargApp.Settle();
            Assert.Equal(AgentState.Idle, a.State);
            Assert.True(Alive(pid));

            // a limit it has already sat past closes it at once, counted from when it went idle
            IdleClose.Limit = TimeSpan.FromMilliseconds(500);
            a.IdleLimitChanged();
            await app.Until(() => a.State == AgentState.Saved && a.Resting, "the new limit to close it");
            await app.Until(() => !Alive(pid), "its claude process to end");
            Assert.Contains(a, app.Agents.Agents);

            Assert.Contains("after 7 minutes", await app.Api("idle-close", new { minutes = 7 }));
            Assert.Contains("after 7 minutes", await app.Api("idle-close"));
            await Assert.ThrowsAnyAsync<Exception>(() => app.Api("idle-close", new { minutes = "lots" }));
        }
        finally { IdleClose.Limit = before; }
    }

    [AvaloniaFact]
    public async Task An_agent_asking_the_person_is_never_closed_as_idle()
    {
        var before = IdleClose.Limit;
        try
        {
            using var app = DargApp.Make();
            await app.Start();
            IdleClose.Limit = TimeSpan.FromMilliseconds(500);
            var a = app.Agents.Start("FAKE_ASK which one?", app.Repo, name: "asking");
            await app.Until(() => a.State == AgentState.NeedsYou, "the agent to ask");
            var pid = StartPid(app, 0);
            await Task.Delay(2000); // four times the limit
            await DargApp.Settle();
            Assert.Equal(AgentState.NeedsYou, a.State);
            Assert.False(a.Resting);
            Assert.True(Alive(pid));
        }
        finally { IdleClose.Limit = before; }
    }
}
