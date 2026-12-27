using Darg.Core.Platform;
using Darg.Core.Platform.Adapters;

namespace Darg.Core.Projects.Adapters;

public static class ProjectDataSeams
{
    public static IFileStore Files => DiskFileStore.Instance;
}
