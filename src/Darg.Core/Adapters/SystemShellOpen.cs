using System.Diagnostics;

namespace Darg.Core.Platform.Adapters;

/// <summary>The real <see cref="IShellOpen"/>: the shell's own verb for the target.</summary>
public sealed class SystemShellOpen : IShellOpen
{
    public bool Open(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        try { return Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }) is not null; }
        catch (Exception) { return false; }
    }
}

/// <summary>The real <see cref="IProcessStarter"/>.</summary>
public sealed class SystemProcessStarter : IProcessStarter
{
    public bool Launch(ProcessSpec spec)
    {
        try
        {
            var psi = spec.RawArgs is { } raw ? new ProcessStartInfo(spec.Program, raw) : new ProcessStartInfo(spec.Program);
            foreach (var a in spec.Args ?? []) psi.ArgumentList.Add(a);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = spec.Hidden;
            if (spec.WorkingFolder is { } cwd) psi.WorkingDirectory = cwd;
            using var p = Process.Start(psi);
            return p is not null;
        }
        catch (Exception) { return false; }
    }
}
