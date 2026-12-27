namespace Darg.Core.Projects;

public sealed record ToolReply(int Status, string Body)
{
    public bool Ok => Status is >= 200 and < 300;
}

public interface IToolNetwork
{
    Task<ToolReply> Get(string url);

    Task<byte[]> GetBytes(string url);

    Task<ToolReply> PostJson(string url, string json);
}