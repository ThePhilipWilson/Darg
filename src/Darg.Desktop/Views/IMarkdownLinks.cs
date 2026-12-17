namespace Darg.Desktop.Views;

/// <summary>What the app does with a link in markdown it draws (WOR-0544; each was a static callback the window set). The window gives
/// <see cref="MarkdownView.LinksProperty"/> its own, inherited by every view under it.</summary>
public interface IMarkdownLinks
{
    /// <summary>Open a card's panel by its ID (WOR-0158); false when no project has it.</summary>
    bool OpenCard(string id);
    /// <summary>Open a web or mail link, or a picture, the way the desktop does.</summary>
    bool OpenExternal(string target);
    /// <summary>Open an agent on the Agents page by its id (WOR-0287); false when no project has it.</summary>
    bool OpenAgent(string id);
    /// <summary>Open a link to a markdown file (relative to the work in hand, or absolute) in the Docs viewer (WOR-0192).</summary>
    bool OpenDoc(string link);
    /// <summary>The full path of the file a path in a reply names, when it exists here (WOR-0261), else null.</summary>
    string? FindFile(string path);
    /// <summary>Whether a prefix (WOR) is one of the instance's boards', so a bare WOR-0158 in the text is linked to its card.</summary>
    bool IsCardPrefix(string prefix);
}
