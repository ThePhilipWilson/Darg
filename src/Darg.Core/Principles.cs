namespace Darg.Core.Agents;

public static class Principles
{
    public const int MaxLength = 1500;

    public const string Briefing =
        "Principles (read docs/principles.md in the Darg repo, by path, only when one applies): " +
        "1 Two fixes failed: attack the premise, not the third variant. " +
        "2 Build the lever: a script or tool a reviewer can rerun beats a claim. " +
        "3 Explain a number before trusting it. " +
        "4 Fix root causes; a guard is a fix only when the state it guards is legitimate. " +
        "5 Separate before serialising shared state. " +
        "6 Make operations idempotent. " +
        "7 Test behaviour, not implementation. " +
        "If one changed a decision, name it in your report.";
}
