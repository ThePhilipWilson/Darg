using Avalonia.Headless.XUnit;
using Darg.Desktop.ViewModels;
using Xunit;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0466: while Fettle (or any agent) works, its state line names the phase it is in with seconds counting, and
/// says "no reply for N s" once Claude has sent nothing for a while; the line clears on the next output.</summary>
public class TurnPhaseTests
{
    /// <summary>A clock that moves only when told.</summary>
    sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    [AvaloniaFact]
    public async Task A_silent_turn_says_no_reply_and_the_next_output_clears_it()
    {
        var silence = Path.Combine(Path.GetTempPath(), $"darg-quiet-{Guid.NewGuid():N}");
        File.WriteAllText(silence, "");
        try
        {
            using var app = DargApp.Make();
            using var turns = app.HoldTurns();
            await app.Start();
            var fettle = app.Main.Mascot;
            fettle.Open = true;
            fettle.FreshCommand.Execute(null);
            fettle.Compose = "FAKE_QUIET " + silence;
            fettle.SendCommand.Execute(null);
            var agent = fettle.Agent!;
            var clock = new ManualTime(DateTimeOffset.UtcNow);
            agent.Clock = clock;
            var seen = new List<string>();
            agent.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AgentViewModel.StateLine)) seen.Add(agent.StateLine); };

            await app.Until(() => agent.Working || agent.State == AgentState.Starting, "Fettle to be at work");
            Assert.False(agent.IsQuiet);
            clock.Advance(AgentViewModel.QuietAfter + TimeSpan.FromSeconds(1)); // 46 s of nothing from Claude
            Assert.True(agent.IsQuiet);
            Assert.Contains("no reply for 46 s", agent.StateLine);

            File.Delete(silence); // Claude speaks again
            await app.Until(() => !agent.IsQuiet && !agent.StateLine.Contains("no reply"), "the quiet line to clear on output");
            await app.Until(() => seen.Any(s => s.StartsWith("Read ", StringComparison.Ordinal)), "the running tool's name in the line");
            Assert.Contains(seen, s => System.Text.RegularExpressions.Regex.IsMatch(s, @"^(thinking|writing|Read) \d+ s"));
            turns.Release();
        }
        finally { try { File.Delete(silence); } catch (IOException) { } }
    }
}