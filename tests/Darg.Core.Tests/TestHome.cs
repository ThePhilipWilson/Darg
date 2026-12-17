namespace Darg.Core.Tests;

/// <summary>A user home folder for tests that don't care about one (WOR-0537: <see cref="AgentStore.Folder"/> and the rest
/// take it with no default). It is outside the temp folder, so no test's path is made a <c>{home}</c> token by it; a test that
/// is about the home folder makes its own.</summary>
static class TestHome
{
    public static readonly string Folder = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "darg-test-home-unused");
}