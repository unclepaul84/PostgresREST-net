namespace PostgresREST;

public sealed class PostgresRestOptions
{
    public string ConnectionString { get; set; } = "";
    public string Schema { get; set; } = "public";
    public string? OpenIdAuthority { get; set; }
    public string? Audience { get; set; }
    public bool RequireAuthentication { get; set; }
    public DatabaseRoleMapping? DatabaseRoleMapping { get; set; }
}

public sealed class DatabaseRoleMapping
{
    public string ClaimType { get; set; } = "";
    public Dictionary<string, string> Roles { get; set; } = new(StringComparer.Ordinal);
    public string? DefaultRole { get; set; }
    public List<string> ExposedClaims { get; set; } = [];
}
