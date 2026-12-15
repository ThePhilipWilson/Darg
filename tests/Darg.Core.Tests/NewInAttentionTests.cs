namespace Darg.Core.Tests;

/// <summary>WOR-0264: a card arriving in a board's For Human Attention column is new until its board is seen, its panel
/// opened or it leaves the column, and that holds across a restart (the file beside shown-boards).</summary>
public sealed class NewInAttentionTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("darg-fresh-").FullName;
    readonly string _boards, _file;
    static readonly string[] Columns = ["To Do", "In Progress", "QA Ready", BoardStore.AttentionName, "Done"];

    public NewInAttentionTests()
    {
        _boards = Directory.CreateDirectory(Path.Combine(_root, "boards")).FullName;
        _file = Path.Combine(_root, "attention-new.json");
        BoardStore.CreateBoard(DiskFileStore.Instance, _boards, "Main", Columns, "MAI");
        BoardStore.CreateBoard(DiskFileStore.Instance, _boards, "Side", Columns, "SID");
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    string Folder(string board) => Path.Combine(_boards, board);
    IEnumerable<Board> All() => BoardStore.List(DiskFileStore.Instance, _boards).Select(b => BoardStore.Load(DiskFileStore.Instance, Folder(b)));
    Card Make(string board, string title) => BoardStore.Create(DiskFileStore.Instance, Folder(board), title, "About it.");
    void To(string board, string id, string column) =>
        BoardStore.Move(DiskFileStore.Instance, Folder(board), id, BoardStore.Load(DiskFileStore.Instance, Folder(board)).Columns.First(c => c.Name == column).Id);

    [Fact]
    public void A_card_moved_into_attention_is_new_on_its_board_until_the_board_is_seen()
    {
        var a = Make("Main", "First");
        var fresh = new NewInAttention(DiskFileStore.Instance, _file);
        fresh.Read(All()); // the first read only learns
        Assert.Equal(0, fresh.Count);

        To("Main", a.Id, BoardStore.AttentionName);
        Assert.True(fresh.Read(All()));
        Assert.Equal([a.Id], fresh.On("Main"));
        Assert.Empty(fresh.On("Side"));
        Assert.Equal(1, fresh.Count);

        Assert.False(fresh.Seen("Side"));
        Assert.True(fresh.Seen("Main"));
        Assert.Equal(0, fresh.Count);
        fresh.Read(All()); // still in the column, but seen
        Assert.Equal(0, fresh.Count);
    }

    [Fact]
    public void A_card_leaving_the_column_or_opened_stops_being_new()
    {
        var a = Make("Main", "First");
        var b = Make("Side", "Second");
        var fresh = new NewInAttention(DiskFileStore.Instance, _file);
        fresh.Read(All());
        To("Main", a.Id, BoardStore.AttentionName);
        To("Side", b.Id, BoardStore.AttentionName);
        fresh.Read(All());
        Assert.Equal(2, fresh.Count);

        To("Main", a.Id, "Done"); // dealt with
        fresh.Read(All());
        Assert.Empty(fresh.On("Main"));
        Assert.True(fresh.SeenCard(b.Id)); // its panel opened
        Assert.Equal(0, fresh.Count);
    }

    [Fact]
    public void What_is_new_and_what_each_column_held_survive_a_restart()
    {
        var a = Make("Main", "First");
        var b = Make("Main", "Second");
        var fresh = new NewInAttention(DiskFileStore.Instance, _file);
        fresh.Read(All());
        To("Main", a.Id, BoardStore.AttentionName);
        fresh.Read(All());

        // closed; meanwhile another card lands
        To("Main", b.Id, BoardStore.AttentionName);
        var again = new NewInAttention(DiskFileStore.Instance, _file);
        again.Read(All());
        Assert.Equal([a.Id, b.Id], again.On("Main").Order());
    }

    [Fact]
    public void A_card_already_there_when_a_board_is_first_read_is_not_new()
    {
        var a = Make("Main", "First");
        To("Main", a.Id, BoardStore.AttentionName);
        var fresh = new NewInAttention(DiskFileStore.Instance, _file);
        fresh.Read(All());
        Assert.Equal(0, fresh.Count);
        Assert.Equal(0, new NewInAttention(DiskFileStore.Instance, _file).Count);
    }
}
