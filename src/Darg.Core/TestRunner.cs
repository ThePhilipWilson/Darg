using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Darg.Core.Platform;


public enum TestRunState { Running, Paused, Passed, Failed, Cancelled }
public enum TestStatus { Pending, Running, Passed, Failed, Skipped, Cancelled }

public sealed record TestTarget(string Name, string Command);

public sealed record TestRunRequest(string Project, string Origin, string Reason, IReadOnlyList<TestTarget> Targets, string? WorkingFolder = null);

public static partial class TestOutput
{
    public enum Kind { None, Passed, Failed, Skipped, Summary, Total }

    public readonly record struct Line(Kind Kind, string Name = "", int Passed = 0, int Failed = 0, int Skipped = 0, int Total = 0);

    [GeneratedRegex(@"^\s*(?<k>Passed|Failed|Skipped)\s+(?<n>[^\s!].*?)(\s+\[[^\]]*\])?\s*$")]
    private static partial Regex One();

    [GeneratedRegex(@"(?:Passed|Failed)!\s*-\s*Failed:\s*(?<f>\d+),\s*Passed:\s*(?<p>\d+),\s*Skipped:\s*(?<s>\d+),\s*Total:\s*(?<t>\d+)")]
    private static partial Regex Sum();

    [GeneratedRegex(@"^\s*Total tests:\s*(?<t>\d+)")]
    private static partial Regex Tot();

    public static Line Parse(string line)
    {
        if (Sum().Match(line) is { Success: true } s)
            return new(Kind.Summary, "", int.Parse(s.Groups["p"].Value, CultureInfo.InvariantCulture), int.Parse(s.Groups["f"].Value, CultureInfo.InvariantCulture), int.Parse(s.Groups["s"].Value, CultureInfo.InvariantCulture), int.Parse(s.Groups["t"].Value, CultureInfo.InvariantCulture));
        if (Tot().Match(line) is { Success: true } t) return new(Kind.Total, Total: int.Parse(t.Groups["t"].Value, CultureInfo.InvariantCulture));
        if (One().Match(line) is { Success: true } m)
            return new(m.Groups["k"].Value switch { "Passed" => Kind.Passed, "Failed" => Kind.Failed, _ => Kind.Skipped }, m.Groups["n"].Value.Trim());
        return new(Kind.None);
    }
}

public sealed class TestItem(string name, string command)
{
    public const int LogCap = 5000;
    readonly object _gate = new();
    readonly List<string> _log = [];
    readonly List<string> _failedNames = [];
    internal IRunningProcess? Process;
    int _seen;

    public string Name { get; } = name;
    public string Command { get; } = command;
    public TestStatus Status { get; internal set; } = TestStatus.Pending;
    public int Passed { get; private set; }
    public int Failed { get; private set; }
    public int Skipped { get; private set; }
    public int Total { get; private set; }
    public int ExitCode { get; internal set; }
    public DateTime? Started { get; internal set; }
    public DateTime? Ended { get; internal set; }
    public bool SkipRequested { get; internal set; }
    public int Done => Passed + Failed + Skipped;
    public bool IsFinished => Status is TestStatus.Passed or TestStatus.Failed or TestStatus.Skipped or TestStatus.Cancelled;
    public IReadOnlyList<string> FailedNames { get { lock (_gate) return [.. _failedNames]; } }
    public IReadOnlyList<string> Log { get { lock (_gate) return [.. _log]; } }

    public double? Fraction => IsFinished ? 1 : Total > 0 ? Math.Min(1.0, (double)Done / Total) : null;

    internal void Add(string line)
    {
        lock (_gate)
        {
            _log.Add(line);
            if (_log.Count > LogCap) _log.RemoveRange(0, _log.Count - LogCap);
            var parsed = TestOutput.Parse(line);
            switch (parsed.Kind)
            {
                case TestOutput.Kind.Passed: Passed++; _seen++; break;
                case TestOutput.Kind.Failed: Failed++; _seen++; _failedNames.Add(parsed.Name); break;
                case TestOutput.Kind.Skipped: Skipped++; _seen++; break;
                case TestOutput.Kind.Total: Total = parsed.Total; break;
                case TestOutput.Kind.Summary:
                    if (_seen == 0) { Passed = parsed.Passed; Failed = parsed.Failed; Skipped = parsed.Skipped; }
                    Total = parsed.Total;
                    break;
            }
        }
    }

    internal TestItem Fresh() => new(Name, Command);
}

public sealed class RunToken
{
    readonly TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool _cancelled;
    public bool IsCancellationRequested => _cancelled;
    public Task Signal => _signal.Task;
    public void Cancel() { _cancelled = true; _signal.TrySetResult(); }
}

public sealed class TestRun
{
    readonly object _gate = new();
    TaskCompletionSource? _resume;
    internal readonly object Sync = new();
    internal RunToken Token = new();
    internal int Generation;

    public TestRun(int number, TestRunRequest request, DateTime started)
    {
        Number = number;
        Request = request;
        Started = started;
        Items = [.. request.Targets.Select(t => new TestItem(t.Name, t.Command))];
    }

    public int Number { get; }
    public string Id => $"T{Number}";
    public TestRunRequest Request { get; }
    public string Origin => Request.Origin;
    public string Reason => Request.Reason;
    public DateTime Started { get; internal set; }
    public DateTime? Ended { get; internal set; }
    public TestRunState State { get; internal set; } = TestRunState.Running;
    public int Attempt { get; internal set; } = 1;
    public bool Watched { get; internal init; }
    public IReadOnlyList<TestItem> Items { get; internal set; }
    public Task Completion { get; internal set; } = Task.CompletedTask;
    public bool IsActive => State is TestRunState.Running or TestRunState.Paused;
    public bool IsPaused => State == TestRunState.Paused;

    public int Passed => Items.Sum(i => i.Passed);
    public int Failed => Items.Sum(i => i.Failed);
    public int Skipped => Items.Sum(i => i.Skipped);
    public int FinishedItems => Items.Count(i => i.IsFinished);

    public double Fraction
    {
        get
        {
            var items = Items;
            if (items.Count == 0) return 1;
            return Math.Min(1.0, items.Sum(i => i.IsFinished ? 1.0 : i.Status == TestStatus.Running ? i.Fraction ?? 0 : 0) / items.Count);
        }
    }

    internal bool Pause()
    {
        lock (_gate)
        {
            if (State != TestRunState.Running) return false;
            State = TestRunState.Paused;
            _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return true;
        }
    }

    internal bool Resume()
    {
        lock (_gate)
        {
            if (State != TestRunState.Paused) return false;
            State = TestRunState.Running;
            _resume?.TrySetResult();
            _resume = null;
            return true;
        }
    }

    internal Task WaitWhilePaused() { lock (_gate) return _resume?.Task ?? Task.CompletedTask; }

    internal void Release() { lock (_gate) { _resume?.TrySetResult(); _resume = null; } }
}

public sealed record TestRunRecord(string Id, string Project, string Origin, string Reason, DateTime Started, DateTime Ended, string State, int Attempt, IReadOnlyList<TestItemRecord> Items)
{
    public int Passed => Items.Sum(i => i.Passed);
    public int Failed => Items.Sum(i => i.Failed);
}

public sealed record TestItemRecord(string Name, string Command, string Status, int Passed, int Failed, int Skipped, IReadOnlyList<string> FailedNames, IReadOnlyList<string> Log);

public sealed class TestRunHistory(IFileStore files, string file)
{
    public const int Keep = 50;
    public const int LogLines = 200;
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    readonly object _gate = new();

    public IReadOnlyList<TestRunRecord> Load()
    {
        lock (_gate)
        {
            try { return files.Exists(file) ? JsonSerializer.Deserialize<List<TestRunRecord>>(files.ReadAllText(file)) ?? [] : []; }
            catch (Exception e) when (e is JsonException or IOException) { return []; }
        }
    }

    public IReadOnlyList<TestRunRecord> Add(TestRunRecord record)
    {
        lock (_gate)
        {
            List<TestRunRecord> all;
            try { all = files.Exists(file) ? JsonSerializer.Deserialize<List<TestRunRecord>>(files.ReadAllText(file)) ?? [] : []; }
            catch (Exception e) when (e is JsonException or IOException) { all = []; }
            all.Insert(0, record);
            if (all.Count > Keep) all.RemoveRange(Keep, all.Count - Keep);
            try
            {
                if (Path.GetDirectoryName(file) is { Length: > 0 } dir) files.CreateDirectory(dir);
                files.WriteAllText(file, JsonSerializer.Serialize(all, Options));
            }
            catch (IOException) { }
            return all;
        }
    }
}

public sealed partial class TestRunner(IProcessStarter starter, TimeProvider clock, TestRunHistory? history = null)
{
    readonly object _gate = new();
    readonly List<TestRun> _runs = [];
    int _next = 1;
    bool _numbered;

    public event Action<TestRun>? Changed;
    public event Action<TestRunRecord>? Recorded;

    public IReadOnlyList<TestRun> Runs { get { lock (_gate) return [.. _runs]; } }
    public TestRun? Find(string id) => Runs.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
    public IReadOnlyList<TestRunRecord> Past => history?.Load() ?? [];

    DateTime Now => clock.GetUtcNow().UtcDateTime;

    public TestRun Start(TestRunRequest request)
    {
        if (request.Targets.Count == 0) throw new InvalidOperationException("Nothing to run: give at least one command.");
        if (request.Targets.FirstOrDefault(t => string.IsNullOrWhiteSpace(t.Command)) is { } blank)
            throw new InvalidOperationException($"{blank.Name} has no command.");
        TestRun run;
        lock (_gate)
        {
            if (!_numbered)
            {
                _numbered = true;
                _next = Math.Max(_next, NumberAfter(history?.Load() ?? []));
            }
            run = new TestRun(_next++, request, Now);
            _runs.Insert(0, run);
        }
        Launch(run);
        return run;
    }

    static int NumberAfter(IReadOnlyList<TestRunRecord> past) =>
        past.Select(r => r.Id.Length > 1 && r.Id[0] == 'T' && int.TryParse(r.Id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).DefaultIfEmpty(0).Max() + 1;

    void Launch(TestRun run)
    {
        int gen;
        RunToken ct;
        IReadOnlyList<TestItem> items;
        lock (run.Sync) { gen = run.Generation; ct = run.Token; items = run.Items; }
        run.Completion = Task.Run(() => Loop(run, gen, items, ct));
        Raise(run);
    }

    async Task Loop(TestRun run, int gen, IReadOnlyList<TestItem> items, RunToken ct)
    {
        foreach (var item in items)
        {
            while (!ct.IsCancellationRequested && run.WaitWhilePaused() is { IsCompleted: false } wait)
                await Task.WhenAny(wait, ct.Signal).ConfigureAwait(false);
            if (ct.IsCancellationRequested) break;
            if (item.IsFinished) continue;
            await RunItem(run, item, ct).ConfigureAwait(false);
            Raise(run);
        }
        if (Superseded(run, gen)) return;
        Finish(run, ct.IsCancellationRequested);
    }

    static bool Superseded(TestRun run, int gen) { lock (run.Sync) return run.Generation != gen; }

    void Finish(TestRun run, bool cancelled)
    {
        run.Release();
        foreach (var i in run.Items) if (!i.IsFinished) i.Status = TestStatus.Cancelled;
        run.Ended = Now;
        run.State = cancelled ? TestRunState.Cancelled : run.Items.Any(i => i.Status == TestStatus.Failed) ? TestRunState.Failed : TestRunState.Passed;
        var record = Record(run);
        if (history is not null) history.Add(record);
        Raise(run);
        Recorded?.Invoke(record);
    }

    async Task RunItem(TestRun run, TestItem item, RunToken ct)
    {
        var windows = OperatingSystem.IsWindows();
        var spec = windows
            ? new ProcessSpec("cmd.exe", RawArgs: "/c " + item.Command, Hidden: true, WorkingFolder: run.Request.WorkingFolder, Stdin: true)
            : new ProcessSpec("/bin/sh", ["-c", item.Command], Hidden: true, WorkingFolder: run.Request.WorkingFolder, Stdin: true);
        IRunningProcess p;
        try { p = starter.Start(spec); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            item.Add($"Couldn't start: {e.Message}");
            item.Started = item.Ended = Now;
            item.Status = TestStatus.Failed;
            return;
        }
        item.Process = p;
        item.Started = Now;
        item.Status = TestStatus.Running;
        Raise(run);
        if (ct.IsCancellationRequested) p.Kill(entireTree: true);
        try { p.Input.Close(); } catch (IOException) { }
        var output = Pipes.ReadLines(p.Output, l => { item.Add(l); Raise(run); }, "test out");
        var errors = Pipes.ReadLines(p.Error, l => { item.Add(l); Raise(run); }, "test err");
        await p.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(output, errors).ConfigureAwait(false);
        item.ExitCode = p.ExitCode;
        item.Ended = Now;
        item.Status = item.SkipRequested ? TestStatus.Skipped
            : ct.IsCancellationRequested ? TestStatus.Cancelled
            : p.ExitCode == 0 && item.Failed == 0 ? TestStatus.Passed : TestStatus.Failed;
        item.Process = null;
        p.Dispose();
    }

    [GeneratedRegex(@"(?<![\w-])(dotnet\s+(?:\S+\s+)*?test\b|pytest\b|python3?\s+-m\s+(?:pytest|unittest)\b|(?:npm|yarn|pnpm)\s+(?:run\s+)?test\b|cargo\s+test\b|go\s+test\b|(?:[\w./\\:-]*[/\\])?test\.(?:ps1|sh|bat|cmd)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TestCommand();

    public static bool IsTestCommand(string? command) => !string.IsNullOrWhiteSpace(command) && TestCommand().IsMatch(command);

    public TestRun Watch(TestRunRequest request)
    {
        TestRun run;
        lock (_gate)
        {
            if (!_numbered)
            {
                _numbered = true;
                _next = Math.Max(_next, NumberAfter(history?.Load() ?? []));
            }
            run = new TestRun(_next++, request, Now) { Watched = true };
            _runs.Insert(0, run);
        }
        foreach (var i in run.Items) { i.Status = TestStatus.Running; i.Started = Now; }
        Raise(run);
        return run;
    }

    public void Feed(TestRun run, string text)
    {
        if (!run.Watched || !run.IsActive || run.Items.Count == 0) return;
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries)) run.Items[0].Add(line);
        Raise(run);
    }

    public void Settle(TestRun run, bool failed)
    {
        if (!run.Watched || !run.IsActive) return;
        foreach (var i in run.Items)
        {
            i.Ended = Now;
            i.Status = failed || i.Failed > 0 ? TestStatus.Failed : TestStatus.Passed;
        }
        Finish(run, cancelled: false);
    }

    public bool Pause(TestRun run) { if (run.Watched) return false; var ok = run.Pause(); if (ok) Raise(run); return ok; }
    public bool Resume(TestRun run) { var ok = run.Resume(); if (ok) Raise(run); return ok; }

    public bool Skip(TestRun run, TestItem item)
    {
        if (run.Watched) return false;
        if (!run.IsActive || item.IsFinished || !run.Items.Contains(item)) return false;
        item.SkipRequested = true;
        if (item.Status == TestStatus.Pending) { item.Status = TestStatus.Skipped; item.Started = item.Ended = Now; }
        else item.Process?.Kill(entireTree: true);
        Raise(run);
        return true;
    }

    public bool Cancel(TestRun run)
    {
        if (!run.IsActive) return false;
        if (run.Watched) { Finish(run, cancelled: true); return true; }
        run.Token.Cancel();
        run.Release();
        foreach (var i in run.Items) i.Process?.Kill(entireTree: true);
        return true;
    }

    public bool Restart(TestRun run)
    {
        RunToken old;
        IReadOnlyList<TestItem> oldItems;
        lock (run.Sync)
        {
            old = run.Token;
            oldItems = run.Items;
            run.Generation++;
            run.Token = new RunToken();
            run.Items = [.. oldItems.Select(i => i.Fresh())];
            run.Attempt++;
            run.Started = Now;
            run.Ended = null;
            run.State = TestRunState.Running;
        }
        old.Cancel();
        run.Release();
        foreach (var i in oldItems) i.Process?.Kill(entireTree: true);
        Launch(run);
        return true;
    }
    public TestRun RerunFailed(TestRun run)
    {
        var failed = run.Items.Where(i => i.Status == TestStatus.Failed).Select(i => new TestTarget(i.Name, i.Command)).ToList();
        return Start(RerunRequest(run.Request, run.Id, failed));
    }

    public TestRun RerunFailed(TestRunRecord record) =>
        Start(RerunRequest(new TestRunRequest(record.Project, record.Origin, record.Reason, []), record.Id,
            [.. record.Items.Where(i => i.Status == nameof(TestStatus.Failed)).Select(i => new TestTarget(i.Name, i.Command))]));

    static TestRunRequest RerunRequest(TestRunRequest source, string id, List<TestTarget> failed)
    {
        if (failed.Count == 0) throw new InvalidOperationException($"{id} has no failed targets to run again.");
        return source with { Origin = $"Rerun of {id}", Reason = $"Failed targets of {id}: {source.Reason}".TrimEnd(' ', ':'), Targets = failed };
    }

    public static TestRunRecord Record(TestRun run) => new(run.Id, run.Request.Project, run.Origin, run.Reason, run.Started, run.Ended ?? run.Started, run.State.ToString(), run.Attempt,
        [.. run.Items.Select(i => new TestItemRecord(i.Name, i.Command, i.Status.ToString(), i.Passed, i.Failed, i.Skipped, i.FailedNames,
            [.. i.Log.Skip(Math.Max(0, i.Log.Count - TestRunHistory.LogLines))]))]);

    void Raise(TestRun run) => Changed?.Invoke(run);
}
