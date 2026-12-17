namespace Darg.Core.Planning;

public enum PlanNeedKind
{
    Question,
    Decided,
    Decision,
    Qa,
}

public sealed record PlanNeed(PlanNeedKind Kind, string PlanFile, string Text, string? Question = null, string? Card = null);

public static class PlanNeeds
{
    public static List<PlanNeed> Of(PlanDoc plan, IReadOnlyDictionary<string, BoardCard> index, IFileStore files, Func<BoardCard, string?>? decisionOf = null)
    {
        if (plan.Status.Equals("dropped", StringComparison.OrdinalIgnoreCase)) return [];
        decisionOf ??= c => DecisionQuestion(c, files);
        var list = new List<PlanNeed>();
        foreach (var q in plan.Questions.Where(q => q.Open))
            list.Add(new(PlanNeedKind.Question, plan.File, q.Question, Question: q.Question));
        foreach (var q in plan.Questions.Where(q => q.ByAgent))
            list.Add(new(PlanNeedKind.Decided, plan.File,
                $"{(q.DecidedCard is { } c ? c + "'s agent" : "An agent")} chose \"{q.Pick}\" for \"{q.Question}\": keep it or change it",
                Question: q.Question, Card: q.DecidedCard));
        var made = plan.Cards.Where(c => c.Made && index.ContainsKey(c.Id)).Select(c => (c, b: index[c.Id])).ToList();
        foreach (var (c, b) in made.Where(m => m.b.InAttention && !m.b.Done))
        {
            var question = decisionOf(b);
            list.Add(new(PlanNeedKind.Decision, plan.File,
                question is { Length: > 0 } ? $"{c.Id} {c.Title} asks: {question}" : $"{c.Id} {c.Title} waits in {b.Column} with no decision written",
                Card: c.Id));
        }
        foreach (var (c, b) in made.Where(m => m.b.InQa && !m.b.InAttention && !m.b.Done))
            list.Add(new(PlanNeedKind.Qa, plan.File, $"{c.Id} {c.Title} is in {b.Column}, to check", Card: c.Id));
        return list;
    }

    public static string? DecisionQuestion(BoardCard card, IFileStore files)
    {
        try { return CardDecision.Read(files.ReadAllText(card.File)) is { Valid: true } d ? d.Question : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
