namespace Darg.Core.Platform.Adapters;

/// <summary>Whether a <c>.darg</c> folder is on its own branch, asked of the disk: for the sync round, the leaving check and
/// Auto-sync, whose work is git in that folder and have no file store of their own to hand (WOR-0513). The one place those
/// code paths reach <see cref="DiskFileStore"/>; a store-based caller uses <see cref="ProjectData.IsSynced"/> with its own.</summary>
public static class DiskProjectData
{
    public static bool IsSynced(string dargFolder) => ProjectData.IsSynced(DiskFileStore.Instance, dargFolder);
}