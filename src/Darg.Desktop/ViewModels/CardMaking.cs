using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>Every card Darg makes is made through here (AUT-0005; the project plan's answer on id clashes: sync right before
/// and after making a card): <see cref="Before"/> pulls first (a sync round, waited on for at most
/// <see cref="AutoSync.Timings.CardWait"/>, none when the project's last round found it offline or it isn't synced), the card
/// is made, then <see cref="After"/> runs a round straight away rather than after the quiet time. A note's ticket, + Card,
/// the README card, an issue or failed run to a card, Make cards and Make all on a plan, and the API's <c>new-card</c> all
/// come here; <c>CardMakingTests</c> fails if anything else in the app calls the Core functions that make a card. With
/// nothing to sync, <see cref="Before"/> is a finished task, so making a card stays synchronous.</summary>
public sealed class CardMaking(IFileStore fileStore)
{
    readonly IFileStore _fileStore = fileStore;
    /// <summary>Set by MainViewModel for the project: the pull before (<see cref="AutoSync.BeforeCard"/>).</summary>
    public Func<Task>? Before { get; set; }
    /// <summary>Set by MainViewModel for the project: the round after (<see cref="AutoSync.AfterCard"/>).</summary>
    public Action? After { get; set; }

    /// <summary>Pull, run <paramref name="make"/> (on the caller's thread, which is the UI thread for every caller), then
    /// sync what it made. A make that throws syncs nothing and throws on.</summary>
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

    /// <summary><see cref="BoardStore.Create"/>, pulled first and synced after.</summary>
    public Task<Card> Create(string boardFolder, string title, string description = "", IEnumerable<string>? labels = null, string priority = "", string type = "Task") =>
        Run(() => BoardStore.Create(_fileStore, boardFolder, title, description, labels, priority, type));

    /// <summary><see cref="BoardLayouts.Add"/> (the phone's quick-add to a named board and column), pulled first and synced after.</summary>
    public Task<Card> Add(string boardsFolder, string boardName, string? column, string title, string description = "",
        IEnumerable<string>? labels = null, string priority = "", string? type = null) =>
        Run(() => BoardLayouts.Add(_fileStore, boardsFolder, boardName, column, title, description, labels, priority, type));

    /// <summary><see cref="NoteStore.MakeTicket"/>, pulled first and synced after.</summary>
    public Task<(Note Note, Card Card)> Ticket(string notesFolder, Note note, string boardFolder, IFileStore files) =>
        Run(() => NoteStore.MakeTicket(notesFolder, note, boardFolder, files));

    /// <summary><see cref="PlanStore.MakeCards"/>, pulled first and synced after.</summary>
    public Task<PlanStore.MadeCards> PlanCards(string file, string boardsFolder, IFileStore files, IEnumerable<string>? only, bool confirmOpen, bool skipBlocked) =>
        Run(() => PlanStore.MakeCards(file, boardsFolder, files, only, confirmOpen, skipBlocked));

    /// <summary><see cref="PlanStore.MakeAll"/>, pulled first and synced after.</summary>
    public Task<PlanStore.MadeCards> PlanAll(string projectFile, string boardsFolder, IFileStore files, bool confirmOpen, bool skipBlocked) =>
        Run(() => PlanStore.MakeAll(projectFile, boardsFolder, files, confirmOpen, skipBlocked));
}
