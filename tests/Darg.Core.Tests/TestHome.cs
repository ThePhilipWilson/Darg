namespace Darg.Core.Tests;

static class TestHome
{
    public static readonly string Folder = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "darg-test-home-unused");
}