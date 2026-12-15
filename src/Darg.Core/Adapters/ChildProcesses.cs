using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Darg.Core.Platform;

/// <summary>Makes every process Darg starts (agents, terminals and their children) end when
/// Darg ends, however it ends: closed, killed or crashed. Without it a killed Darg leaves
/// its agents running headless, still editing files.
///
/// Windows: Darg puts itself in a job object set to kill on close. Children join the job
/// automatically, and when Darg's process goes, the last handle to the job goes with it and
/// Windows ends everything in it. Elsewhere this does nothing yet; there AgentSession's disposal on a
/// normal exit is what stops agents.</summary>
public static class ChildProcesses
{
    static IntPtr _job;

    public static void TieToThisProcess()
    {
        if (!OperatingSystem.IsWindows() || _job != IntPtr.Zero) return;
        var job = KillOnCloseJob(breakawayOk: true); // only StartOutsideJob asks to break away
        if (!AssignProcessToJobObject(job, GetCurrentProcess())) throw new Win32Exception();
        _job = job; // held for the life of the process; never closed by hand
    }

    /// <summary>A process and everything it goes on to start, ended together by <see cref="ProcessGroup.Dispose"/>.
    /// Killing a process tree by parent ids misses what an intermediate (npm, cmd) has already let go of:
    /// a stopped dev server left its node running. A job doesn't. Elsewhere it is a plain tree kill.
    ///
    /// A job misses some too (WOR-0170): what the Microsoft Store's PowerShell (pwsh from WindowsApps, the one agents'
    /// PowerShell tool runs here) starts goes into its package's job, not the caller's. So the group also watches (see
    /// <see cref="Every"/>) and ends what it saw that is still running.</summary>
    /// <param name="allowBreakaway">Let a child that asks to (CREATE_BREAKAWAY_FROM_JOB) leave, as Darg's own job does:
    /// without it such a start fails outright.</param>
    public static ProcessGroup Group(System.Diagnostics.Process started, bool allowBreakaway = false)
    {
        var job = IntPtr.Zero;
        if (OperatingSystem.IsWindows())
            try
            {
                job = KillOnCloseJob(allowBreakaway);
                if (!AssignProcessToJobObject(job, started.Handle)) { CloseHandle(job); job = IntPtr.Zero; }
            }
            catch (Exception) { job = IntPtr.Zero; }
        return new ProcessGroup(started, job, null);
    }

    /// <summary>Watches what a process starts and, on Dispose, ends what is still running of it whose exe name
    /// <paramref name="ends"/> picks, with whatever those started; the process itself and the rest are left alone. An agent
    /// session's (WOR-0170): the copies of Darg and the emulators an agent left running go when it does, but not a daemon
    /// its tools started for every session to share (claude-draw, Forge), which a job would end too. Windows only.
    ///
    /// The watching misses a program Git Bash runs as a pipeline stage (WOR-0312): bash forks a copy of itself that execs
    /// the program, and that copy's Windows process exits as the program starts, usually before a look has seen it, so
    /// the program's parent id names nobody (and a tree kill, Claude Code's included, misses it too). A Monitor's
    /// `tail -f log | grep` outlived its agent by 15 hours that way. So the process is also put in a job of its own that
    /// only says who belongs (no limits, never ended as a whole, and breaking away refused, which is the fix: Cygwin
    /// leaves any job that allows it, see <see cref="MembershipJob"/>): Windows keeps a process in its creator's job
    /// whatever becomes of the creator, and Dispose ends the members <paramref name="ends"/> picks too.</summary>
    public static ProcessGroup Leftovers(System.Diagnostics.Process started, Func<string, bool> ends)
    {
        var g = new ProcessGroup(started, IntPtr.Zero, ends);
        if (OperatingSystem.IsWindows())
            try
            {
                var job = MembershipJob();
                if (AssignProcessToJobObject(job, started.Handle)) g.Members = job;
                else CloseHandle(job);
            }
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"ChildProcesses: {swallowed.Message}"); } // a job refused: the watching still covers what it sees
        return g;
    }

    /// <summary>How often groups look for new descendants: often enough to see a shell that lives a moment
    /// (Store pwsh takes longer than this to start) before it lets go of what it started. Each look notes every process
    /// whose parent was seen before (by id and start time, so a reused id isn't taken for it), so what a shell started
    /// is known once the shell has gone.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMilliseconds(300);

    /// <summary>How often a live <see cref="Leftovers"/> group looks through its membership job for a stray (WOR-0330): a
    /// Git Bash pipeline stage whose bash has gone while the session runs on. When a Monitor expires or is stopped, Claude
    /// Code kills its bash, but the exec'd `tail -F | grep` stages have no Windows parent to be reached through, so a pair
    /// lived on per Monitor until the session ended. A stray is ended only when it is a member of the job that
    /// <see cref="Leftovers"/>' <c>ends</c> picks, its Windows parent is gone and Git Bash's own process table
    /// (<c>ps -e</c>, beside the program's exe) gives it a cygwin parent that isn't running: a stage whose bash still runs
    /// is that bash's, and a program started straight from a Windows process (no cygwin parent) keeps its live Windows
    /// one. Each look runs ps once per Git install, and only when some group has a member that could be one.</summary>
    public static readonly TimeSpan StrayEvery = TimeSpan.FromMinutes(3);

    public sealed class ProcessGroup : IDisposable
    {
        readonly System.Diagnostics.Process _process;
        readonly int _root; // its id, kept: a Process disposed meanwhile can't say
        IntPtr _job;
        readonly Func<string, bool>? _ends; // null: end everything (and the process)
        // the process and every descendant seen, by id: its start time (UTC file time), parent and exe name
        readonly Dictionary<int, (long Start, int Parent, string Name)> _seen = [];
        // how many looks running a seen process has been missing: one gone a while is forgotten, so _seen stays small
        // over an agent's thousands of git calls (a while: what it started is noted in the meantime, its id is known)
        readonly Dictionary<int, int> _missing = [];
        const int ForgetAfter = 20;
        bool _disposed;
        /// <summary>A job that only records who belongs (see <see cref="Leftovers"/>); never terminated.</summary>
        internal IntPtr Members;
        /// <summary>How often this group looks for strays (<see cref="ChildProcesses.StrayEvery"/>); tests shorten it.</summary>
        internal TimeSpan StrayEvery = ChildProcesses.StrayEvery;
        internal DateTime NextStrayLook = DateTime.UtcNow + ChildProcesses.StrayEvery;
        /// <summary>The snapshot <see cref="Dispose"/> reads; a test plays one that failed (WOR-0417).</summary>
        internal Func<IReadOnlyList<(int Id, int Parent, string Name)>> Snap = Snapshot;
        /// <summary>Puts a process into the membership job (tests: one the watching never links to the root).</summary>
        internal bool Adopt(System.Diagnostics.Process p) => Members != IntPtr.Zero && AssignProcessToJobObject(Members, p.Handle);

        internal ProcessGroup(System.Diagnostics.Process process, IntPtr job, Func<string, bool>? ends)
        {
            _process = process;
            _job = job;
            _ends = ends;
            _root = process.Id;
            if (!OperatingSystem.IsWindows()) return;
            if (StartTime(_root) is { } t) _seen[_root] = (t, 0, "");
            Watch.Add(this);
        }

        internal int Root => _root;
        /// <summary>Whether the watching has learnt this process belongs (tests).</summary>
        internal bool Knows(int id) { lock (_seen) return _seen.ContainsKey(id); }
        internal bool Ends(string name) => _ends is not null && _ends(name);
        internal bool LooksForStrays => _ends is not null && Members != IntPtr.Zero;

        /// <summary>The ids in the membership job now (none once disposed, or with no job).</summary>
        internal IReadOnlyList<int> MemberIds()
        {
            lock (_seen) return _disposed || Members == IntPtr.Zero ? [] : JobMembers(Members);
        }

        ulong? _mark; // what Quiet last read

        /// <summary>Nothing the group has seen can have started a process since the last call, so the look can be skipped
        /// (WOR-0333: a snapshot of the machine's processes costs about 12 ms of CPU with 450 running, every
        /// <see cref="Every"/>, and Fettle's spare session alone kept that going in an idle Darg, 0.04 of a core, and every
        /// live session in real use). Quiet when all of these read as at the last call: how many processes have ever been
        /// in <see cref="Members"/> (Windows puts every process a member starts in the job too); the handle count of each
        /// seen process in that job (one started some other way, as a Store app's alias does, leaves its parent holding a
        /// handle to it, and an idle claude's count stays put where its CPU cycles never do); the CPU cycles of each seen
        /// process outside it (a Store pwsh: starting a process takes running, and Windows counts cycles exactly); and which
        /// of them are still running. Without a job every seen process is read by its cycles.</summary>
        internal bool Quiet()
        {
            lock (_seen)
            {
                if (_disposed) return true;
                var mark = Mark();
                var quiet = _mark == mark;
                _mark = mark;
                return quiet;
            }
        }

        /// <summary>What <see cref="Quiet"/> compares: a number mixed from those readings, the same while none changes.</summary>
        internal ulong Mark()
        {
            ulong mark = 17;
            void Mix(ulong v) => mark = (mark ^ v) * 0x100000001B3UL;
            lock (_seen)
            {
                var members = Members;
                if (members != IntPtr.Zero) Mix(JobTotal(members));
                Mix((ulong)_seen.Count);
                foreach (var id in _seen.Keys)
                {
                    Mix((ulong)id);
                    var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, id);
                    if (h == IntPtr.Zero) { Mix(0xDEAD); continue; } // gone (or out of reach): a mark of its own
                    try
                    {
                        if (members != IntPtr.Zero && IsProcessInJob(h, members, out var inJob) && inJob)
                            Mix(GetProcessHandleCount(h, out var handles) ? handles : 0xBAD);
                        else Mix(QueryProcessCycleTime(h, out var cycles) ? cycles : 0xBAD);
                        Mix(GetExitCodeProcess(h, out var code) && code == STILL_ACTIVE ? 1UL : 2UL);
                    }
                    finally { CloseHandle(h); }
                }
                return mark;
            }
        }

        internal void Learn(IReadOnlyList<(int Id, int Parent, string Name)> snapshot)
        {
            lock (_seen)
            {
                // an empty snapshot is one that failed (WOR-0348): read as "nothing running" it would count every seen
                // process missing, and after ForgetAfter of them forget what the session started
                if (_disposed || _seen.Count == 0 || snapshot.Count == 0) return;
                for (var grew = true; grew;)
                {
                    grew = false;
                    foreach (var (id, parent, name) in snapshot)
                    {
                        if (_seen.ContainsKey(id) || !_seen.TryGetValue(parent, out var p)) continue;
                        // a child starts after its parent; one that didn't has a parent id that was reused
                        if (StartTime(id) is not { } start || start < p.Start) continue;
                        _seen[id] = (start, parent, name);
                        grew = true;
                    }
                }
                var running = snapshot.Select(s => s.Id).ToHashSet();
                foreach (var id in _seen.Keys.ToList())
                {
                    if (id == _root) continue;
                    if (running.Contains(id)) { _missing.Remove(id); continue; }
                    var n = _missing.GetValueOrDefault(id) + 1;
                    if (n < ForgetAfter) _missing[id] = n;
                    else { _missing.Remove(id); _seen.Remove(id); }
                }
            }
        }

        public void Dispose()
        {
            if (OperatingSystem.IsWindows())
            {
                Watch.Remove(this);
                Learn(Snap()); // a last look, for what started since the last
            }
            if (_job != IntPtr.Zero) { TerminateJobObject(_job, 1); CloseHandle(_job); _job = IntPtr.Zero; }
            if (Members != IntPtr.Zero)
            {
                // what the watching never linked to the process (an orphaned pipeline stage) is still in its job
                List<int> ids;
                lock (_seen) // a stray look may be reading it
                {
                    ids = JobMembers(Members);
                    CloseHandle(Members);
                    Members = IntPtr.Zero;
                }
                if (ids.Count > 0)
                {
                    // WOR-0417: each member is judged by what its own handle says (start time, exe name), the snapshot
                    // only giving its parent: on a machine short of commit the snapshot can come back empty even after
                    // its retries, and a member it didn't list was dropped here, so an orphaned tail -f outlived its session
                    var now = new Dictionary<int, (int Id, int Parent, string Name)>();
                    foreach (var s in Snap()) now[s.Id] = s;
                    lock (_seen)
                        foreach (var id in ids)
                        {
                            if (id == _root || _seen.ContainsKey(id)) continue;
                            if (StartTime(id) is not { } start) continue; // not running any more
                            var name = now.TryGetValue(id, out var s) ? s.Name : ImagePath(id) is { } exe ? Path.GetFileName(exe) : null;
                            if (name is null) continue; // nothing says what it is, so nothing says to end it
                            _seen[id] = (start, now.TryGetValue(id, out s) ? s.Parent : 0, name);
                        }
                }
            }
            if (_ends is null) try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch (Exception swallowed) when (swallowed is System.InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException or System.IO.IOException) { }
            Dictionary<int, (long Start, int Parent, string Name)> seen;
            lock (_seen) { _disposed = true; seen = new(_seen); _seen.Clear(); }
            HashSet<int> chosen = _ends is null ? [.. seen.Keys] : [.. seen.Where(s => s.Key != _root && _ends(s.Value.Name)).Select(s => s.Key)];
            for (var grew = _ends is not null; grew;) // and what those started
            {
                grew = false;
                foreach (var (id, s) in seen)
                    if (!chosen.Contains(id) && chosen.Contains(s.Parent)) { chosen.Add(id); grew = true; }
            }
            foreach (var id in chosen) End(id, seen[id].Start);
        }
    }

    /// <summary>The one timer every live group shares: a snapshot of the processes each <see cref="Every"/>.</summary>
    static class Watch
    {
        static readonly List<ProcessGroup> Groups = [];
        static Thread? _thread;

        // WOR-0385: a thread of its own, not a System.Threading.Timer: on a loaded machine (a whole unit suite beside
        // other agents' suites) the pool is starved, a timer callback and the Task.Run for a look wait for a pool thread,
        // and an expired Monitor's tail -f went 30 s with no look at all
        public static void Add(ProcessGroup g)
        {
            lock (Groups)
            {
                Groups.Add(g);
                if (_thread is null)
                {
                    _thread = new Thread(Loop) { IsBackground = true, Name = "ChildProcesses watch" };
                    _thread.Start();
                }
                Monitor.PulseAll(Groups);
            }
        }

        public static void Remove(ProcessGroup g)
        {
            lock (Groups) Groups.Remove(g);
        }

        static void Loop()
        {
            while (true)
            {
                lock (Groups) while (Groups.Count == 0) Monitor.Wait(Groups);
                Tick();
                Thread.Sleep(Every);
            }
        }

        static void Tick()
        {
            try
            {
                ProcessGroup[] groups;
                lock (Groups) groups = [.. Groups];
                // a group none of whose processes ran has started nothing, so it needs no look, unless its look for strays
                // is due (WOR-0330: an expired Monitor's tail -f sits still, so its group reads as quiet)
                var at = DateTime.UtcNow;
                groups = [.. groups.Where(g => !g.Quiet() || (g.LooksForStrays && at >= g.NextStrayLook))];
                if (groups.Length == 0) return;
                var snapshot = Snapshot();
                foreach (var g in groups) g.Learn(snapshot);
                if (Volatile.Read(ref _looking) == 0)
                {
                    var now = DateTime.UtcNow;
                    var due = groups.Where(g => g.LooksForStrays && now >= g.NextStrayLook).ToList();
                    if (due.Count > 0 && Interlocked.Exchange(ref _looking, 1) == 0)
                    {
                        foreach (var g in due) g.NextStrayLook = now + g.StrayEvery;
                        // off the timer: ps takes a moment, and the timer's next ticks must not wait for it
                        new Thread(() =>
                        {
                            try { EndStrays(due, snapshot); }
                            catch (Exception e) { StrayLooked?.Invoke($"look threw {e.GetType().Name}: {e.Message}"); }
                            finally { Volatile.Write(ref _looking, 0); }
                        }) { IsBackground = true, Name = "ChildProcesses stray look" }.Start();
                    }
                }
            }
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"ChildProcesses: {swallowed.Message}"); } // a timer thread throwing would end the app; the next tick tries again
        }

        static int _looking; // a stray look is running
    }

    /// <summary>Ends each stray (see <see cref="StrayEvery"/>) in the groups' membership jobs. Returns the ids ended.</summary>
    internal static List<int> EndStrays(IReadOnlyList<ProcessGroup> groups, IReadOnlyList<(int Id, int Parent, string Name)> snapshot)
    {
        var byId = new Dictionary<int, (int Parent, string Name)>();
        foreach (var (id, parent, name) in snapshot) byId[id] = (parent, name);
        // members the group would end whose Windows parent is gone: every pipeline stage, live or not, until ps says
        var maybe = new List<(int Id, long Start, string Exe)>();
        foreach (var g in groups)
            foreach (var id in g.MemberIds())
            {
                if (id == g.Root || !byId.TryGetValue(id, out var s) || !g.Ends(s.Name) || StartTime(id) is not { } start) continue;
                if (StartTime(s.Parent) is { } parentStart && parentStart <= start) continue; // its Windows parent runs
                if (ImagePath(id) is { } exe) maybe.Add((id, start, exe));
            }
        var ended = new List<int>();
        if (maybe.Count == 0) StrayLooked?.Invoke($"no candidates among {groups.Sum(g => g.MemberIds().Count())} members");
        foreach (var install in maybe.GroupBy(m => Path.GetDirectoryName(m.Exe) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var ps = Path.Combine(install.Key, "ps.exe");
            if (!File.Exists(ps)) continue; // not Git Bash's
            var ids = install.Select(m => m.Id).ToList();
            var orphans = ReadOrphans(ps, ids);
            // WOR-0375: a reading that comes back short says a live stage's bash has gone, and ending it kills a Monitor
            // that still runs; so a stray is ended only when a second reading, a moment later, says so too
            if (orphans.Count > 0)
            {
                Thread.Sleep(ConfirmAfter);
                var again = ReadOrphans(ps, ids);
                orphans = [.. orphans.Where(again.Contains)];
            }
            foreach (var id in orphans)
            {
                End(id, install.First(m => m.Id == id).Start);
                ended.Add(id);
            }
        }
        return ended;
    }

    /// <summary>How long after a stray look finds orphans it reads again before ending any (WOR-0375).</summary>
    internal static TimeSpan ConfirmAfter = TimeSpan.FromSeconds(1);

    /// <summary>What each stray look read and decided (tests).</summary>
    internal static Action<string>? StrayLooked;

    /// <summary>Changes a stray look's reading (ps's table, the ids running) before it is judged: tests play a short one.</summary>
    internal static Func<string, ISet<int>, (string Table, ISet<int> Running)>? Reading;

    /// <summary>Of <paramref name="ids"/>, those one reading (ps, then a snapshot) calls orphans; none when either reading
    /// failed (WOR-0375): ps failing, or a snapshot coming back empty, which as "nothing running" would make every
    /// stage's bash gone.</summary>
    static List<int> ReadOrphans(string ps, IReadOnlyList<int> ids)
    {
        if (RunPs(ps) is not { } table) { StrayLooked?.Invoke("ps failed or took over 10 s"); return []; }
        ISet<int> running = Snapshot().Select(s => s.Id).ToHashSet(); // after ps, so a parent started meanwhile counts
        if (Reading is { } spoil) (table, running) = spoil(table, running);
        List<int> orphans = running.Count == 0 ? [] : Orphans(table, ids, running);
        StrayLooked?.Invoke($"candidates {string.Join(",", ids)}; running {running.Count}; orphans {string.Join(",", orphans)}\n{table}");
        return orphans;
    }

    /// <summary>Of the Windows ids given, those Git Bash's <c>ps -e</c> output lists with a cygwin parent that has gone:
    /// not listed, or listed with a Windows id not in <paramref name="running"/> (Cygwin's table can keep an entry for a
    /// process that was killed). An id ps doesn't list isn't one of its processes and is never an orphan; one listed
    /// twice (a reused Windows id beside a stale entry) is one only if every entry's parent has gone.</summary>
    internal static List<int> Orphans(string psOutput, IEnumerable<int> winIds, ISet<int> running)
    {
        var entries = new List<(int Pid, int Ppid, int Win)>();
        foreach (var line in psOutput.Split('\n'))
        {
            // "      PID    PPID    PGID     WINPID   TTY  UID  STIME COMMAND", a line maybe led by a state letter
            var f = line.TrimStart(' ', 'S', 'I', 'O', 'Z').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 4 || !int.TryParse(f[0], out var pid) || !int.TryParse(f[1], out var ppid) || !int.TryParse(f[3], out var win)) continue;
            entries.Add((pid, ppid, win));
        }
        var alive = entries.Where(e => running.Contains(e.Win)).Select(e => e.Pid).ToHashSet(); // cygwin ids running
        return [.. winIds.Where(w => entries.Any(e => e.Win == w) && entries.Where(e => e.Win == w).All(e => !alive.Contains(e.Ppid)))];
    }

    static string? RunPs(string ps)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(ps, "-e")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = System.Diagnostics.Process.Start(psi)!;
            var (output, _) = Pipes.ReadBoth(p, "ps"); // WOR-0331: never a pool thread held on a pipe
            if (!p.WaitForExit(10_000)) { try { p.Kill(); } catch (Exception swallowed) when (swallowed is System.InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException or System.IO.IOException) { } return null; }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>A running process's exe, by full path, or null.</summary>
    static string? ImagePath(int id)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, id);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, System.Text.StringBuilder name, ref int size);

    /// <summary>Every process running now: its id, its parent's id and its exe's name. Windows only (empty elsewhere).</summary>
    /// <remarks>WOR-0348: CreateToolhelp32Snapshot can fail (short of memory, as the machine was when git died with
    /// 0xC0000142 in WOR-0338), and its failure came back as an empty list, so Dispose's last look, which is what links
    /// a leftover the periodic looks hadn't yet, learnt nothing and ended nothing. It is tried a few more times; a real
    /// snapshot is never empty.</remarks>
    internal static IReadOnlyList<(int Id, int Parent, string Name)> Snapshot()
    {
        for (var i = 0; ; i++)
        {
            var list = TrySnapshot();
            if (list.Count > 0 || i >= 4 || !OperatingSystem.IsWindows()) return list;
            Thread.Sleep(10 << i); // 10 to 80 ms
        }
    }

    static List<(int Id, int Parent, string Name)> TrySnapshot()
    {
        var list = new List<(int, int, string)>();
        if (!OperatingSystem.IsWindows()) return list;
        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (var ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
                list.Add(((int)e.th32ProcessID, (int)e.th32ParentProcessID, e.szExeFile ?? ""));
        }
        finally { CloseHandle(snap); }
        return list;
    }

    /// <summary>When a process started (UTC file time), or null if it isn't running or can't be looked at.</summary>
    static long? StartTime(int id)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, id);
        if (h == IntPtr.Zero) return null;
        try
        {
            if (!GetProcessTimes(h, out var created, out _, out _, out _)) return null;
            // a process that has ended but whose handle someone still holds can still be opened: it's not running
            return GetExitCodeProcess(h, out var code) && code == STILL_ACTIVE ? created : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>End a process if it is still the one that started then (not another that got its id).</summary>
    static void End(int id, long start)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_TERMINATE, false, id);
        if (h == IntPtr.Zero) return;
        try
        {
            if (GetProcessTimes(h, out var created, out _, out _, out _) && created == start) TerminateProcess(h, 1);
        }
        finally { CloseHandle(h); }
    }

    const uint TH32CS_SNAPPROCESS = 0x2, PROCESS_TERMINATE = 0x1, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, STILL_ACTIVE = 259;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool QueryProcessCycleTime(IntPtr process, out ulong cycles);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessHandleCount(IntPtr process, out uint count);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool TerminateProcess(IntPtr process, uint exitCode);

    /// <summary>Start a process that is not in Darg's job, so it outlives Darg (the restart and
    /// update helper). Windows only; throws <see cref="Win32Exception"/> if Windows refuses, as it does
    /// when Darg itself runs inside another job that doesn't allow breaking away.</summary>
    public static void StartOutsideJob(string exe, string arguments)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        var cmd = new System.Text.StringBuilder($"\"{exe}\" {arguments}");
        var flags = _job != IntPtr.Zero ? CREATE_BREAKAWAY_FROM_JOB | CREATE_NO_WINDOW : CREATE_NO_WINDOW;
        if (!CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, null, ref si, out var pi))
            throw new Win32Exception();
        CloseHandle(pi.hProcess);
        CloseHandle(pi.hThread);
    }

    const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000, CREATE_NO_WINDOW = 0x08000000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcess(string? applicationName, System.Text.StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment, string? currentDirectory,
        ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);

    static IntPtr KillOnCloseJob(bool breakawayOk = false)
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Win32Exception();
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | (breakawayOk ? JOB_OBJECT_LIMIT_BREAKAWAY_OK : 0) },
        };
        var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size)) throw new Win32Exception();
        }
        finally { Marshal.FreeHGlobal(ptr); }
        return job;
    }

    /// <summary>A job with no limits at all, only for knowing who belongs. Not even breaking away: Cygwin (Git Bash and
    /// every program of its usr/bin) asks to break away from its job whenever that job allows it (msys2-runtime's
    /// spawn.cc, a workaround for Windows' compatibility assistant), so with it allowed bash and all it ran left this job,
    /// and Darg's own kill-on-close job too, which allows it for <see cref="StartOutsideJob"/>; that is how a tail -f
    /// outlived a restart of Darg (WOR-0312). As the innermost job this one is what Cygwin asks about, so they stay.</summary>
    static IntPtr MembershipJob()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Win32Exception();
        return job;
    }

    /// <summary>The ids of the processes in a job now (its nested jobs' too).</summary>
    static List<int> JobMembers(IntPtr job)
    {
        for (var room = 256; room <= 65536; room *= 4)
        {
            var size = 8 + room * IntPtr.Size; // two DWORD counts, then the ids (ULONG_PTR each)
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                if (QueryInformationJobObject(job, JobObjectBasicProcessIdList, ptr, (uint)size, IntPtr.Zero))
                {
                    var listed = Marshal.ReadInt32(ptr, 4);
                    var ids = new List<int>(listed);
                    for (var i = 0; i < listed; i++) ids.Add((int)Marshal.ReadIntPtr(ptr, 8 + i * IntPtr.Size));
                    return ids;
                }
                if (Marshal.GetLastWin32Error() != ERROR_MORE_DATA) return [];
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        return [];
    }

    const int JobObjectBasicProcessIdList = 3, ERROR_MORE_DATA = 234, JobObjectBasicAccountingInformation = 1;

    /// <summary>How many processes have ever been in a job (JOBOBJECT_BASIC_ACCOUNTING_INFORMATION's TotalProcesses,
    /// after four 8-byte times and the page fault count); 0 when it can't be read.</summary>
    static ulong JobTotal(IntPtr job)
    {
        var ptr = Marshal.AllocHGlobal(48);
        try { return QueryInformationJobObject(job, JobObjectBasicAccountingInformation, ptr, 48, IntPtr.Zero) ? (uint)Marshal.ReadInt32(ptr, 36) : 0; }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool QueryInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length, IntPtr returnLength);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);

    const int JobObjectExtendedLimitInformation = 9;
    const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
    // lets a child started with CREATE_BREAKAWAY_FROM_JOB leave; children that don't ask still join
    const uint JOB_OBJECT_LIMIT_BREAKAWAY_OK = 0x800;

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS { public ulong Read, Write, Other, ReadBytes, WriteBytes, OtherBytes; }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();
}
