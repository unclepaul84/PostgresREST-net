using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PostgresREST;
using PostgresREST.Contracts.Policy;
using Testcontainers.PostgreSql;
using Xunit;

public sealed class PackageConsumptionTests
{
    [Fact]
    public async Task PackedLibrariesCanHostAnApiAgainstPostgres()
    {
        await using var database = new PostgreSqlBuilder("postgres:17.7-alpine").Build();
        await database.StartAsync();
        await using (var connection = new NpgsqlConnection(database.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "CREATE TABLE public.products (product_id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY, name text NOT NULL)", connection);
            await command.ExecuteNonQueryAsync();
        }
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPostgresREST(o => o.ConnectionString = database.GetConnectionString());
        builder.Services.AddSingleton<IPolicy>(new Policy());
        await using var app = builder.Build();
        await app.MapPostgresRESTAsync();
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var created = await client.PostAsJsonAsync("/products", new { name = "packed" });
        created.EnsureSuccessStatusCode();
        var rows = await client.GetFromJsonAsync<JsonElement[]>("/products");
        Assert.NotNull(rows);
        Assert.Equal("packed", Assert.Single(rows).GetProperty("name").GetString());
    }
}
