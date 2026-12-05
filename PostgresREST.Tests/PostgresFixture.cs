using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Testcontainers.PostgreSql;

namespace PostgresREST.Tests;

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Real PostgreSQL 17";
}

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17.6-alpine")
        .WithDatabase("postgres")
        .WithUsername("postgres")
        .WithPassword("integration-only-password")
        .Build();

    public Task InitializeAsync() => _container.StartAsync();
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public async Task<TestApplication> CreateAsync(
        string? schema = null,
        Action<IServiceCollection>? configure = null,
        bool requireAuthentication = false,
        bool includeUnsupportedTable = false,
        Action<WebApplication>? configureApplication = null,
        Action<PostgresRestOptions>? configureOptions = null,
        Func<NpgsqlConnection, Task>? initializeDatabase = null,
        bool pooled = false)
    {
        var database = "rest_" + Guid.NewGuid().ToString("N");
        await using (var admin = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = database,
            Pooling = pooled,
            MaxPoolSize = 1,
            NoResetOnClose = pooled
        }.ConnectionString;
        try
        {
            await using (var connection = new NpgsqlConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand(
                    await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database.sql")), connection);
                await command.ExecuteNonQueryAsync();
                if (includeUnsupportedTable)
                {
                    await using var unsupported = new NpgsqlCommand(
                        "CREATE TABLE public.unsupported (id integer PRIMARY KEY, location point)", connection);
                    await unsupported.ExecuteNonQueryAsync();
                }
                if (initializeDatabase is not null)
                    await initializeDatabase(connection);
            }

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Development",
                ApplicationName = typeof(TestApplication).Assembly.GetName().Name
            });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddPostgresREST(options =>
            {
                options.ConnectionString = connectionString;
                if (schema is not null)
                    options.Schema = schema;
                options.RequireAuthentication = requireAuthentication;
                configureOptions?.Invoke(options);
            });
            configure?.Invoke(builder.Services);
            var application = builder.Build();
            try
            {
                configureApplication?.Invoke(application);
                await application.MapPostgresRESTAsync();
                await application.StartAsync();
                return new TestApplication(application, connectionString, () => DropAsync(database));
            }
            catch
            {
                await application.DisposeAsync();
                throw;
            }
        }
        catch
        {
            await DropAsync(database);
            throw;
        }
    }

    private async Task DropAsync(string database)
    {
        await using var admin = new NpgsqlConnection(_container.GetConnectionString());
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }
}

public sealed class TestApplication : IAsyncDisposable
{
    private readonly WebApplication _application;
    private readonly Func<Task> _cleanup;
    public string ConnectionString { get; }
    public HttpClient Client { get; }
    public IServiceProvider Services => _application.Services;

    internal TestApplication(WebApplication application, string connectionString, Func<Task> cleanup)
    {
        _application = application;
        _cleanup = cleanup;
        ConnectionString = connectionString;
        Client = application.GetTestClient();
    }

    public async Task<JsonElement> JsonAsync(HttpResponseMessage response,
        HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected,
            $"Expected {(int)expected}, received {(int)response.StatusCode}: {text}");
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    public async Task<JsonElement> GetAsync(string path) =>
        await JsonAsync(await Client.GetAsync(path));

    public async Task<JsonElement> PostAsync(string path, object body) =>
        await JsonAsync(await Client.PostAsJsonAsync(path, body));

    public async Task<JsonElement> PutAsync(string path, object body) =>
        await JsonAsync(await Client.PutAsJsonAsync(path, body));

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        try
        {
            await _application.DisposeAsync();
        }
        finally
        {
            await _cleanup();
        }
    }
}
