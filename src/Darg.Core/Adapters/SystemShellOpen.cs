using System.Diagnostics;

namespace Darg.Core.Platform.Adapters;

public sealed class SystemShellOpen : IShellOpen
{
    public bool Open(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        try { return Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }) is not null; }
        catch (Exception) { return false; }
    }
}

public sealed class SystemProcessStarter : IProcessStarter
{
    static ProcessStartInfo Info(ProcessSpec spec)
    {
        var psi = spec.RawArgs is { } raw ? new ProcessStartInfo(spec.Program, raw) : new ProcessStartInfo(spec.Program);
        foreach (var a in spec.Args ?? []) psi.ArgumentList.Add(a);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = spec.Hidden;
        if (spec.WorkingFolder is { } cwd) psi.WorkingDirectory = cwd;
        foreach (var (k, v) in spec.Env ?? new Dictionary<string, string?>())
            if (v is null) psi.Environment.Remove(k); else psi.Environment[k] = v;
        return psi;
    }

    public bool Launch(ProcessSpec spec)
    {
        try
        {
            using var p = Process.Start(Info(spec));
            return p is not null;
        }
        catch (Exception) { return false; }
    }

    public IRunningProcess Start(ProcessSpec spec)
    {
        var psi = Info(spec);
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.RedirectStandardInput = spec.Stdin;
        psi.StandardOutputEncoding = psi.StandardErrorEncoding = spec.OutputEncoding ?? System.Text.Encoding.UTF8;
        return new RunningProcess(psi);
    }

    public string? NameOf(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
    }

    public IReadOnlyList<string> PathsOf(string name, int exceptPid)
    {
        var list = new List<string>();
        foreach (var p in Process.GetProcessesByName(name))
            using (p)
            {
                if (p.Id == exceptPid) continue;
                try { list.Add(p.MainModule?.FileName ?? "unknown"); }
                catch (Exception) { list.Add("unknown"); }
            }
        return list;
    }

    sealed class RunningProcess : IRunningProcess
    {
        readonly Process _p;
        readonly object _gate = new();
        Action<int>? _exited;
        bool _raised;

        public RunningProcess(ProcessStartInfo psi)
        {
            _p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _p.Exited += (_, _) => Raise();
            _p.Start();
        }

        void Raise()
        {
            Action<int>? handlers;
            lock (_gate) { if (_raised) return; _raised = true; handlers = _exited; }
            int code;
            try { code = _p.ExitCode; } catch (InvalidOperationException) { code = -1; }
            handlers?.Invoke(code);
        }

        public int Id => _p.Id;
        public bool HasExited { get { try { return _p.HasExited; } catch (InvalidOperationException) { return true; } } }
        public int ExitCode => _p.ExitCode;
        public TextReader Output => _p.StandardOutput;
        public TextReader Error => _p.StandardError;
        public TextWriter Input => _p.StartInfo.RedirectStandardInput ? _p.StandardInput : TextWriter.Null;

        public event Action<int>? Exited
        {
            add
            {
                bool already;
                lock (_gate) { _exited += value; already = _raised; }
                if (already) value?.Invoke(ExitCode);
                else if (HasExited) Raise();
            }
            remove { lock (_gate) _exited -= value; }
        }

        public Task WaitForExitAsync(CancellationToken ct = default) => _p.WaitForExitAsync(ct);
        public bool WaitForExit(int milliseconds) => _p.WaitForExit(milliseconds);
        public void Kill(bool entireTree) { try { _p.Kill(entireTree); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { } }
        public IDisposable EndWithTree() => ChildProcesses.Group(_p);
        public void Dispose() => _p.Dispose();
    }
}
