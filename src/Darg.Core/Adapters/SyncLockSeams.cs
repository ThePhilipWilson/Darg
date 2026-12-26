using Darg.Core.Platform;
using Darg.Core.Platform.Adapters;

namespace Darg.Core.Sync.Adapters;

public static class SyncLockSeams
{
    public static IFileStore Files => DiskFileStore.Instance;

    public static IProcessProbe Processes => SystemProcessProbe.Instance;
}
