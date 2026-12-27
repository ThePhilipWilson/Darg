namespace Darg.Desktop.Views;

public interface IMarkdownLinks
{
    bool OpenCard(string id);
    bool OpenExternal(string target);
    bool OpenAgent(string id);
    bool OpenDoc(string link);
    string? FindFile(string path);
    bool IsCardPrefix(string prefix);
    Darg.Core.Platform.IFileStore Files { get; }
}
