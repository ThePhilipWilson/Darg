using Darg.Core;

namespace Darg.Desktop.ViewModels;

public sealed class RepoChoice(string path)
{
    public string Path { get; } = path;
    public string Name { get; } = ProjectConfig.RepoName(path);
    public override string ToString() => Name;
}
