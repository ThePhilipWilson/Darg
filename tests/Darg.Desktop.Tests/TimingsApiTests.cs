using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Darg.Desktop.Tests;

public class TimingsApiTests
{
    [AvaloniaFact]
    public async Task Timings_lists_the_areas_a_session_used_slowest_first()
    {
        using var app = DargApp.Make();
        var card = app.Card("Timed work", "To Do");
        await app.Start();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Agents.Agents.Any(), "an agent");
        await app.Api("boards", new { project = "proj" });

        var answer = JsonNode.Parse(await app.Api("timings", new { top = 2 }))!;
        var areas = answer["areas"]!.AsArray();
        var names = areas.Select(a => a!["area"]!.GetValue<string>()).ToList();
        Assert.Contains("api work-on", names);
        Assert.Contains("api boards", names);
        Assert.Contains(names, n => n.StartsWith("git "));
        Assert.Equal(2, answer["slowest"]!.AsArray().Count);
        Assert.Equal(names[0], answer["slowest"]![0]!.GetValue<string>());
        var totals = areas.Select(a => a!["totalMs"]!.GetValue<double>()).ToList();
        Assert.Equal(totals.OrderByDescending(t => t), totals);
        Assert.All(areas, a => Assert.True(a!["count"]!.GetValue<long>() >= 1 && a["worstMs"]!.GetValue<double>() >= a["medianMs"]!.GetValue<double>()));
    }
}
