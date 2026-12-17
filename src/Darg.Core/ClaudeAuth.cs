using System.Text.Json.Nodes;

namespace Darg.Core.Agents;

public sealed record ClaudeAuth(bool Known, bool SignedIn, string? Email, string? Plan, string? Method, string Text)
{
    public static ClaudeAuth Unknown(string why) => new(false, false, null, null, null, why);

    public static ClaudeAuth Parse(string output)
    {
        var start = output.IndexOf('{');
        if (start < 0) return Unknown(Short(output, "Claude didn't say whether it is signed in."));
        try
        {
            if (JsonNode.Parse(output[start..]) is not JsonObject o || o["loggedIn"] is not JsonValue li || !li.TryGetValue<bool>(out var on))
                return Unknown("Claude's sign-in status wasn't in a shape Darg reads.");
            if (!on) return new(true, false, null, null, null, "Claude is signed out.");
            var email = (string?)o["email"];
            var plan = PlanName((string?)o["subscriptionType"], (string?)o["planTier"]);
            var method = (string?)o["authMethod"];
            var who = email ?? (method is { Length: > 0 } ? $"via {method}" : "an account");
            return new(true, true, email, plan, method, plan is null ? $"Signed in as {who}." : $"Signed in as {who} · {plan} plan.");
        }
        catch (System.Text.Json.JsonException) { return Unknown("Claude's sign-in status wasn't in a shape Darg reads."); }
    }

    static string? PlanName(string? type, string? tier)
    {
        if (!string.IsNullOrWhiteSpace(tier))
        {
            var parts = tier.Split('_', StringSplitOptions.RemoveEmptyEntries);
            return string.Join(' ', parts.Select((p, i) => i == 0 ? char.ToUpperInvariant(p[0]) + p[1..] : p));
        }
        return string.IsNullOrWhiteSpace(type) ? null : char.ToUpperInvariant(type[0]) + type[1..];
    }

    static string Short(string s, string fallback)
    {
        var line = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return string.IsNullOrEmpty(line) ? fallback : line.Length > 160 ? line[..160] + "…" : line;
    }

    public static async Task<ClaudeAuth> Check(TimeSpan? timeout = null, IAgentLauncher? launcher = null)
    {
        var (_, output, error) = await Run(["auth", "status"], timeout ?? TimeSpan.FromSeconds(20), Haiku.Launcher(launcher));
        return output is null ? Unknown(error ?? "Couldn't ask Claude.") : Parse(output);
    }

    public static async Task<ClaudeAuth> SignIn(TimeSpan? timeout = null, IAgentLauncher? launcher = null)
    {
        var (exit, _, error) = await Run(["auth", "login"], timeout ?? TimeSpan.FromMinutes(5), Haiku.Launcher(launcher));
        var after = await Check(null, launcher);
        if (after.SignedIn) return after;
        return after with { Text = error is not null ? $"Sign-in didn't finish: {error}" : exit is { } e && e != 0 ? $"Sign-in didn't finish (claude exited {e})." : after.Text };
    }

    static async Task<(int? Exit, string? Output, string? Error)> Run(string[] args, TimeSpan timeout, IAgentLauncher launcher)
    {
        var claude = launcher.FindClaude();
        if (claude is null) return (null, null, "Couldn't find claude. Set CLAUDE_PATH or put it on PATH.");
        IAgentProcess? p = null;
        try
        {
            p = launcher.Create(new AgentLaunch(claude, Haiku.Folder(launcher), args, OnSharedConsole: true));
            p.Start();
            try { p.CloseInput(); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) {  }
            var outTask = Pipes.ReadToEnd(p.Output, "claude auth out");
            var errTask = Pipes.ReadToEnd(p.Error, "claude auth err");
            try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(timeout); }
            catch (TimeoutException)
            {
                p.Kill();
                return (null, null, "Claude took too long to answer.");
            }
            var output = await outTask;
            var err = await errTask;
            var first = err.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            return (p.ExitCode, output, first);
        }
        catch (AgentStartException e) { return (null, null, $"Couldn't start Claude: {e.Message}"); }
        finally { p?.Dispose(); }
    }
}