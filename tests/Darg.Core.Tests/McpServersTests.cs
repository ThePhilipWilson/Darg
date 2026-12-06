using System.Text.Json.Nodes;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0208: agents start only the MCP servers ticked for their project.</summary>
public sealed class McpServersTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("darg-mcp-").FullName;
    readonly string _claudeDir, _repo, _instance;
    readonly McpServers.Sources _from;

    public McpServersTests()
    {
        _claudeDir = Directory.CreateDirectory(Path.Combine(_root, "user", ".claude")).FullName;
        _repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        _instance = Directory.CreateDirectory(Path.Combine(_root, "instance")).FullName;
        _from = new McpServers.Sources(_claudeDir, Path.Combine(_root, "user", ".claude.json"));
        // the person's: two npx ones, a Unity editor one on localhost and coplay through uvx
        Write(_from.ClaudeJson, new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["design-tool"] = new JsonObject { ["command"] = "npx", ["args"] = new JsonArray("-y", "example-design-mcp") },
                ["google-sheets"] = new JsonObject { ["type"] = "stdio", ["command"] = "npx", ["args"] = new JsonArray("-y", "mcp-google-sheets"), ["env"] = new JsonObject { ["TOKEN"] = "secret" } },
                ["unity-mcp"] = new JsonObject { ["type"] = "http", ["url"] = "http://localhost:8080" },
                ["coplay-mcp"] = new JsonObject { ["type"] = "stdio", ["command"] = "uvx", ["args"] = new JsonArray("coplay-mcp-server@latest") },
            },
            ["projects"] = new JsonObject
            {
                [_repo.Replace('\\', '/')] = new JsonObject { ["mcpServers"] = new JsonObject { ["github"] = new JsonObject { ["type"] = "http", ["url"] = "https://api.example.com/mcp/" } } },
                [Path.Combine(_root, "elsewhere")] = new JsonObject { ["mcpServers"] = new JsonObject { ["other"] = new JsonObject { ["type"] = "http", ["url"] = "https://other.example.com" } } },
            },
        });
        // claude-draw is a plugin folder in ~/.claude/skills, as it is installed here
        var draw = Directory.CreateDirectory(Path.Combine(_claudeDir, "skills", "claude-draw")).FullName;
        Write(Path.Combine(draw, ".claude-plugin", "plugin.json"), new JsonObject { ["name"] = "claude-draw" });
        Write(Path.Combine(draw, ".mcp.json"), new JsonObject
        {
            ["mcpServers"] = new JsonObject { ["claude-draw"] = new JsonObject { ["command"] = "node", ["args"] = new JsonArray("${CLAUDE_PLUGIN_ROOT}/server/mcp.js") } },
        });
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (Exception) { }
    }

    static void Write(string file, JsonNode json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, json.ToJsonString());
    }

    ProjectConfig Project() => new() { Id = "proj", Name = "Proj", Repos = [_repo] };

    McpServer Server(ProjectConfig p, string name) => McpServers.Offered(p, _from).Single(s => s.Name == name);

    [Fact]
    public void The_persons_servers_are_offered_but_off_and_the_projects_and_claude_draw_are_on()
    {
        Write(Path.Combine(_repo, ".mcp.json"), new JsonObject { ["mcpServers"] = new JsonObject { ["repo-tool"] = new JsonObject { ["command"] = "node", ["args"] = new JsonArray("tool.js") } } });
        var p = Project();
        var offered = McpServers.Offered(p, _from);

        Assert.Equal(["github", "repo-tool", "design-tool", "google-sheets", "unity-mcp", "coplay-mcp", "claude-draw"], offered.Select(s => s.Name));
        Assert.DoesNotContain(offered, s => s.Name == "other"); // another folder's
        Assert.Equal(["github", "repo-tool", "claude-draw"], McpServers.Chosen(p, _from).Keys);
        // the plugin's own folder is filled in, as only a plugin load would
        var draw = (string)McpServers.Chosen(p, _from)["claude-draw"]["args"]![0]!;
        Assert.Equal(Path.Combine(_claudeDir, "skills", "claude-draw").Replace('\\', '/') + "/server/mcp.js", draw);
        // the tooltip never shows env (tokens)
        Assert.DoesNotContain("secret", Server(p, "google-sheets").Runs);
    }

    [Fact]
    public void A_unity_project_has_its_unity_servers_ticked()
    {
        var p = Project();
        Assert.DoesNotContain("unity-mcp", McpServers.Chosen(p, _from).Keys);
        Directory.CreateDirectory(Path.Combine(_repo, "ProjectSettings"));

        var chosen = McpServers.Chosen(p, _from).Keys.ToList();
        Assert.Contains("unity-mcp", chosen);
        Assert.Contains("coplay-mcp", chosen);
        Assert.DoesNotContain("design-tool", chosen);
    }

    [Fact]
    public void Ticks_are_kept_with_the_definition_and_unticking_a_default_one_turns_it_off()
    {
        var p = Project();
        McpServers.Tick(p, Server(p, "design-tool"), true);
        McpServers.Tick(p, Server(p, "claude-draw"), false);

        Assert.Equal(["github", "design-tool"], McpServers.Chosen(p, _from).Keys);
        Assert.Equal(["claude-draw"], p.Mcp!.Off);

        // gone from ~/.claude.json: Darg's copy still starts
        var json = JsonNode.Parse(File.ReadAllText(_from.ClaudeJson))!.AsObject();
        json["mcpServers"]!.AsObject().Remove("design-tool");
        Write(_from.ClaudeJson, json);
        var row = McpServers.Rows(p, _from).Single(r => r.Server.Name == "design-tool");
        Assert.True(row.Kept);
        Assert.True(row.On);
        Assert.Equal("npx", (string?)McpServers.Chosen(p, _from)["design-tool"]["command"]);

        // and it survives a save and a load of instance.json
        var config = new InstanceConfig { Projects = [p] };
        config.Save(_instance);
        var back = InstanceConfig.Load(_instance).Projects.Single();
        Assert.Equal(["github", "design-tool"], McpServers.Chosen(back, _from).Keys);
    }

    [Fact]
    public void Launch_args_name_a_file_with_just_the_ticked_servers_or_none_when_nothing_is()
    {
        var p = Project();
        foreach (var s in McpServers.Offered(p, _from).Where(s => s.DefaultOn)) McpServers.Tick(p, s, false);

        Assert.Equal(["--strict-mcp-config"], McpServers.LaunchArgs(p, _instance, _from));
        Assert.Equal(["--strict-mcp-config"], McpServers.LaunchArgs(null, _instance, _from));

        McpServers.Tick(p, Server(p, "google-sheets"), true);
        var args = McpServers.LaunchArgs(p, _instance, _from);
        Assert.Equal(3, args.Count);
        Assert.Equal(["--strict-mcp-config", "--mcp-config"], args.Take(2));
        var servers = JsonNode.Parse(File.ReadAllText(args[2]))!["mcpServers"]!.AsObject();
        Assert.Equal(["google-sheets"], servers.Select(kv => kv.Key));
        Assert.Equal("secret", (string?)servers["google-sheets"]!["env"]!["TOKEN"]); // the server still gets its env
    }

    /// <summary>Every file and folder under the test's root written an hour ago, as files are by the time a second agent
    /// starts: one written in the last moments isn't trusted by its stamp (WOR-0319).</summary>
    void Age()
    {
        var then = DateTime.UtcNow.AddHours(-1);
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(f, then);
        foreach (var d in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories)) Directory.SetLastWriteTimeUtc(d, then);
    }

    /// <summary>What <paramref name="act"/> read whole and which --mcp-config files it wrote, under this test's root.</summary>
    (List<string> Read, List<string> Wrote) Watch(Action act)
    {
        var read = new List<string>();
        var wrote = new List<string>();
        void R(string f) { if (f.StartsWith(_root, StringComparison.OrdinalIgnoreCase)) lock (read) read.Add(f); }
        void W(string f) { if (f.StartsWith(_root, StringComparison.OrdinalIgnoreCase)) lock (wrote) wrote.Add(f); }
        McpServers.Reading += R;
        McpServers.Writing += W;
        try { act(); }
        finally { McpServers.Reading -= R; McpServers.Writing -= W; }
        return (read, wrote);
    }

    List<string> Servers(List<string> args) =>
        args.IndexOf("--mcp-config") is var at and >= 0
            ? JsonNode.Parse(File.ReadAllText(args[at + 1]))!["mcpServers"]!.AsObject().Select(kv => kv.Key).ToList() : [];

    [Fact]
    public void A_second_start_with_nothing_changed_reads_no_file_and_writes_none()
    {
        var p = Project();
        Age();
        var first = Watch(() => McpServers.LaunchArgs(p, _instance, _from));
        Assert.Contains(_from.ClaudeJson, first.Read);
        Assert.Single(first.Wrote);

        List<string> args = [];
        var second = Watch(() => args = McpServers.LaunchArgs(p, _instance, _from));
        Assert.Empty(second.Read);
        Assert.Empty(second.Wrote);
        Assert.Equal(["github", "claude-draw"], Servers(args));
    }

    [Fact]
    public void An_edited_claude_json_a_tick_a_new_mcp_json_or_plugin_reaches_the_next_start()
    {
        var p = Project();
        Age();
        Assert.Equal(["github", "claude-draw"], Servers(McpServers.LaunchArgs(p, _instance, _from)));

        // ~/.claude.json edited: a server set up for this folder
        var json = JsonNode.Parse(File.ReadAllText(_from.ClaudeJson))!.AsObject();
        json["projects"]![_repo.Replace('\\', '/')]!["mcpServers"]!.AsObject()["local-two"] = new JsonObject { ["command"] = "node" };
        Write(_from.ClaudeJson, json);
        var edited = Watch(() => Assert.Equal(["github", "local-two", "claude-draw"], Servers(McpServers.LaunchArgs(p, _instance, _from))));
        Assert.Contains(_from.ClaudeJson, edited.Read);
        Assert.Single(edited.Wrote);

        // a tick, with nothing on disk changed
        Age();
        McpServers.Tick(p, Server(p, "design-tool"), true);
        Assert.Equal(["github", "local-two", "design-tool", "claude-draw"], Servers(McpServers.LaunchArgs(p, _instance, _from)));

        // the repo gains a .mcp.json it didn't have
        Write(Path.Combine(_repo, ".mcp.json"), new JsonObject { ["mcpServers"] = new JsonObject { ["repo-tool"] = new JsonObject { ["command"] = "node" } } });
        Assert.Contains("repo-tool", Servers(McpServers.LaunchArgs(p, _instance, _from)));

        // a new plugin folder in ~/.claude/skills
        Age();
        var other = Directory.CreateDirectory(Path.Combine(_claudeDir, "skills", "painter")).FullName;
        Write(Path.Combine(other, ".claude-plugin", "plugin.json"), new JsonObject { ["name"] = "painter" });
        Write(Path.Combine(other, ".mcp.json"), new JsonObject { ["mcpServers"] = new JsonObject { ["painter"] = new JsonObject { ["command"] = "node" } } });
        McpServers.Tick(p, McpServers.Offered(p, _from).Single(s => s.Name == "painter"), true);
        Assert.Contains("painter", Servers(McpServers.LaunchArgs(p, _instance, _from)));

        // a plugin folder taken away, ticks as they were: only the folder's listing can say
        Age();
        Assert.Contains("claude-draw", Servers(McpServers.LaunchArgs(p, _instance, _from)));
        Directory.Delete(Path.Combine(_claudeDir, "skills", "claude-draw"), recursive: true);
        Assert.DoesNotContain("claude-draw", Servers(McpServers.LaunchArgs(p, _instance, _from)));

        // untick everything: no --mcp-config at all
        foreach (var s in McpServers.Offered(p, _from)) McpServers.Tick(p, s, false);
        Assert.Equal(["--strict-mcp-config"], McpServers.LaunchArgs(p, _instance, _from));
    }

    [Fact]
    public void The_mcp_file_is_written_again_when_it_was_deleted_or_changed()
    {
        var p = Project();
        Age();
        var file = McpServers.LaunchArgs(p, _instance, _from)[2];
        var text = File.ReadAllText(file);

        File.Delete(file);
        Assert.Single(Watch(() => McpServers.LaunchArgs(p, _instance, _from)).Wrote);
        Assert.Equal(text, File.ReadAllText(file));

        File.WriteAllText(file, "{}");
        Assert.Single(Watch(() => McpServers.LaunchArgs(p, _instance, _from)).Wrote);
        Assert.Equal(text, File.ReadAllText(file));
    }

    [Fact]
    public void A_file_written_in_the_last_moments_is_read_again()
    {
        var p = Project();
        McpServers.LaunchArgs(p, _instance, _from); // the test's files were all just written
        var again = Watch(() => McpServers.LaunchArgs(p, _instance, _from));
        Assert.Contains(_from.ClaudeJson, again.Read);
        Assert.Empty(again.Wrote); // the same text, so the file stays as it was
    }

    [Fact]
    public void An_installed_plugin_counts_only_when_enabled()
    {
        var root = Directory.CreateDirectory(Path.Combine(_claudeDir, "plugins", "cache", "m", "helper", "1.0")).FullName;
        Write(Path.Combine(root, ".claude-plugin", "plugin.json"), new JsonObject
        {
            ["name"] = "helper", ["mcpServers"] = new JsonObject { ["helper-srv"] = new JsonObject { ["command"] = "node", ["args"] = new JsonArray("${CLAUDE_PLUGIN_ROOT}/x.js", "${CLAUDE_PLUGIN_DATA}") } },
        });
        Write(Path.Combine(_claudeDir, "plugins", "installed_plugins.json"), new JsonObject
        {
            ["version"] = 2,
            ["plugins"] = new JsonObject { ["helper@m"] = new JsonArray(new JsonObject { ["scope"] = "user", ["installPath"] = root }) },
        });
        var p = Project();
        Assert.DoesNotContain(McpServers.Offered(p, _from), s => s.Name == "helper-srv");

        Write(Path.Combine(_claudeDir, "settings.json"), new JsonObject { ["enabledPlugins"] = new JsonObject { ["helper@m"] = true, ["claude-draw@skills-dir"] = false } });
        var helper = Server(p, "helper-srv");
        Assert.False(helper.DefaultOn);
        Assert.Equal("plugin helper", helper.Source);
        Assert.EndsWith("plugins/data/helper-m", (string)helper.Definition["args"]![1]!);
        Assert.DoesNotContain(McpServers.Offered(p, _from), s => s.Name == "claude-draw"); // turned off in settings
    }
}
