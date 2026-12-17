using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Darg.Core.Platform;

public static class ChildProcesses
{
    static IntPtr _job;

    public static void TieToThisProcess()
    {
        if (!OperatingSystem.IsWindows() || _job != IntPtr.Zero) return;
        var job = KillOnCloseJob(breakawayOk: true);
        if (!AssignProcessToJobObject(job, GetCurrentProcess())) throw new Win32Exception();
        _job = job;
    }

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
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"ChildProcesses: {swallowed.Message}"); }
        return g;
    }

    public static readonly TimeSpan Every = TimeSpan.FromMilliseconds(300);

    public static readonly TimeSpan StrayEvery = TimeSpan.FromMinutes(3);

    public sealed class ProcessGroup : IDisposable
    {
        readonly System.Diagnostics.Process _process;
        readonly int _root;
        IntPtr _job;
        readonly Func<string, bool>? _ends;
        readonly Dictionary<int, (long Start, int Parent, string Name)> _seen = [];
        readonly Dictionary<int, int> _missing = [];
        const int ForgetAfter = 20;
        bool _disposed;
        internal IntPtr Members;
        internal TimeSpan StrayEvery = ChildProcesses.StrayEvery;
        internal DateTime NextStrayLook = DateTime.UtcNow + ChildProcesses.StrayEvery;
        internal Func<IReadOnlyList<(int Id, int Parent, string Name)>> Snap = Snapshot;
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
        internal bool Knows(int id) { lock (_seen) return _seen.ContainsKey(id); }
        internal bool Ends(string name) => _ends is not null && _ends(name);
        internal bool LooksForStrays => _ends is not null && Members != IntPtr.Zero;

        internal IReadOnlyList<int> MemberIds()
        {
            lock (_seen) return _disposed || Members == IntPtr.Zero ? [] : JobMembers(Members);
        }

        ulong? _mark;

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
                    if (h == IntPtr.Zero) { Mix(0xDEAD); continue; }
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
                if (_disposed || _seen.Count == 0 || snapshot.Count == 0) return;
                for (var grew = true; grew;)
                {
                    grew = false;
                    foreach (var (id, parent, name) in snapshot)
                    {
                        if (_seen.ContainsKey(id) || !_seen.TryGetValue(parent, out var p)) continue;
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
                Learn(Snap());
            }
            if (_job != IntPtr.Zero) { TerminateJobObject(_job, 1); CloseHandle(_job); _job = IntPtr.Zero; }
            if (Members != IntPtr.Zero)
            {
                List<int> ids;
                lock (_seen)
                {
                    ids = JobMembers(Members);
                    CloseHandle(Members);
                    Members = IntPtr.Zero;
                }
                if (ids.Count > 0)
                {
                    var now = new Dictionary<int, (int Id, int Parent, string Name)>();
                    foreach (var s in Snap()) now[s.Id] = s;
                    lock (_seen)
                        foreach (var id in ids)
                        {
                            if (id == _root || _seen.ContainsKey(id)) continue;
                            if (StartTime(id) is not { } start) continue;
                            var name = now.TryGetValue(id, out var s) ? s.Name : ImagePath(id) is { } exe ? Path.GetFileName(exe) : null;
                            if (name is null) continue;
                            _seen[id] = (start, now.TryGetValue(id, out s) ? s.Parent : 0, name);
                        }
                }
            }
            if (_ends is null) try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch (Exception swallowed) when (swallowed is System.InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException or System.IO.IOException) { }
            Dictionary<int, (long Start, int Parent, string Name)> seen;
            lock (_seen) { _disposed = true; seen = new(_seen); _seen.Clear(); }
            HashSet<int> chosen = _ends is null ? [.. seen.Keys] : [.. seen.Where(s => s.Key != _root && _ends(s.Value.Name)).Select(s => s.Key)];
            for (var grew = _ends is not null; grew;)
            {
                grew = false;
                foreach (var (id, s) in seen)
                    if (!chosen.Contains(id) && chosen.Contains(s.Parent)) { chosen.Add(id); grew = true; }
            }
            foreach (var id in chosen) End(id, seen[id].Start);
        }
    }

    static class Watch
    {
        static readonly List<ProcessGroup> Groups = [];
        static Thread? _thread;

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
                        new Thread(() =>
                        {
                            try { EndStrays(due, snapshot); }
                            catch (Exception e) { StrayLooked?.Invoke($"look threw {e.GetType().Name}: {e.Message}"); }
                            finally { Volatile.Write(ref _looking, 0); }
                        }) { IsBackground = true, Name = "ChildProcesses stray look" }.Start();
                    }
                }
            }
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"ChildProcesses: {swallowed.Message}"); }
        }

        static int _looking;
    }

    internal static List<int> EndStrays(IReadOnlyList<ProcessGroup> groups, IReadOnlyList<(int Id, int Parent, string Name)> snapshot)
    {
        var byId = new Dictionary<int, (int Parent, string Name)>();
        foreach (var (id, parent, name) in snapshot) byId[id] = (parent, name);
        var maybe = new List<(int Id, long Start, string Exe)>();
        foreach (var g in groups)
            foreach (var id in g.MemberIds())
            {
                if (id == g.Root || !byId.TryGetValue(id, out var s) || !g.Ends(s.Name) || StartTime(id) is not { } start) continue;
                if (StartTime(s.Parent) is { } parentStart && parentStart <= start) continue;
                if (ImagePath(id) is { } exe) maybe.Add((id, start, exe));
            }
        var ended = new List<int>();
        if (maybe.Count == 0) StrayLooked?.Invoke($"no candidates among {groups.Sum(g => g.MemberIds().Count())} members");
        foreach (var install in maybe.GroupBy(m => Path.GetDirectoryName(m.Exe) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var ps = Path.Combine(install.Key, "ps.exe");
            if (!File.Exists(ps)) continue;
            var ids = install.Select(m => m.Id).ToList();
            var orphans = ReadOrphans(ps, ids);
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

    internal static TimeSpan ConfirmAfter = TimeSpan.FromSeconds(1);

    internal static Action<string>? StrayLooked;

    internal static Func<string, ISet<int>, (string Table, ISet<int> Running)>? Reading;

    static List<int> ReadOrphans(string ps, IReadOnlyList<int> ids)
    {
        if (RunPs(ps) is not { } table) { StrayLooked?.Invoke("ps failed or took over 10 s"); return []; }
        ISet<int> running = Snapshot().Select(s => s.Id).ToHashSet();
        if (Reading is { } spoil) (table, running) = spoil(table, running);
        List<int> orphans = running.Count == 0 ? [] : Orphans(table, ids, running);
        StrayLooked?.Invoke($"candidates {string.Join(",", ids)}; running {running.Count}; orphans {string.Join(",", orphans)}\n{table}");
        return orphans;
    }

    internal static List<int> Orphans(string psOutput, IEnumerable<int> winIds, ISet<int> running)
    {
        var entries = new List<(int Pid, int Ppid, int Win)>();
        foreach (var line in psOutput.Split('\n'))
        {
            var f = line.TrimStart(' ', 'S', 'I', 'O', 'Z').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 4 || !int.TryParse(f[0], out var pid) || !int.TryParse(f[1], out var ppid) || !int.TryParse(f[3], out var win)) continue;
            entries.Add((pid, ppid, win));
        }
        var alive = entries.Where(e => running.Contains(e.Win)).Select(e => e.Pid).ToHashSet();
        return [.. winIds.Where(w => entries.Any(e => e.Win == w) && entries.Where(e => e.Win == w).All(e => !alive.Contains(e.Ppid)))];
    }

    static string? RunPs(string ps)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(ps, "-e")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = System.Diagnostics.Process.Start(psi)!;
            var (output, _) = Pipes.ReadBoth(p, "ps");
            if (!p.WaitForExit(10_000)) { try { p.Kill(); } catch (Exception swallowed) when (swallowed is System.InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException or System.IO.IOException) { } return null; }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception) { return null; }
    }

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

    internal static IReadOnlyList<(int Id, int Parent, string Name)> Snapshot()
    {
        for (var i = 0; ; i++)
        {
            var list = TrySnapshot();
            if (list.Count > 0 || i >= 4 || !OperatingSystem.IsWindows()) return list;
            Thread.Sleep(10 << i);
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

    static long? StartTime(int id)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, id);
        if (h == IntPtr.Zero) return null;
        try
        {
            if (!GetProcessTimes(h, out var created, out _, out _, out _)) return null;
            return GetExitCodeProcess(h, out var code) && code == STILL_ACTIVE ? created : null;
        }
        finally { CloseHandle(h); }
    }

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

    static IntPtr MembershipJob()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Win32Exception();
        return job;
    }

    static List<int> JobMembers(IntPtr job)
    {
        for (var room = 256; room <= 65536; room *= 4)
        {
            var size = 8 + room * IntPtr.Size;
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
