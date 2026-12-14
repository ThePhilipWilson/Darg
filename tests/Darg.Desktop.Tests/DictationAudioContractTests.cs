using Darg.Desktop.Adapters;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

/// <summary>What <see cref="IDictationAudio"/> promises (WOR-0507), on <see cref="FakeDictationAudio"/> and on the real
/// <see cref="WindowsMicrophone"/>, which only runs where a microphone is (it says so and skips elsewhere).</summary>
public abstract class DictationAudioContract
{
    protected abstract IDictationAudio Make();

    [Fact]
    public async Task An_open_source_can_be_started_stopped_and_disposed_and_says_when_it_stopped()
    {
        var audio = Make();
        Assert.SkipUnless(audio.Available, "no microphone on this machine");
        using var source = await audio.Open();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Stopped += () => stopped.TrySetResult();
        source.Start();
        source.Stop();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Each_open_is_a_source_of_its_own()
    {
        var audio = Make();
        Assert.SkipUnless(audio.Available, "no microphone on this machine");
        using var a = await audio.Open();
        using var b = await audio.Open();
        Assert.NotSame(a, b);
    }
}

public class FakeDictationAudioTests : DictationAudioContract
{
    sealed class Quiet : ISampleSource
    {
        public event Action<float[]>? Samples { add { } remove { } }
        public event Action? Stopped;
        public void Start() { }
        public void Stop() => Stopped?.Invoke();
        public void Dispose() { }
    }

    sealed class Fresh : IDictationAudio
    {
        public bool Available => true;
        public Task<ISampleSource> Open() => Task.FromResult<ISampleSource>(new Quiet());
    }

    protected override IDictationAudio Make() => new Fresh();

    [Fact]
    public async Task The_test_fake_waits_its_delay_then_hands_over_the_set_source()
    {
        var fake = new FakeDictationAudio { Source = new Quiet(), OpenDelay = TimeSpan.FromMilliseconds(50) };
        Assert.Same(fake.Source, await fake.Open());
        Assert.Equal(1, fake.Opened);
    }
}

public class WindowsMicrophoneTests : DictationAudioContract
{
    protected override IDictationAudio Make() => new WindowsMicrophone();
}
