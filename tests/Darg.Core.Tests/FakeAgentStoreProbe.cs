using Darg.Core.Agents;

namespace Darg.Core.Tests;

public sealed class FakeAgentStoreProbe : IAgentStoreProbe
{
    public TimeProvider? Clock { get; set; }
    TimeProvider IAgentStoreProbe.Clock => Clock ?? TimeProvider.System;
    public Action<string>? OnRead { get; set; }
    public Action<string>? BeforeWrite { get; set; }
    public Action<string>? BeforeDelete { get; set; }
    public Action<string>? OnTokens { get; set; }
    public Action<string>? BeforeAttempt { get; set; }

    public void Off() { OnRead = BeforeWrite = BeforeDelete = OnTokens = BeforeAttempt = null; }

    void IAgentStoreProbe.Read(string file) => OnRead?.Invoke(file);
    void IAgentStoreProbe.BeforeWrite(string path) => BeforeWrite?.Invoke(path);
    void IAgentStoreProbe.BeforeDelete(string file) => BeforeDelete?.Invoke(file);
    void IAgentStoreProbe.Tokens(string folder) => OnTokens?.Invoke(folder);
    void IAgentStoreProbe.BeforeAttempt(string path) => BeforeAttempt?.Invoke(path);
}
