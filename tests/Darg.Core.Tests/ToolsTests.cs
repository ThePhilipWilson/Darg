using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

public sealed class ToolsTests
{
    [Fact]
    public async Task A_tool_that_isnt_running_is_a_status_not_a_failure()
    {
        var sw = Stopwatch.StartNew();
        foreach (var kind in new[] { "forge", "comfyui", "ollama", "web" })
        {
            var s = await Tools.Check(new ToolConfig { Kind = kind, Url = "http://127.0.0.1:9" }); // nothing listens on port 9
            Assert.True(!s.Up && s.Detail == "not running", $"{kind}: Up={s.Up}, Detail='{s.Detail}' after {sw.Elapsed.TotalSeconds:0.0} s");
        }
        // Each check has a 3 s timeout, so four can't pass 12 s even when nothing is refused at once; the bound only
        // catches a hang, and leaves room for a loaded machine (WOR-0434: 15 s failed once in 41 runs beside another suite).
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"four checks took {sw.Elapsed.TotalSeconds:0.0} s");
    }

    /// <summary>WOR-0415: Windows reports a refused loopback connect only after two more SYNs (about 2 s), which made
    /// the four checks above 8 s and over the 3 s timeout under load. With FastRefusal it is refused at once.</summary>
    [Fact]
    public async Task A_refused_loopback_connect_fails_at_once()
    {
        // The fastest of three: the SYN retries this guards against (about 2 s) cost every attempt, while a loaded machine
        // (5.4 s once, WOR-0453) delays a single one at random.
        var fastest = TimeSpan.MaxValue;
        for (var i = 0; i < 3 && fastest >= TimeSpan.FromSeconds(1); i++)
        {
            using var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
            FastRefusal.NoRetries(socket);
            var sw = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<System.Net.Sockets.SocketException>(() => socket.ConnectAsync("127.0.0.1", 9));
            if (sw.Elapsed < fastest) fastest = sw.Elapsed;
        }
        Assert.True(fastest < TimeSpan.FromSeconds(1), $"refused after {fastest.TotalMilliseconds:0} ms at best of three");
    }

    [Theory]
    [InlineData("nomic-embed-text:latest", "nomic-bert", true)]
    [InlineData("mxbai-embed-large", "bert", true)]
    [InlineData("all-minilm", "bert", true)]
    [InlineData("mistral-nemo:12b", "llama", false)]
    [InlineData("laya:0.3.7", "qwen2", false)]
    public void Embedding_models_are_told_apart(string name, string family, bool embedding) =>
        Assert.Equal(embedding, Tools.IsEmbedding(name, family));

    [Fact]
    public void The_usual_four_when_none_are_set() =>
        Assert.Equal(["forge", "comfyui", "ollama", "pinokio"], new InstanceConfig().ToolsOrDefaults().Select(t => t.Id));

    /// <summary>Real Forge. DARG_LIVE_FORGE=url to run it (a 256px, 6-step image).</summary>
    [Fact]
    public async Task Forge_answers_and_draws()
    {
        var url = Environment.GetEnvironmentVariable("DARG_LIVE_FORGE");
        if (string.IsNullOrEmpty(url)) return;
        var s = await Tools.Check(new ToolConfig { Kind = "forge", Url = url });
        Assert.True(s.Up, s.Detail);
        var (png, error) = await Tools.ForgeTxt2Img(url, "a red apple on a table", "", 256, 256, 6);
        Assert.True(png is { Length: > 1000 }, error);
        Assert.Equal(0x89, png![0]); // PNG signature
    }
}
