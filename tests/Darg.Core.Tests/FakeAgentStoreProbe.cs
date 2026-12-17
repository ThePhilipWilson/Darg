using Darg.Core.Agents;

namespace Darg.Core.Tests;

/// <summary>An <see cref="IAgentStoreProbe"/> a test sets one callback on (WOR-0544; each was a static hook on AgentStore). Handed to the calls
/// it watches, so tests no longer take turns on shared state. <see cref="Off"/> stops it calling anything, for a late writer.</summary>
public sealed class FakeAgentStoreProbe : IAgentStoreProbe
{
    public Action<string>? OnRead { get; set; }
    public Action<string>? BeforeWrite { get; set; }
    public Action<string>? BeforeDelete { get; set; }
    public Action<string>? OnTokens { get; set; }
    public Action<string>? BeforeAttempt { get; set; }

    /// <summary>Calls nothing from now on.</summary>
    public void Off() { OnRead = BeforeWrite = BeforeDelete = OnTokens = BeforeAttempt = null; }

    void IAgentStoreProbe.Read(string file) => OnRead?.Invoke(file);
    void IAgentStoreProbe.BeforeWrite(string path) => BeforeWrite?.Invoke(path);
    void IAgentStoreProbe.BeforeDelete(string file) => BeforeDelete?.Invoke(file);
    void IAgentStoreProbe.Tokens(string folder) => OnTokens?.Invoke(folder);
    void IAgentStoreProbe.BeforeAttempt(string path) => BeforeAttempt?.Invoke(path);
}
