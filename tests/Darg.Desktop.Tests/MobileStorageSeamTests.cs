using Darg.Core;
using Darg.Core.Tests;
using Darg.Mobile;
using Xunit;

namespace Darg.Desktop.Tests;

public class MobileStorageSeamTests
{
    [Fact]
    public void Connection_round_trips_through_the_file_store_and_clears()
    {
        var files = new MemoryFileStore();
        var store = new ConnectionStore("/phone/connection.json", files);
        Assert.Null(store.Load());
        store.Save(new Connection("http://pc:47817/", "tok", "ABCDEF0123456789", "Desk"));
        Assert.True(files.Exists("/phone/connection.json"));
        var back = new ConnectionStore("/phone/connection.json", files).Load()!;
        Assert.Equal("http://pc:47817", back.Address);
        Assert.Equal("tok", back.Token);
        Assert.Equal("abcdef0123456789", back.Fingerprint);
        Assert.Equal("Desk", back.Name);
        store.Clear();
        Assert.Null(store.Load());
    }

    [Fact]
    public void Theme_and_a_kept_answer_round_trip_through_the_file_store()
    {
        var files = new MemoryFileStore();
        var data = PhoneData.Beside(new ConnectionStore("/phone/connection.json", files));
        Assert.Equal(Themes.Dark.Id, data.LoadTheme().Id);
        data.SaveTheme(Themes.Light);
        Assert.Equal(Themes.Light.Id, data.LoadTheme().Id);

        data.Answers.Put("http://pc:47817", "agents", null, "[1,2]");
        var got = data.Answers.Get("http://pc:47817", "agents", null);
        Assert.NotNull(got);
        Assert.Equal("[1,2]", got!.Value.Answer!.ToJsonString().Replace(" ", ""));
        Assert.Single(files.Files(data.Answers.Folder, "*.json"));
        data.Answers.Clear();
        Assert.Null(data.Answers.Get("http://pc:47817", "agents", null));
    }
}
