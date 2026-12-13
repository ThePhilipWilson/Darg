namespace Darg.Core.Agents;

/// <summary>What notifies the person (WOR-0078): an agent needing a decision from them, an AskUserQuestion or a
/// permission prompt, and a turn that failed (WOR-0469). A turn that finished is listed in the notifications list without a toast;
/// running out of usage or a flow ending makes neither; the agent's unseen dot and Home still show it. So a question has to come as AskUserQuestion, and every agent is told so.</summary>
public static class Decisions
{
    /// <summary>What an agent is told about asking (appended to its system prompt). Free of the characters a shell
    /// might take as syntax (angle brackets, double quotes, ampersands, pipes): it goes on a command line.</summary>
    public const string Briefing =
        "Darg tells the person when you need a decision from them: an AskUserQuestion or a permission prompt. " +
        "A reply that ends your turn does not ping them, it only waits in their list. So any question for the person, however small, goes through " +
        "AskUserQuestion, never written as prose at the end of a reply. " +
        "When a question is about how something looks, put the full path of a screenshot of it in the question text (for example C:/path/shot.png): Darg shows the picture above the question.";
}
