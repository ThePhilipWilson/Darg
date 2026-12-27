namespace Darg.Core.Agents;

public static class TokenSaver
{
    static volatile bool _on;

    public static bool On
    {
        get
        {
            return _on;
        }
    }

    public static void Load(string instanceFolder, IFileStore files) => Load(AppSettings.Load(instanceFolder, files));

    public static void Load(AppSettings settings)
    {
        _on = settings.OptimiseTokens;
    }

    public static string? Set(bool on, string instanceFolder, IFileStore files)
    {
        _on = on;
        var settings = AppSettings.Load(instanceFolder, files);
        if (settings.OptimiseTokens == on) return null;
        settings.OptimiseTokens = on;
        return settings.Save(instanceFolder, files);
    }

    static readonly string[] Ladder = ["haiku", "sonnet", "opus", "fable"];

    public static string? LowerModel(string? model, string? defaultModel = null)
    {
        var onDefault = string.IsNullOrWhiteSpace(model) || model == AgentChoices.Default;
        var name = onDefault ? defaultModel ?? "opus" : model!;
        var rung = Array.FindIndex(Ladder, f => name.Contains(f, StringComparison.OrdinalIgnoreCase));
        if (rung <= 0) return onDefault ? null : model;
        return Ladder[rung - 1];
    }

    public static string? LowerEffort(string? effort) =>
        effort is "low" or "medium" ? effort : "medium";

    public static (string? Model, string? Effort) Running(string? model, string? effort, string? defaultModel = null,
        bool modelByHand = false, bool effortByHand = false, bool? on = null)
    {
        if (!(on ?? On)) return (model, effort);
        return (modelByHand ? model : LowerModel(model, defaultModel), effortByHand ? effort : LowerEffort(effort));
    }

    public static string Describe(string? model, string? effort) =>
        $"{(string.IsNullOrEmpty(model) || model == AgentChoices.Default ? "default model" : model)}, effort {(string.IsNullOrEmpty(effort) || effort == AgentChoices.Default ? "default" : effort)}";

    public const string Tip = "Optimise tokens: while it's on, every agent runs one model down (Fable on Opus, Opus on Sonnet, " +
        "Sonnet on Haiku) and at no more than medium effort, from its next turn; running agents switch too. Turn it off and each " +
        "goes back to what it had. A model or effort you picked by hand on an agent is left alone.";
}
