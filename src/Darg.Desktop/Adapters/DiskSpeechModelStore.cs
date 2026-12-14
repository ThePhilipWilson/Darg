#if WINDOWS
using Whisper.net.Ggml;
#endif
using Darg.Core;

namespace Darg.Desktop.Views;

/// <summary>The real <see cref="ISpeechModelStore"/>: %APPDATA%/Darg/models on the disk, the model fetched over HTTP.</summary>
public sealed class DiskSpeechModelStore(string? folder = null) : ISpeechModelStore
{
    public static readonly DiskSpeechModelStore Real = new();
    const string ModelFile = "ggml-small.en.bin";

    public string ModelPath => Path.Combine(folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Darg", "models"), ModelFile);

    public bool Exists => File.Exists(ModelPath);

    public async Task DownloadAsync()
    {
#if WINDOWS
        var path = ModelPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".part";
        using (var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
        using (var net = await new WhisperGgmlDownloader(http).GetGgmlModelAsync(GgmlType.SmallEn))
        using (var file = File.Create(tmp))
            await net.CopyToAsync(file);
        File.Move(tmp, path, true);
#else
        await Task.CompletedTask;
#endif
    }

    public void Log(string text, string instanceFolder)
    {
        try { File.AppendAllText(Path.Combine(instanceFolder, "dictation.log"), $"{DateTime.Now:HH:mm:ss} {text}\n"); } catch { }
    }
}
