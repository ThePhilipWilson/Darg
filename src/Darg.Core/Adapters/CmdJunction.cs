namespace Darg.Core.Projects.Adapters;

public sealed class CmdJunction : IJunction
{
    public bool Make(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
            if (p is null) return false;
            if (!p.WaitForExit(5000)) return false;
            return p.ExitCode == 0;
        }
        catch (Exception swallowed) when (swallowed is System.InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException or System.IO.IOException) { return false; }
    }
}

public static class JunctionSeams
{
    public static IJunction Real { get; } = new CmdJunction();
}