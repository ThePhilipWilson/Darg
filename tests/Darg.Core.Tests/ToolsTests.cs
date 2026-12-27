using System.Diagnostics;
using Darg.Core;
using Darg.Core.Projects.Adapters;

namespace Darg.Core.Tests;

public sealed class ToolsTests
{
    [Fact]
    public async Task A_tool_that_isnt_running_is_a_status_not_a_failure()
    {
        var sw = Stopwatch.StartNew();
        foreach (var kind in new[] { "forge", "comfyui", "ollama", "web" })
        {
            var s = await Tools.Check(new ToolConfig { Kind = kind, Url = "http://127.0.0.1:9" });
            Assert.True(!s.Up && s.Detail == "not running", $"{kind}: Up={s.Up}, Detail='{s.Detail}' after {sw.Elapsed.TotalSeconds:0.0} s");
        }
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"four checks took {sw.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public async Task A_refused_loopback_connect_fails_at_once()
    {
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
        Assert.Equal(["forge", "comfyui", "ollama", "pinokio"], new InstanceConfig().ToolsOrDefaults(new FakeEnvironment(), new MemoryFileStore()).Select(t => t.Id));

    [Fact]
    public async Task Forge_answers_and_draws()
    {
        var url = Environment.GetEnvironmentVariable("DARG_LIVE_FORGE");
        if (string.IsNullOrEmpty(url)) return;
        var s = await Tools.Check(new ToolConfig { Kind = "forge", Url = url });
        Assert.True(s.Up, s.Detail);
        var (png, error) = await Tools.ForgeTxt2Img(url, "a red apple on a table", "", 256, 256, 6);
        Assert.True(png is { Length: > 1000 }, error);
        Assert.Equal(0x89, png![0]);
    }

    [Fact]
    public async Task Each_kind_is_read_from_its_own_address_through_the_network_it_is_given()
    {
        var net = new FakeToolNetwork()
            .Answer("http://t/sdapi/v1/options", 200, "{\"sd_model_checkpoint\":\"models/x.safetensors [abc]\"}")
            .Answer("http://t/api/tags", 200, "{\"models\":[{\"name\":\"a\",\"details\":{\"family\":\"llama\"}},{\"name\":\"e\",\"details\":{\"family\":\"bert\"}}]}")
            .Answer("http://t/web", 503, "");
        Assert.Equal(new ToolStatus(true, "model: x"), await Tools.Check(new ToolConfig { Kind = "forge", Url = "http://t/" }, net));
        Assert.Equal(new ToolStatus(true, "1 models to talk to"), await Tools.Check(new ToolConfig { Kind = "ollama", Url = "http://t" }, net));
        Assert.Equal(new ToolStatus(true, "answering (503)"), await Tools.Check(new ToolConfig { Kind = "web", Url = "http://t/web" }, net));
        Assert.Equal(new ToolStatus(false, "not running"), await Tools.Check(new ToolConfig { Kind = "comfyui", Url = "http://t" }, net));
    }

    [Fact]
    public async Task A_refused_generation_says_why_and_a_good_one_returns_the_picture()
    {
        var net = new FakeToolNetwork().Answer("http://t/sdapi/v1/txt2img", 500, "{\"error\":\"out of memory\"}")
            .Answer("http://o/api/generate", 500, "{\"error\":\"model requires more memory\"}");
        var (png, error) = await Tools.ForgeTxt2Img("http://t", "p", "", 8, 8, 1, net: net);
        Assert.Null(png);
        Assert.Equal("out of memory", error);
        var (text, said) = await Tools.OllamaAsk("http://o", "m", "q", net);
        Assert.Equal("", text);
        Assert.Contains("GPU is probably full", said);

        net.Answer("http://t/sdapi/v1/txt2img", 200, $"{{\"images\":[\"{Convert.ToBase64String([1, 2, 3])}\"]}}");
        (png, _) = await Tools.ForgeTxt2Img("http://t", "p", "", 8, 8, 1, net: net);
        Assert.Equal<byte>([1, 2, 3], png!);
        Assert.Contains("\"prompt\":\"p\"", net.Seen.Last().Body);
    }

    [Fact]
    public void Ollama_is_offered_only_where_its_app_is_installed()
    {
        var env = new FakeEnvironment();
        var app = Path.Combine(env.LocalAppDataFolder, "Programs", "Ollama", "ollama app.exe");
        Assert.Null(ToolConfig.Defaults(env, new MemoryFileStore()).Single(t => t.Id == "ollama").Start);
        Assert.Equal(app, ToolConfig.Defaults(env, new MemoryFileStore().With(app, "x")).Single(t => t.Id == "ollama").Start);
    }}
