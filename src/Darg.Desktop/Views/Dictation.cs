using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Darg.Core;
#if WINDOWS
using Whisper.net;
using Whisper.net.Ggml;
#endif

namespace Darg.Desktop.Views;

public static class Dictation
{
    public static readonly AttachedProperty<TextBox?> TargetProperty =
        AvaloniaProperty.RegisterAttached<Button, TextBox?>("Target", typeof(Dictation));

    public static TextBox? GetTarget(Button b) => b.GetValue(TargetProperty);
    public static void SetTarget(Button b, TextBox? v) => b.SetValue(TargetProperty, v);

    public static readonly AttachedProperty<IDictationAudio?> AudioProperty =
        AvaloniaProperty.RegisterAttached<Button, IDictationAudio?>("Audio", typeof(Dictation), inherits: true);

    public static IDictationAudio? GetAudio(Button b) => b.GetValue(AudioProperty);
    public static void SetAudio(Control c, IDictationAudio? v) => c.SetValue(AudioProperty, v);

    static Button? active;
    static string? savedHint;
    static DateTime lastSound;
    static bool heardSound;
    static int session;

    public static TimeSpan QuietWarning { get; set; } = TimeSpan.FromSeconds(6);
    public static ISpeechModelStore Models { get; } = DiskSpeechModelStore.Real;

    static void Say(Button b, string text)
    {
        if (active != b) return;
        if (GetTarget(b) is { } box) box.PlaceholderText = text;
        ToolTip.SetTip(b, text);
        if (TopLevel.GetTopLevel(b) is MainWindow { } window) Models.Log(text, window.Services.InstanceFolder);
    }

    static Dictation() => TargetProperty.Changed.AddClassHandler<Button>((b, e) =>
    {
        b.Click -= OnClick;
        b.AttachedToVisualTree -= OnAttached;
        if (e.NewValue is null) return;
        b.Click += OnClick;
        b.AttachedToVisualTree += OnAttached;
        b.IsVisible = GetAudio(b)?.Available ?? false;
    });

    static void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Button b) b.IsVisible = GetAudio(b)?.Available ?? false;
    }

    static void OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button b) return;
        var was = active;
        Stop();
        if (was == b) return;
        Start(b);
    }

#if WINDOWS
    static Listening? current;
    static WhisperFactory? factory;
    static readonly SemaphoreSlim loading = new(1, 1);

    public static string ModelPath => Models.ModelPath;

    static async Task<WhisperFactory> LoadAsync(Action<string> say)
    {
        await loading.WaitAsync();
        try
        {
            if (factory != null) return factory;
            var path = ModelPath;
            if (!Models.Exists)
            {
                say("Downloading the speech model (about 470 MB, once)...");
                await Models.DownloadAsync();
            }
            say("Loading the speech model (the first time after starting Darg takes a few seconds)...");
            return factory = await Task.Run(async () =>
            {
                var f = WhisperFactory.FromPath(path);
                using var warm = f.CreateBuilder().WithLanguage("en").Build();
                await foreach (var _ in warm.ProcessAsync(new float[SpeechSegmenter.Rate])) { }
                return f;
            });
        }
        finally { loading.Release(); }
    }
#endif

    static void Start(Button b)
    {
#if WINDOWS
        if (GetTarget(b) is not { } box || GetAudio(b) is not { } audio) return;
        var mine = ++session;
        active = b;
        savedHint = box.PlaceholderText;
        var services = (TopLevel.GetTopLevel(b) as MainWindow)?.Services;
        var ui = services?.Ui ?? UiThreads.Real;
        var clock = services?.Clock ?? TimeProvider.System;
        lastSound = clock.GetUtcNow().UtcDateTime;
        heardSound = false;
        Show(b, true);
        _ = Task.Run(async () =>
        {
            void SayUi(string t) => ui.Post(() => { if (mine == session) Say(b, t); });
            try
            {
                var f = await LoadAsync(SayUi);
                using var src = await audio.Open();
                if (mine != session) return;
                await Run(b, box, f, mine, SayUi, src, ui, clock);
            }
            catch (Exception ex)
            {
                ui.Post(() =>
                {
                    if (mine != session) return;
                    Say(b, "Couldn't start dictation: " + ex.Message);
                    Stop(keepHint: true);
                });
            }
        });
#endif
    }

#if WINDOWS
    sealed class Listening(ISampleSource source)
    {
        public readonly ISampleSource Source = source;
        public readonly SpeechSegmenter Seg = new();
        public readonly System.Threading.Channels.Channel<float[]> Work = System.Threading.Channels.Channel.CreateUnbounded<float[]>();
        bool closed;

        public void Feed(float[] x)
        {
            lock (Seg)
            {
                if (closed) return;
                foreach (var p in Seg.Feed(x)) Work.Writer.TryWrite(p);
            }
        }

        public void Finish()
        {
            lock (Seg)
            {
                if (closed) return;
                closed = true;
                try { Source.Stop(); } catch { }
                if (Seg.Flush() is { } tail) Work.Writer.TryWrite(tail);
                Work.Writer.TryComplete();
            }
        }
    }

    static async Task Run(Button b, TextBox box, WhisperFactory f, int mine, Action<string> say, ISampleSource src, IUiThread ui, TimeProvider clock)
    {
        DateTime Now() => clock.GetUtcNow().UtcDateTime;
        using var processor = f.CreateBuilder().WithLanguage("en")
            .WithPrompt("Darg, Fettle, Claude, Avalonia, agent, card, board, commit, branch.").Build();
        var run = new Listening(src);
        src.Samples += x =>
        {
            if (mine != session) return;
            run.Feed(x);
            double level; bool hearing;
            lock (run.Seg) { level = run.Seg.Level * 100; hearing = run.Seg.Hearing; }
            ui.Post(() =>
            {
                if (mine != session) return;
                b.Content = hearing ? "🔊" : level >= 1 ? "🔉" : "⏺";
                if (level >= 1) { lastSound = Now(); heardSound = true; }
                else if (!heardSound && Now() - lastSound > QuietWarning)
                {
                    lastSound = Now();
                    Say(b, "No sound from the microphone. In Windows Settings > Sound > Input pick your mic and watch its level bar while you talk.");
                }
            });
        };
        src.Stopped += run.Finish;
        current = run;
        lastSound = Now();
        src.Start();
        say("Listening: speak, then pause. Each phrase appears when you stop.");
        await foreach (var phrase in run.Work.Reader.ReadAllAsync())
        {
            say("Transcribing...");
            var sb = new System.Text.StringBuilder();
            await foreach (var s in processor.ProcessAsync(phrase)) sb.Append(s.Text);
            var text = SpeechText.Clean(sb.ToString());
            if (text.Length == 0) { say("Listening (heard no words in that)."); continue; }
            ui.Post(() => { Say(b, "Typed: " + text); Insert(box, text); });
        }
    }
#endif

    public static void Stop() => Stop(false);

    static void Stop(bool keepHint)
    {
        session++;
#if WINDOWS
        current?.Finish();
        current = null;
#endif
        if (active is { } b)
        {
            Show(b, false);
            if (!keepHint && GetTarget(b) is { } bx) bx.PlaceholderText = savedHint;
        }
        active = null;
    }

    static void Show(Button b, bool on)
    {
        b.Content = on ? "⏺" : "🎙";
        ToolTip.SetTip(b, on ? "Listening: what you say is typed into the box. Click to stop." : "Dictate: speak instead of typing (local Whisper model).");
    }

    internal static void Insert(TextBox box, string phrase)
    {
        var text = box.Text ?? "";
        var at = Math.Clamp(box.CaretIndex, 0, text.Length);
        var before = text[..at];
        var lead = before.Length == 0 || char.IsWhiteSpace(before[^1]) ? "" : " ";
        var add = lead + phrase;
        box.Text = before + add + text[at..];
        box.CaretIndex = at + add.Length;
    }
}

public interface IDictationAudio
{
    bool Available { get; }
    Task<ISampleSource> Open();
}

public interface ISpeechModelStore
{
    string ModelPath { get; }
    bool Exists { get; }
    Task DownloadAsync();
    void Log(string text, string instanceFolder);
}

public interface ISampleSource : IDisposable
{
    event Action<float[]>? Samples;
    event Action? Stopped;
    void Start();
    void Stop();
}
