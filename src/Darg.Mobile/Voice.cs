namespace Darg.Mobile;

public interface IVoiceInput
{
    bool Available { get; }

    Task<string?> Listen();
}

public static class Voice
{
    public static IVoiceInput? Input { get; set; }
}
