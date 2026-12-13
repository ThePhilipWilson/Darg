namespace Darg.Core.Boards;

/// <summary>WOR-0303: a card agent that leaves part of the work undone makes a backlog card for each leftover through the
/// Darg API's new-card (the agent's DARG_API), so nothing it chose not to do is lost, and names them in its report;
/// one that finishes everything makes none. QA agents make one for what they notice outside the card's scope.
/// Free of double quotes, angle brackets, ampersands and pipes, as the QA prompts it joins must be.</summary>
public static class FollowUpCards
{
    static string HowToMake(string projectId, string cardId) =>
        "make it with the Darg API, not by writing a card file: POST to $DARG_API/new-card (DARG_API is an environment variable you already have, " +
        $"the API's address with its token) with a JSON body holding project: {projectId}, title and description; it lands in the project's backlog. " +
        "The title says what to do in a short line; the description is written as " + TicketQuality.Shape +
        $", and starts by saying it is a follow-up from {cardId}. A 400 answer says what is missing: fix it and send again. " +
        "Look first with POST $DARG_API/cards and {project, text} (a word or two of it), so you don't make a card that is already there (name that one instead).";

    /// <summary>What a card agent is told (in its prompt, flows included, since a flow's stages write no report).</summary>
    public static string Rules(string projectId, string cardId) =>
        "Follow-up cards: if you stop with part of this card's work left undone (a piece you chose not to do, a test you couldn't write, " +
        "a related fix you found outside this card's scope, a step that needs something you don't have), make one follow-up card for each leftover before you stop, " +
        HowToMake(projectId, cardId) + " " +
        "Name each follow-up card by id, with what it is for, in your report's Left section if you write one, and always in your last message. " +
        "If you finished everything, make none and say Left: None. " +
        "Work this card still needs before it can count as done is not a follow-up: it stays on this card (leave the card where it is, or say so).";

    /// <summary>What a QA agent is told: a separate thing it notices is a follow-up card, a failure of this card is not.</summary>
    public static string QaRules(string projectId, string cardId) =>
        "If, while checking, you notice something outside what this card asked for (a separate bug, a gap the card didn't cover), " +
        "it is not a failure of this card: make a follow-up card for it, " + HowToMake(projectId, cardId) + " " +
        "Name each one by id in what you say. What this card asked for and doesn't do is a failure, never a follow-up card; " +
        "if you notice nothing outside it, make none.";
}
