using Microsoft.Extensions.DependencyInjection;
using PostgresREST.Contracts.Policy;

namespace PostgresREST.Tests;

public sealed class RegistrationTests
{
    [Fact]
    public void RoleMappingRequiresValidConfigurationAndEnablesAuthentication()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => services.AddPostgresREST(options =>
        {
            options.ConnectionString = "Host=localhost;Database=example";
            options.DatabaseRoleMapping = new DatabaseRoleMapping();
        }));
        services = new ServiceCollection();
        services.AddPostgresREST(options =>
        {
            options.ConnectionString = "Host=localhost;Database=example";
            options.DatabaseRoleMapping = new DatabaseRoleMapping
            {
                ClaimType = "role",
                Roles = new() { ["reader"] = "db_reader" }
            };
        });
        using var provider = services.BuildServiceProvider();
        Assert.True(provider.GetRequiredService<PostgresRestOptions>().RequireAuthentication);
    }

    [Fact]
    public void RoleMappingRejectsDuplicateClaimsAndEmptyRoleNames()
    {
        var mapping = new DatabaseRoleMapping
        {
            ClaimType = "role",
            Roles = new() { ["reader"] = "db_reader" },
            ExposedClaims = ["tenant", "tenant"]
        };
        void Register() => new ServiceCollection().AddPostgresREST(options =>
        {
            options.ConnectionString = "Host=localhost;Database=example";
            options.DatabaseRoleMapping = mapping;
        });
        Assert.Throws<ArgumentException>(Register);
        mapping.ExposedClaims.Clear();
        mapping.Roles["reader"] = " ";
        Assert.Throws<ArgumentException>(Register);
        mapping.Roles["reader"] = "db_reader";
        mapping.DefaultRole = " ";
        Assert.Throws<ArgumentException>(Register);
    }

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
