using Darg.Core.Platform.Adapters;

namespace Darg.Core.Tests;

/// <summary>One set of cases for every <see cref="IEnvironment"/>, so the fake can't drift from the real one (WOR-0498).</summary>
public abstract class EnvironmentContract
{
    /// <summary>A fresh environment in which <paramref name="name"/> is set to <paramref name="value"/> (null: not set).</summary>
    protected abstract IEnvironment Make(string name, string? value);

    const string Var = "DARG_TEST_ENV_CONTRACT";

    [Fact]
    public void A_variable_that_is_not_set_reads_null() => Assert.Null(Make(Var, null).Variable(Var));

    [Fact]
    public void A_variable_that_is_set_reads_its_value() => Assert.Equal("hello there", Make(Var, "hello there").Variable(Var));

    [Fact]
    public void The_machine_is_named_and_has_folders_and_a_process()
    {
        var env = Make(Var, null);
        Assert.NotEmpty(env.MachineName);
        Assert.NotEmpty(env.AppDataFolder);
        Assert.NotEmpty(env.UserProfileFolder);
        Assert.True(env.ProcessId > 0);
    }
}

public sealed class SystemEnvironmentContractTests : EnvironmentContract, IDisposable
{
    protected override IEnvironment Make(string name, string? value)
    {
        Environment.SetEnvironmentVariable(name, value);
        return new SystemEnvironment();
    }

    public void Dispose() => Environment.SetEnvironmentVariable("DARG_TEST_ENV_CONTRACT", null);

    [Fact]
    public void It_is_this_process() => Assert.Equal(Environment.ProcessId, new SystemEnvironment().ProcessId);
}

public sealed class FakeEnvironmentContractTests : EnvironmentContract
{
    protected override IEnvironment Make(string name, string? value)
    {
        var fake = new FakeEnvironment();
        if (value is not null) fake.Variables[name] = value;
        return fake;
    }

    [Fact]
    public void Exit_is_recorded_and_ends_nothing()
    {
        var fake = new FakeEnvironment();
        fake.Exit(3);
        Assert.Equal([3], fake.Exits);
        Assert.Equal(3, fake.ExitCode);
    }
}
