namespace PostgresREST;

public sealed class PostgresRestOptions
{
    public string ConnectionString { get; set; } = "";
    public string Schema { get; set; } = "public";
    public string? OpenIdAuthority { get; set; }
    public string? Audience { get; set; }
    public bool RequireAuthentication { get; set; }
}
