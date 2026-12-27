namespace Darg.Core.Boards;

public sealed class ScoreMemo
{
    string? _ticket;
    string _labels = "";
    bool _inbox;
    TicketScore? _score;

    public TicketScore Of(string ticket, IReadOnlyList<string> labels, bool onInbox)
    {
        var key = string.Join("\n", labels);
        if (_score is null || _ticket != ticket || _labels != key || _inbox != onInbox)
        {
            _score = TicketQuality.Score(ticket, labels, onInbox);
            _ticket = ticket; _labels = key; _inbox = onInbox;
        }
        return _score;
    }
}
