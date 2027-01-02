using System.Diagnostics;
using System.Text;

using Darg.Core.Agents.Adapters;

namespace Darg.Core.Agents;

public static class Haiku
{
    public static readonly IReadOnlyList<string> Args = ["-p", "--model", "haiku", "--tools", "", "--output-format", "json", "--strict-mcp-config", "--setting-sources", ""];

    public static string? Folder(IAgentLauncher? launcher = null) => Launcher(launcher).ScratchFolder("darg-haiku");

    public static IAgentLauncher Launcher(IAgentLauncher? given) => given ?? AgentLaunchers.Real;

    public static async Task<string?> Ask(string prompt, TimeSpan timeout, IAgentLauncher? launcher = null)
    {
        launcher = Launcher(launcher);
        var claude = launcher.FindClaude();
        if (claude is null) return null;
        IAgentProcess? p = null;
        var reaped = false;
        try
        {
            p = launcher.Create(new AgentLaunch(claude, Folder(launcher), Args, OnSharedConsole: true));
            p.Start();
            var proc = p;
            Pipes.Start("haiku in", () =>
            {
                try { proc.Write(prompt); proc.CloseInput(); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
            _ = Pipes.ReadToEnd(proc.Error, "haiku err");
            var result = new TaskCompletionSource<(bool Ok, string Text)?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Pipes.ReadLines(proc.Output, l => { if (Result(l) is { } a) result.TrySetResult(a); }, "haiku out")
                .ContinueWith(_ => result.TrySetResult(null), TaskScheduler.Default);
            var answer = await result.Task.WaitAsync(timeout);
            Reap(p, timeout);
            reaped = true;
            return answer is { Ok: true } ok ? ok.Text : null;
        }
        catch (Exception)
        {
            try { if (p is { HasExited: false }) p.Kill(); } catch (Exception swallowed) when (swallowed is System.InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException or System.IO.IOException) { }
            return null;
        }
        finally { if (!reaped) p?.Dispose(); }
    }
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

    static void Reap(IAgentProcess p, TimeSpan timeout) => _ = Task.Run(async () =>
    {
        try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(timeout); }
        catch (Exception) { p.Kill(); }
        finally { p.Dispose(); }
    });
}
