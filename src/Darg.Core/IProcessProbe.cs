namespace Darg.Core.Platform;

public interface IProcessProbe
{
    int CurrentId { get; }

    ProcessLook Look(int pid);
}

public readonly record struct ProcessLook(bool Alive, long? StartTicks);
