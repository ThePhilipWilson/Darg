using Darg.Core.Platform;
using Darg.Core.Platform.Adapters;

namespace Darg.Core.Projects.Adapters;

public static class InstanceSeams
{
    public static IFileStore Files => DiskFileStore.Instance;
}
