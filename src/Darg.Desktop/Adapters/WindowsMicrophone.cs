#if WINDOWS
using NAudio.Wave;
#endif
using Darg.Desktop.Views;

namespace Darg.Desktop.Adapters;

/// <summary>The one real <see cref="IDictationAudio"/> (WOR-0507): the default microphone through NAudio on Windows, nothing
/// elsewhere (the dictation button stays hidden).</summary>
public sealed class WindowsMicrophone : IDictationAudio
{
    public bool Available { get; } = Probe();

    static bool Probe()
    {
#if WINDOWS
        try { return WaveInEvent.DeviceCount > 0; } catch { return false; }
#else
        return false;
#endif
    }

    public Task<ISampleSource> Open()
    {
#if WINDOWS
        return Task.FromResult<ISampleSource>(new MicSource());
#else
        throw new PlatformNotSupportedException("Dictation needs a Windows microphone.");
#endif
    }

#if WINDOWS
    sealed class MicSource : ISampleSource
    {
        readonly WaveInEvent mic = new() { WaveFormat = new WaveFormat(SpeechSegmenter.Rate, 16, 1), BufferMilliseconds = 100 };
        public event Action<float[]>? Samples;
        public event Action? Stopped;

        public MicSource()
        {
            mic.DataAvailable += (_, a) =>
            {
                var n = a.BytesRecorded / 2;
                var x = new float[n];
                for (var i = 0; i < n; i++) x[i] = BitConverter.ToInt16(a.Buffer, i * 2) / 32768f;
                Samples?.Invoke(x);
            };
            mic.RecordingStopped += (_, _) => Raise();
        }

        public void Start() => mic.StartRecording();
        int raised;
        void Raise() { if (Interlocked.Exchange(ref raised, 1) == 0) Stopped?.Invoke(); }

        /// <summary>NAudio's recording thread sets its state to Capturing as it starts, so a Stop made straight after Start is
        /// overwritten and the thread never ends, never raising RecordingStopped (WOR-0541). Ask again until it ends.</summary>
        public void Stop()
        {
            mic.StopRecording();
            _ = Task.Run(async () =>
            {
                for (var i = 0; i < 50 && Volatile.Read(ref raised) == 0; i++)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                    if (Volatile.Read(ref raised) != 0) return;
                    try { mic.StopRecording(); } catch (ObjectDisposedException) { return; }
                }
                Raise();
            });
        }

        public void Dispose() => mic.Dispose();
    }
#endif
}
