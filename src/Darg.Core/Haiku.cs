using System.Diagnostics;
using System.Text;

using Darg.Core.Agents.Adapters;

namespace Darg.Core.Agents;

/// <summary>One quick question to Claude Haiku: one turn, no tools, plain text back. What chat titles and
/// model-profile picks use.</summary>
public static class Haiku
{
    /// <summary>What claude is started with. <c>--strict-mcp-config</c> with no <c>--mcp-config</c> starts no MCP servers:
    /// without it every question started each of the person's user-scope and plugin servers (npx, uvx, node), about
    /// 1 GB and eight node processes for a one-word answer with no tools to use them (WOR-0207).
    /// <c>--setting-sources ""</c> reads none of the person's settings (WOR-0224): with them every question ran their
    /// SessionStart and Stop hooks, started their plugins and sent their CLAUDE.md files and skill list, 34,000 tokens
    /// for a self-contained prompt; init came 2.4 to 4.2 s after the start and the answer at 4 to 6 s. Without, 4,300
    /// tokens and the answer at about 2 s. Sign-in still works (it isn't a setting). <c>json</c> output arrives as one
    /// line the moment the answer is in, so the 0.7 s claude takes to exit after it isn't waited.</summary>
    public static readonly IReadOnlyList<string> Args = ["-p", "--model", "haiku", "--tools", "", "--output-format", "json", "--strict-mcp-config", "--setting-sources", ""];

    /// <summary>An empty folder of its own that every question is asked from (WOR-0219), so the answer doesn't depend on
    /// where Darg was started: claude loads the CLAUDE.md files, memory and project hooks of the folder it starts in, and
    /// with Darg's own repo around it a card placing's answer swung from 1 in 10 right to 10 in 10 (measured before
    /// <see cref="Args"/> read none of the person's settings; the folder still keeps a repo's git status out of the
    /// question). Null when it can't be made, and then claude starts where Darg is.</summary>
    public static string? Folder(IAgentLauncher? launcher = null) => Launcher(launcher).ScratchFolder("darg-haiku");

    /// <summary>The launcher to use: the one given, else the real one (the one place Haiku and the other one-shot claude calls, <see cref="ClaudeAuth"/>, name it).</summary>
    public static IAgentLauncher Launcher(IAgentLauncher? given) => given ?? AgentLaunchers.Real;

    /// <summary>Haiku's reply, or null when Claude isn't found, fails, or takes longer than the timeout. Never throws.
    /// <paramref name="launcher"/> starts claude (WOR-0492); null: the real one.</summary>
    public static async Task<string?> Ask(string prompt, TimeSpan timeout, IAgentLauncher? launcher = null)
    {
        launcher = Launcher(launcher);
        var claude = launcher.FindClaude();
        if (claude is null) return null;
        IAgentProcess? p = null;
        var reaped = false;
        try
        {
            p = launcher.Create(new AgentLaunch(claude, Folder(launcher), Args, OnSharedConsole: true)); // WOR-0327
            p.Start();
            var proc = p;
            // WOR-0331: its pipes on threads of their own, never the pool's (see Pipes): a prompt written to a claude not
            // yet reading, and a read waiting for the answer, each held a pool thread for seconds
            Pipes.Start("haiku in", () =>
            {
                try { proc.Write(prompt); proc.CloseInput(); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
            _ = Pipes.ReadToEnd(proc.Error, "haiku err"); // drained, so a chatty stderr can't stall it
            var result = new TaskCompletionSource<(bool Ok, string Text)?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Pipes.ReadLines(proc.Output, l => { if (Result(l) is { } a) result.TrySetResult(a); }, "haiku out")
                .ContinueWith(_ => result.TrySetResult(null), TaskScheduler.Default); // it ended without a result
            var answer = await result.Task.WaitAsync(timeout);
            Reap(p, timeout);
            reaped = true; // Reap has it now
            return answer is { Ok: true } ok ? ok.Text : null;
        }
        catch (Exception)
        {
            try { if (p is { HasExited: false }) p.Kill(); } catch (Exception swallowed) when (swallowed is System.InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException or System.IO.IOException) { }
            return null;
        }
        finally { if (!reaped) p?.Dispose(); }
    }
    /// <summary>The answer in a line of claude's <c>--output-format json</c>: its result object; null for any other line.</summary>
    public static (bool Ok, string Text)? Result(string line)
    {
        if (!line.TrimStart().StartsWith('{')) return null;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(line) is not System.Text.Json.Nodes.JsonObject o || (string?)o["type"] != "result") return null;
            var text = o["result"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var t) ? t : "";
            var error = o["is_error"] is System.Text.Json.Nodes.JsonValue e && e.TryGetValue<bool>(out var b) && b;
            return (!error, text);
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>The answer is in: let claude finish exiting by itself, and end it if it hasn't within the timeout.</summary>
    static void Reap(IAgentProcess p, TimeSpan timeout) => _ = Task.Run(async () =>
    {
        try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(timeout); }
        catch (Exception) { p.Kill(); }
        finally { p.Dispose(); }
    });
}
