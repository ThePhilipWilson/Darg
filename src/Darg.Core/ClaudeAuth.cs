using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Darg.Core;

/// <summary>Whether Claude is signed in, and signing in (WOR-0456): <c>claude auth status</c> says, <c>claude auth login</c>
/// opens the browser sign-in and ends once it completes, so the person needs no console. Both run on the claude
/// <see cref="AgentSession.FindClaude"/> finds, off the UI thread, and never throw.</summary>
public sealed record ClaudeAuth(bool Known, bool SignedIn, string? Email, string? Plan, string? Method, string Text)
{
    /// <summary>The status line the Terminal section shows.</summary>
    public static ClaudeAuth Unknown(string why) => new(false, false, null, null, null, why);

    /// <summary>What <c>claude auth status</c> printed (JSON; signed out it says <c>"loggedIn": false</c> and exits 1).
    /// Anything that isn't that JSON is unknown, never taken for signed out, so a claude that failed to run doesn't
    /// invite a sign-in it can't do.</summary>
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

    /// <summary>The plan as the person knows it: <c>max_5x</c> reads "Max 5x", else the subscription type capitalised.</summary>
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

    /// <summary>Ask claude (a few seconds). Unknown when it isn't found, can't start or doesn't answer in time.</summary>
    public static async Task<ClaudeAuth> Check(TimeSpan? timeout = null)
    {
        var (_, output, error) = await Run(["auth", "status"], timeout ?? TimeSpan.FromSeconds(20));
        return output is null ? Unknown(error ?? "Couldn't ask Claude.") : Parse(output);
    }

    /// <summary>Open the browser sign-in and wait for it to finish (up to <paramref name="timeout"/>, 5 min). Returns
    /// the status afterwards: signed in when the person completed it, else why not.</summary>
    public static async Task<ClaudeAuth> SignIn(TimeSpan? timeout = null)
    {
        var (exit, _, error) = await Run(["auth", "login"], timeout ?? TimeSpan.FromMinutes(5));
        var after = await Check();
        if (after.SignedIn) return after;
        return after with { Text = error is not null ? $"Sign-in didn't finish: {error}" : exit is { } e && e != 0 ? $"Sign-in didn't finish (claude exited {e})." : after.Text };
    }

    /// <summary>Runs claude with these arguments: its exit code, stdout (null when it couldn't be started or ran past the
    /// timeout; then <c>error</c> says why) and the first line of what it wrote to stderr.</summary>
    static async Task<(int? Exit, string? Output, string? Error)> Run(string[] args, TimeSpan timeout)
    {
        var claude = AgentSession.FindClaude();
        if (claude is null) return (null, null, "Couldn't find claude. Set CLAUDE_PATH or put it on PATH.");
        Process? p = null;
        try
        {
            var psi = new ProcessStartInfo(claude)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            if (Haiku.Folder() is { } folder) psi.WorkingDirectory = folder;
            SharedConsole.Use(psi);
            p = Process.Start(psi)!;
            try { p.StandardInput.Close(); } catch (IOException) { }
            var (outTask, errTask) = Pipes.ReadBoth(p, "claude auth");
            try { await p.WaitForExitAsync().WaitAsync(timeout); }
            catch (TimeoutException)
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception) { }
                return (null, null, "Claude took too long to answer.");
            }
            var output = await outTask;
            var err = await errTask;
            var first = err.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            return (p.ExitCode, output, first);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return (null, null, $"Couldn't start Claude: {e.Message}");
        }
        finally { p?.Dispose(); }
    }
}
