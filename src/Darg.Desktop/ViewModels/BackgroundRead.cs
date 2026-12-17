namespace Darg.Desktop.ViewModels;

public sealed class BackgroundRead<T>(Func<T> read, Action<T> apply, Action<Exception> failed) : IDisposable
{
    readonly SemaphoreSlim _gate = new(1, 1);
    int _asked;
    Task _latest = Task.CompletedTask;

    public Task Run()
    {
        var t = RunOne(++_asked);
        _latest = t;
        return t;
    }

    async Task RunOne(int ask)
    {
        var folded = false;
        try { await _gate.WaitAsync(); }
        catch (ObjectDisposedException) { return; }
        try
        {
            if (ask != _asked) folded = true;
            else
            {
                T result;
                try { result = await Task.Run(read); }
                catch (Exception e) { failed(e); return; }
                apply(result);
            }
        }
        finally { try { _gate.Release(); } catch (ObjectDisposedException) { } }
        if (folded) await _latest;
    }

    public void Dispose() => _gate.Dispose();
}
