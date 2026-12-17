namespace Darg.Core.Platform.Adapters;

public static class DiskProjectData
{
    public static bool IsSynced(string dargFolder) => ProjectData.IsSynced(DiskFileStore.Instance, dargFolder);
}