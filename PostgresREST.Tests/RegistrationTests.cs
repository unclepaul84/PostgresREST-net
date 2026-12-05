using Microsoft.Extensions.DependencyInjection;
using PostgresREST.Contracts.Policy;

namespace PostgresREST.Tests;

public sealed class RegistrationTests
{
    [Fact]
    public void ConcretePolicyRegistrationIsAvailableThroughPolicyInterface()
    {
        var policy = new Policy { ExcludedTables = ["private"] };
        var services = new ServiceCollection();
        services.AddPostgresREST(options => options.ConnectionString = "Host=localhost;Database=example");
        services.AddSingleton(policy);
        using var provider = services.BuildServiceProvider();

        Assert.Same(policy, provider.GetRequiredService<IPolicy>());
    }

    [Fact]
    public void ExplicitPolicyInterfaceRegistrationIsNotOverridden()
    {
        var policy = new Policy { ExcludedTables = ["private"] };
        var services = new ServiceCollection();
        services.AddSingleton<IPolicy>(policy);
        services.AddPostgresREST(options => options.ConnectionString = "Host=localhost;Database=example");
        using var provider = services.BuildServiceProvider();

        Assert.Same(policy, provider.GetRequiredService<IPolicy>());
    }
}
