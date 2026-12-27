using Darg.Core.Platform;
using Darg.Core.Platform.Adapters;

namespace Darg.Core.Agents.Adapters;

public static class AgentStoreSeams
{
    public static IFileStore Files => DiskFileStore.Instance;
}
