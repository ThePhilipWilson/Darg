using Darg.Core.Platform;
using Darg.Core.Platform.Adapters;

namespace Darg.Core.Git.Adapters;

public static class RepoSeams
{
    public static IFileStore Files => DiskFileStore.Instance;
}
