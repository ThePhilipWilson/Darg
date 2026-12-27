namespace Darg.Core.Platform;

public interface IMachineReadings
{
    long? FreeBytes(string path);

    double? CommitPercent();

    string? Load();

    Reading ProcessReading(TimeProvider clock);
}
