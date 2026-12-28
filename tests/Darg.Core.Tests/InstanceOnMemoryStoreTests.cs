using Darg.Core.Projects;

namespace Darg.Core.Tests;

public sealed class InstanceOnMemoryStoreTests
{
    [Fact]
    public void The_old_folder_moves_to_Darg_and_a_link_is_left_at_the_old_path()
    {
        var files = new MemoryFileStore();
        files.WriteAllText(@"X:\app\Workbench\home\instance.json", "{}");
        var junction = new FakeJunction();
        InstanceConfig.MigrateFromWorkbench(@"X:\app", files, junction);
        Assert.True(files.Exists(@"X:\app\Darg\home\instance.json"));
        Assert.False(files.Exists(@"X:\app\Workbench\home\instance.json"));
        Assert.True(files.IsLink(@"X:\app\Workbench"));
        Assert.Empty(junction.Made);
    }

    [Fact]
    public void A_folder_already_linked_is_left_alone()
    {
        var files = new MemoryFileStore();
        files.WriteAllText(@"X:\app\Darg\home\instance.json", "{}");
        files.TryLink(@"X:\app\Workbench", @"X:\app\Darg");
        InstanceConfig.MigrateFromWorkbench(@"X:\app", files, new FakeJunction());
        Assert.True(files.Exists(@"X:\app\Darg\home\instance.json"));
    }

    [Fact]
    public void A_config_saves_and_loads_through_the_store()
    {
        var files = new MemoryFileStore();
        new InstanceConfig { Name = "n", Shell = "pwsh" }.Save(@"X:\inst", files);
        Assert.True(files.Exists(@"X:\inst\instance.json"));
        Assert.Equal("pwsh", InstanceConfig.Load(@"X:\inst", files).Shell);
    }
}
