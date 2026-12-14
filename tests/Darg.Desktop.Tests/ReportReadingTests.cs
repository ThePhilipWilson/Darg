using Darg.Core.Platform.Adapters;
using System.Collections.Concurrent;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0228: reading the reports folder held the window seconds at a time once it had hundreds of reports. Starting
/// work on a card with blockers opens only those blockers' reports, and the Reports list reads off the UI thread, opening
/// only the files that changed.</summary>
public class ReportReadingTests
{
    sealed class Opens : IDisposable
    {
        readonly string _folder;
        public readonly ConcurrentQueue<(string File, bool OnUi)> Seen = new();
        public Opens(string folder) { _folder = Path.GetFullPath(folder); ReportCache.Opened += Add; }
        void Add(string file)
        {
            if (Path.GetFullPath(file).StartsWith(_folder, StringComparison.OrdinalIgnoreCase))
                Seen.Enqueue((Path.GetFileName(file), Dispatcher.UIThread.CheckAccess()));
        }
        public void Clear() => Seen.Clear();
        public void Dispose() => ReportCache.Opened -= Add;
    }

    /// <summary>How long a command held the UI thread (WOR-0391): the longest wait, while it ran, for a probe posted to the
    /// UI thread from another thread every few ms, which is how long a click or a frame would have waited. With it, each
    /// section the UI thread ran and the thread's own CPU time, so a hold over the cap says whether Darg's code took it or
    /// the thread was kept waiting (a file read on a loaded drive, the machine busy).</summary>
    sealed class UiHold : IDisposable
    {
        readonly int _thread = Environment.CurrentManagedThreadId;
        readonly ConcurrentQueue<(string Path, double Ms)> _sections = new();
        readonly TimeSpan _cpuAt = ThreadCpu();
        readonly CancellationTokenSource _stop = new();
        TimeSpan _cpu;
        long _longestTicks;
        public double CpuMs => _cpu.TotalMilliseconds;
        public double LongestMs => TimeSpan.FromTicks(Interlocked.Read(ref _longestTicks)).TotalMilliseconds;

        public UiHold()
        {
            StallWatch.Shared.SectionTimed += Add;
            new Thread(Probe) { IsBackground = true, Name = "UiHold probe" }.Start();
        }

        void Probe()
        {
            while (!_stop.IsCancellationRequested)
            {
                var posted = System.Diagnostics.Stopwatch.StartNew();
                var ran = new ManualResetEventSlim();
                Dispatcher.UIThread.Post(() => { Note(posted.Elapsed); ran.Set(); }, DispatcherPriority.Send);
                // a probe the UI thread hasn't reached when the command ends still counts what it waited
                while (!ran.Wait(5)) { Note(posted.Elapsed); if (_stop.IsCancellationRequested) return; }
                Thread.Sleep(2);
            }
        }

        void Note(TimeSpan waited)
        {
            if (_stop.IsCancellationRequested) return;
            long was;
            while (waited.Ticks > (was = Interlocked.Read(ref _longestTicks)) && Interlocked.CompareExchange(ref _longestTicks, waited.Ticks, was) != was) { }
        }

        void Add(string path, double ms) { if (Environment.CurrentManagedThreadId == _thread) _sections.Enqueue((path, ms)); }
        public void Stop()
        {
            _cpu = ThreadCpu() - _cpuAt;
            _stop.Cancel();
            StallWatch.Shared.SectionTimed -= Add;
        }
        public void Dispose() { _stop.Cancel(); StallWatch.Shared.SectionTimed -= Add; }
        public override string ToString() => $"longest hold {LongestMs:0} ms; UI thread CPU {_cpu.TotalMilliseconds:0} ms; sections: " +
            string.Join("; ", _sections.Select(s => $"{s.Path} {s.Ms:0.#} ms"));

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool GetThreadTimes(IntPtr thread, out long created, out long exited, out long kernel, out long user);
        static TimeSpan ThreadCpu() => OperatingSystem.IsWindows() && GetThreadTimes(GetCurrentThread(), out _, out _, out var k, out var u)
            ? TimeSpan.FromTicks(k + u) : TimeSpan.Zero;
    }

    static void Write(string folder, string name, string card, DateTime at) =>
        File.WriteAllText(Path.Combine(folder, name), $"---\ncard: {card}\ntitle: {card} work\nagent: 0000000000\ncommits: \n" +
                                                     $"date: {at:yyyy-MM-dd HH:mm}\nread: true\n---\n\n## Asked\n\nIt.\n\n## Done\n\nDone.\n\n## Left\n\nNone\n");

    /// <summary>400 reports of cards no board here has, as a project that has run a while has.</summary>
    static void Fill(string folder)
    {
        Directory.CreateDirectory(folder);
        var archive = Directory.CreateDirectory(ReportArchive.Folder(folder)).FullName;
        for (var i = 0; i < 400; i++)
            Write(i % 5 == 0 ? archive : folder, $"202611{10 + i / 40:00}-{i % 24:00}{i % 60:00}-OLD-{i:0000}.md", $"OLD-{i:0000}", new DateTime(2026, 11, 10 + i / 40, i % 24, i % 60, 0));
    }

    [AvaloniaFact]
    public async Task Work_on_a_card_with_blockers_among_400_reports_opens_only_the_blockers_reports_on_the_UI_thread()
    {
        using var app = DargApp.Make();
        var scaffold = app.Card("the scaffold", "QA Ready");
        var api = app.Card("the API", "QA Ready");
        var phone = app.Card("pairing on the phone");
        var file = Path.Combine(app.BoardFolder, "items", phone.File);
        var text = File.ReadAllText(file).Replace("\r\n", "\n");
        var end = text.IndexOf('\n', text.IndexOf("- **Labels:**", StringComparison.Ordinal));
        File.WriteAllText(file, text.Insert(end, $"\n- **Blocked by:** {scaffold.Id}, {api.Id}"));
        await app.Start();

        var folder = app.Project.Reports!.Folder;
        Fill(folder);
        var older = $"{DateTime.Now.AddMinutes(-9):yyyyMMdd-HHmm}-{scaffold.Id}.md";
        Write(folder, older, scaffold.Id, DateTime.Now.AddMinutes(-9));
        var newest = Path.Combine(ReportArchive.Folder(folder), $"{DateTime.Now.AddMinutes(-5):yyyyMMdd-HHmm}-{scaffold.Id}-qa.md");
        Write(ReportArchive.Folder(folder), Path.GetFileName(newest), scaffold.Id, DateTime.Now.AddMinutes(-5));
        // the folder watcher's reload of all that has been and gone, off the UI thread
        await DargApp.Settle(600);
        await app.Project.Reports.ReloadAsync();

        using var opens = new Opens(folder);
        // a cold cache, as when the app has just started
        foreach (var f in Directory.GetFiles(folder, "*.md", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddSeconds(-30));
        opens.Clear();
        using var hold = new UiHold();
        var (_, heldMs) = await app.ApiTimed("work-on", new { project = "proj", card = phone.Id, force = true }, hold.Stop);
        await app.Until(() => app.Prompts().Any(p => p.Contains(phone.Id)), "the card agent's prompt");

        var prompt = app.Prompts().First(p => p.Contains(phone.Id));
        Assert.Contains($"- {scaffold.Id}: the scaffold (QA Ready, cleared). Its newest report: {Path.GetFullPath(newest).Replace('\\', '/')}", prompt);
        Assert.Contains($"- {api.Id}: the API (QA Ready, cleared). It has no report yet.", prompt);
        var onUi = opens.Seen.Where(o => o.OnUi).Select(o => o.File).Distinct().Order(StringComparer.Ordinal).ToList();
        // the blocker's reports and nothing else: before WOR-0228 every report in the folder and its archive was read here.
        // Not always both (WOR-0391): work-on awaits the card's move on the pool, and the Reports list's reload, set off by the
        // write times changed above, may have read the older one into the cache off the UI thread meanwhile
        Assert.Subset(new HashSet<string>([Path.GetFileName(newest), older]), onUi.ToHashSet());
        // WOR-0391: work-on moves the card on the pool and the boards are read in a pass off the UI thread, awaited by the
        // command, so its own time isn't how long it held the window: the probe's longest wait is. Before, the card's move and
        // a read of its board ran here, and that read waited 330 ms on a loaded drive (459 and 496 ms held, the UI thread's
        // own CPU under 100 ms of it). The Settle after the command isn't counted (WOR-0307); claude's Process.Start is off
        // the UI thread
        // WOR-0391: on a machine the suite itself calls loaded (commit over 85%, as test.ps1 waits for) the thread is kept waiting
        // by paging and scheduling, not by anything it does: 3.8 s held on 203 ms of its own CPU, in sections that read no
        // file (Agent.Model 729 ms). There the cap is on the thread's own CPU time, which a wait can't inflate (the read that
        // did, 330 ms in Board.Reload, is off the thread now); on a machine that isn't loaded, the wall time as before
        var loaded = MemoryCharge.Read() is > 85;
        var measured = loaded ? hold.CpuMs : hold.LongestMs;
        Assert.True(measured < 200, $"work-on held the UI {hold.LongestMs:0} ms (cap on {(loaded ? "its CPU " + hold.CpuMs.ToString("0") + " ms, machine loaded" : "wall time")}; the command took {heldMs} ms). {hold}");
    }

    [AvaloniaFact]
    public async Task The_reports_list_reads_off_the_UI_thread_and_opens_only_what_changed()
    {
        using var app = DargApp.Make();
        await app.Start();
        var reports = app.Project.Reports!;
        Fill(reports.Folder);
        await DargApp.Settle(600);
        await reports.ReloadAsync();
        Assert.Contains("320 reports", reports.Status);

        using var opens = new Opens(reports.Folder);
        Write(reports.Folder, "20261126-1000-NEW-0001.md", "NEW-0001", new DateTime(2026, 11, 26, 10, 0, 0));
        ReportStore.SetRead(Path.Combine(reports.Folder, "20261110-0101-OLD-0001.md"), false, DiskFileStore.Instance);
        await reports.ReloadAsync();

        Assert.Contains(reports.Reports, r => r.Report.Card == "NEW-0001");
        Assert.Contains("321 reports, 1 unread", reports.Status);
        Assert.Equal(["20261110-0101-OLD-0001.md", "20261126-1000-NEW-0001.md"], opens.Seen.Select(o => o.File).Distinct().Order(StringComparer.Ordinal));
        Assert.DoesNotContain(opens.Seen, o => o.OnUi);
    }
}
