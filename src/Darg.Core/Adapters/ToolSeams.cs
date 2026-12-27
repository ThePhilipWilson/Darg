namespace Darg.Core.Projects.Adapters;

public static class ToolSeams
{
    public static IToolNetwork Network => HttpToolNetwork.Instance;
}