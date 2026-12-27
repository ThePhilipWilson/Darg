using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class BoardViewModel
{
    ProjectBoards? _all;
    bool _reading, _readAgain;
    int _gen;
    bool _redrawPosted;

    public bool BoardsRead => Root._all is not null;

    ProjectBoards AllBoards() => Root._all ??= _project.Boards is null ? ProjectBoards.Empty : ProjectBoards.Read(FileStore, _project.Boards);

    public int Passes { get; private set; }

    int _passesBegun;
    readonly List<(int Pass, TaskCompletionSource Done)> _passWaiters = [];

    Task NextPass()
    {
        var root = Root;
        if (root._disposed) return Task.CompletedTask;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        root._passWaiters.Add((root._passesBegun + 1, done));
        root.ReloadLater();
        return done.Task;
    }

    void PassDone(int pass)
    {
        var ready = _passWaiters.Where(w => w.Pass <= pass).ToList();
        _passWaiters.RemoveAll(w => w.Pass <= pass);
        foreach (var w in ready) w.Done.TrySetResult();
    }

    public void ReloadLater()
    {
        var root = Root;
        if (root._reading) { root._readAgain = true; return; }
        root._reading = true;
        root._readAgain = false;
        var pass = ++root._passesBegun;
        var rows = root.Rows.Where(r => r.Folder is not null).Select(r => new RowRead(r, r.Folder!, r._gen)).ToList();
        var boards = _project.Boards;
        var passAt = Volatile.Read(ref root._blockEvents);
        var stamps = new Dictionary<string, (DateTime, long)>(StringComparer.OrdinalIgnoreCase);
        _ = Task.Run(() => Read(FileStore, rows, boards, stamps))
            .ContinueWith(t => Ui.Post(() => root.Landed(rows, t, stamps, passAt, pass)), TaskScheduler.Default);
    }

    sealed class RowRead(BoardViewModel row, string folder, int gen)
    {
        public BoardViewModel Row { get; } = row;
        public string Folder { get; } = folder;
        public int Gen { get; } = gen;
        public Board? Board { get; set; }
        public string? Error { get; set; }
    }

    static ProjectBoards Read(IFileStore fileStore, List<RowRead> rows, string? boards, Dictionary<string, (DateTime, long)> stamps)
    {
        foreach (var name in BoardStore.List(fileStore, boards)) stamps[name] = StampOf(fileStore, Path.Combine(boards!, name));
        var loaded = new Dictionary<string, Board>();
        foreach (var r in rows)
        {
            try { r.Board = r.Row.ReadBoard(r.Folder); loaded[ProjectBoards.Key(r.Folder)] = r.Board; }
            catch (Exception e) { r.Error = e.Message; }
        }
        return ProjectBoards.Read(fileStore, boards, loaded);
    }

    Board ReadBoard(string folder)
    {
        BoardStore.EnsureAttentionColumn(FileStore, folder);
        var board = BoardStore.Load(FileStore, folder);
        bool missed;
        lock (_stamps) { if (_stamps.Read(FileStore, folder, board).Count > 0) board = BoardStore.Load(FileStore, folder); missed = _stamps.Missed; }
        if (missed) Ui.Post(() =>
        {
            IUiTimer? retry = null;
            retry = Services.Timers.Create(StampRetry, () => { retry!.Stop(); if (!Root._disposed) Root.ReloadLater(); });
            retry.Start();
        });
        return board;
    }

    static readonly TimeSpan StampRetry = TimeSpan.FromMilliseconds(300);

    void Landed(List<RowRead> rows, Task<ProjectBoards> read, IReadOnlyDictionary<string, (DateTime, long)> stamps, int passAt, int pass)
    {
        _reading = false;
        if (_disposed) { PassDone(int.MaxValue); return; }
        using (StallWatch.Shared.Section("Board.Reload"))
        {
            if (read.IsFaulted) Status = $"Couldn't read the boards: {read.Exception?.GetBaseException().Message}";
            else _all = read.Result;
            foreach (var r in rows)
            {
                if (!Rows.Contains(r.Row) || r.Row.Folder != r.Folder || r.Row._gen != r.Gen) continue;
                if (r.Row._held is not null) { r.Row._reloadWaiting = true; continue; }
                if (r.Board is null) { if (r.Error is not null) r.Row.Status = $"Couldn't read the board: {r.Error}"; continue; }
                r.Row._board = r.Board;
                r.Row.NoticeAttention();
            }
            if (!read.IsFaulted) BlockersLanded(read.Result, stamps, rows.Where(r => r.Row._gen != r.Gen).Select(r => Path.GetFileName(r.Folder)), passAt);
            if (!read.IsFaulted) AttentionLanded(read.Result);
            if (!read.IsFaulted) MarkArchive();
            SyncLabels();
            ApplyAll();
            Passes++;
            if (!read.IsFaulted) { Reloaded?.Invoke(); SweepWaits(); }
            Editor?.RefreshSendBack();
        }
        PassDone(pass);
        if (_readAgain) ReloadLater();
    }

    void RedrawLater()
    {
        var root = Root;
        if (root._redrawPosted) return;
        root._redrawPosted = true;
        Ui.Post(() => { root._redrawPosted = false; if (!root._disposed) root.ApplyAll(); });
    }

    bool _disposed;
}
