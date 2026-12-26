using Darg.Core;

namespace Darg.Desktop.ViewModels;

public sealed class CardMaking(IFileStore fileStore)
{
    readonly IFileStore _fileStore = fileStore;
    public Func<Task>? Before { get; set; }
    public Action? After { get; set; }

    public async Task<T> Run<T>(Func<T> make)
    {
        if (Before is { } before)
        {
            var pulled = before();
            if (!pulled.IsCompleted) await pulled;
        }
        var made = make();
        After?.Invoke();
        return made;
    }

    public Task<Card> Create(string boardFolder, string title, string description = "", IEnumerable<string>? labels = null, string priority = "", string type = "Task") =>
        Run(() => BoardStore.Create(_fileStore, boardFolder, title, description, labels, priority, type));

    public Task<Card> Add(string boardsFolder, string boardName, string? column, string title, string description = "",
        IEnumerable<string>? labels = null, string priority = "", string? type = null, string? rank = null) =>
        Run(() => BoardLayouts.Add(_fileStore, boardsFolder, boardName, column, title, description, labels, priority, type, rank));

    public Task<(Note Note, Card Card)> Ticket(string notesFolder, Note note, string boardFolder, IFileStore files) =>
        Run(() => NoteStore.MakeTicket(notesFolder, note, boardFolder, files));

    public Task<PlanStore.MadeCards> PlanCards(string file, string boardsFolder, IFileStore files, IEnumerable<string>? only, bool confirmOpen, bool skipBlocked) =>
        Run(() => PlanStore.MakeCards(file, boardsFolder, files, only, confirmOpen, skipBlocked));

    public Task<PlanStore.MadeCards> PlanAll(string projectFile, string boardsFolder, IFileStore files, bool confirmOpen, bool skipBlocked) =>
        Run(() => PlanStore.MakeAll(projectFile, boardsFolder, files, confirmOpen, skipBlocked));
}
