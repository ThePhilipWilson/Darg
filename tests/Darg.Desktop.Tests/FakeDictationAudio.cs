using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

/// <summary>An <see cref="IDictationAudio"/> with no microphone (WOR-0507): hands dictation the <see cref="Source"/> a test
/// set, after <see cref="OpenDelay"/> (which stands in for a slow model load: the mic opens after it).</summary>
public sealed class FakeDictationAudio : IDictationAudio
{
    public bool Available { get; set; }
    public ISampleSource? Source { get; set; }
    public TimeSpan OpenDelay { get; set; }
    public int Opened { get; private set; }

    public async Task<ISampleSource> Open()
    {
        if (OpenDelay > TimeSpan.Zero) await Task.Delay(OpenDelay);
        Opened++;
        return Source ?? throw new InvalidOperationException("The test set no sample source.");
    }
}
