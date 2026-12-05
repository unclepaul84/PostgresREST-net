using PostgresREST;
using PostgresREST.Contracts.Policy;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddPostgresREST(options =>
{
    options.ConnectionString = Environment.GetEnvironmentVariable("POSTGRES_REST_DB_CONNECTION")
        ?? throw new InvalidOperationException("POSTGRES_REST_DB_CONNECTION must be set.");
    options.Schema = Environment.GetEnvironmentVariable("POSTGRES_REST_SCHEMA") ?? "public";
    options.OpenIdAuthority = Environment.GetEnvironmentVariable("POSTGRES_REST_OPEN_ID_SERVER");
    options.Audience = Environment.GetEnvironmentVariable("POSTGRES_REST_AUDIENCE");
});
var policyFile = Environment.GetEnvironmentVariable("POSTGRES_REST_POLICY_FILE");
if (!string.IsNullOrWhiteSpace(policyFile))
{
    builder.Services.AddSingleton<IPolicy>(new PolicyParser().Parse(await File.ReadAllTextAsync(policyFile)).Policy);
}
var app = builder.Build();
await app.MapPostgresRESTAsync();
app.Run();
