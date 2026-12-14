using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

/// <summary>The real model store keeps the model where it is told and says whether it is there (WOR-0497).</summary>
public sealed class SpeechModelStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-speech-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void The_model_is_where_the_store_was_pointed_and_is_there_once_the_file_is()
    {
        var store = new DiskSpeechModelStore(_dir);
        Assert.StartsWith(_dir, store.ModelPath);
        Assert.False(store.Exists);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.ModelPath, "x");
        Assert.True(store.Exists);
    }
}
