using PostgresREST;
using PostgresREST.Contracts.Policy;
using System.Text.Json;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);
var roleMappingFile = Environment.GetEnvironmentVariable("POSTGRES_REST_ROLE_MAPPING_FILE");
DatabaseRoleMapping? roleMapping = null;
if (!string.IsNullOrWhiteSpace(roleMappingFile))
{
    roleMapping = JsonSerializer.Deserialize<DatabaseRoleMapping>(await File.ReadAllTextAsync(roleMappingFile),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow })
        ?? throw new InvalidOperationException("The database role mapping file must contain an object.");
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("POSTGRES_REST_OPEN_ID_SERVER")))
        throw new InvalidOperationException("POSTGRES_REST_OPEN_ID_SERVER is required when role mapping is enabled.");
}
builder.Services.AddPostgresREST(options =>
{
    options.ConnectionString = Environment.GetEnvironmentVariable("POSTGRES_REST_DB_CONNECTION")
        ?? throw new InvalidOperationException("POSTGRES_REST_DB_CONNECTION must be set.");
    options.Schema = Environment.GetEnvironmentVariable("POSTGRES_REST_SCHEMA") ?? "public";
    options.OpenIdAuthority = Environment.GetEnvironmentVariable("POSTGRES_REST_OPEN_ID_SERVER");
    options.Audience = Environment.GetEnvironmentVariable("POSTGRES_REST_AUDIENCE");
    options.DatabaseRoleMapping = roleMapping;
});
var policyFile = Environment.GetEnvironmentVariable("POSTGRES_REST_POLICY_FILE");
if (!string.IsNullOrWhiteSpace(policyFile))
{
    builder.Services.AddSingleton<IPolicy>(new PolicyParser().Parse(await File.ReadAllTextAsync(policyFile)).Policy);
}
var app = builder.Build();
await app.MapPostgresRESTAsync();
app.Run();
