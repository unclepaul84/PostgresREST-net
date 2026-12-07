using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using PostgresREST.Helpers;
using PostgresREST.Services;

namespace PostgresREST.Tests;

[Collection(PostgresCollection.Name)]
public sealed class DatabaseRoleMappingTests(PostgresFixture fixture)
{
    [Fact]
    public async Task MappingEnforcesRlsForCrudFunctionsAndProceduresAndDoesNotLeakPooledContext()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var reader = "reader\"_" + suffix;
        var writer = "writer_" + suffix;
        await using var app = await fixture.CreateAsync(
            configure: AddAuthentication,
            configureOptions: options => options.DatabaseRoleMapping = Mapping(reader, writer),
            initializeDatabase: connection => SetupAsync(connection, reader, writer),
            pooled: true);

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client.GetAsync("/secured")).StatusCode);
        SetIdentity(app.Client, "reader", "a", "secret");
        var response = await app.Client.GetAsync("/secured?order_by=id");
        var rows = await app.JsonAsync(response);
        Assert.Equal(new[] { "a" }, rows.EnumerateArray().Select(row => row.GetProperty("tenant").GetString()));
        Assert.Equal("1", Assert.Single(response.Headers.GetValues("X-Total-Count")));
        Assert.Equal(1, Assert.Single((await app.PostAsync("/_fn/visible_secured", new { })).EnumerateArray())
            .GetProperty("result").GetInt32());

        var context = Assert.Single((await app.PostAsync("/_fn/request_context", new { })).EnumerateArray())
            .GetProperty("result").GetString()!;
        Assert.Contains("\"tenant\":[\"a\"]", context);
        Assert.DoesNotContain("secret", context);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Client.PostAsJsonAsync("/secured", new { id = 3, tenant = "a" })).StatusCode);
        await AssertCleanAsync(app);

        SetIdentity(app.Client, "writer,alias", "a", "secret");
        await app.PostAsync("/secured", new { id = 3, tenant = "a" });
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Client.PostAsJsonAsync("/secured", new { id = 4, tenant = "b" })).StatusCode);
        Assert.Equal(0, (await app.PutAsync("/secured/2", new { tenant = "a" })).GetProperty("affected").GetInt32());
        Assert.Equal(1, (await app.PutAsync("/secured/3", new { tenant = "a" })).GetProperty("affected").GetInt32());
        Assert.Equal(0, (await app.JsonAsync(await app.Client.DeleteAsync("/secured/2"))).GetProperty("affected").GetInt32());
        Assert.Equal(1, (await app.JsonAsync(await app.Client.DeleteAsync("/secured/3"))).GetProperty("affected").GetInt32());

        await app.PostAsync("/_sp/commit_context", new { });
        Assert.Equal(writer + ":a:1", await app.ScalarAsync<string>("SELECT value FROM context_audit"));
        await AssertCleanAsync(app);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Client.PostAsJsonAsync("/_sp/fail_context", new { })).StatusCode);
        await AssertCleanAsync(app);

        var database = app.Services.GetRequiredService<RequestDatabaseContext>();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var request = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("db_role", "writer")], "test")),
            RequestAborted = cancellation.Token
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => database.ExecuteAsync(request, true, async conn =>
        {
            await using var command = new NpgsqlCommand("CALL public.wait_context()", conn);
            await command.ExecuteNonQueryAsync(cancellation.Token);
            return true;
        }));
        await AssertCleanAsync(app);

        request.RequestAborted = CancellationToken.None;
        await Assert.ThrowsAnyAsync<Exception>(() => database.ExecuteAsync(request, true, async conn =>
        {
            await using var command = new NpgsqlCommand("SELECT pg_terminate_backend(pg_backend_pid())", conn);
            await command.ExecuteNonQueryAsync();
            return true;
        }));
        await AssertCleanAsync(app);

        SetIdentity(app.Client, "reader", "b", "secret");
        rows = await app.GetAsync("/secured");
        Assert.Equal("b", Assert.Single(rows.EnumerateArray()).GetProperty("tenant").GetString());
        await AssertCleanAsync(app);
    }

    [Fact]
    public async Task ValidatedJwtClaimsSelectTheDatabaseRole()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var reader = "reader_" + suffix;
        var writer = "writer_" + suffix;
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("integration-test-signing-key-not-for-production"));
        await using var app = await fixture.CreateAsync(
            configure: services => services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true, ValidIssuer = "test-issuer",
                        ValidateAudience = true, ValidAudience = "test-audience",
                        ValidateIssuerSigningKey = true, IssuerSigningKey = key,
                        ValidateLifetime = true
                    };
                }),
            configureOptions: options =>
            {
                var mapping = Mapping(reader, writer);
                mapping.DefaultRole = reader;
                options.DatabaseRoleMapping = mapping;
            },
            initializeDatabase: connection => SetupAsync(connection, reader, writer));
        var handler = new JwtSecurityTokenHandler();
        string Token(SecurityKey signingKey, bool includeRole = true) => handler.WriteToken(new JwtSecurityToken(
            issuer: "test-issuer", audience: "test-audience",
            claims: includeRole
                ? [new Claim("db_role", "reader"), new Claim("tenant", "a")]
                : [new Claim("tenant", "a")],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256)));
        app.Client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key));
        Assert.Equal("a", Assert.Single((await app.GetAsync("/secured")).EnumerateArray()).GetProperty("tenant").GetString());
        app.Client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, includeRole: false));
        Assert.Equal("a", Assert.Single((await app.GetAsync("/secured")).EnumerateArray()).GetProperty("tenant").GetString());
        var wrongKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("different-integration-signing-key-not-for-production"));
        app.Client.DefaultRequestHeaders.Authorization = new("Bearer", Token(wrongKey, includeRole: false));
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client.GetAsync("/secured")).StatusCode);
    }

    [Fact]
    public async Task MappingRejectsMissingAndAmbiguousRolesAndPreservesSelectedClaimValues()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var reader = "reader_" + suffix;
        var writer = "writer_" + suffix;
        await using var app = await fixture.CreateAsync(
            configure: AddAuthentication,
            configureOptions: options => options.DatabaseRoleMapping = Mapping(reader, writer),
            initializeDatabase: connection => SetupAsync(connection, reader, writer), pooled: true);

        SetIdentity(app.Client, "unknown", "a", "secret");
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.GetAsync("/secured")).StatusCode);
        SetIdentity(app.Client, ",", "a", "secret");
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.GetAsync("/secured")).StatusCode);
        SetIdentity(app.Client, "reader,writer", "a", "secret");
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.GetAsync("/secured")).StatusCode);
        SetIdentity(app.Client, "READER", "a", "secret");
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.GetAsync("/secured")).StatusCode);
        SetIdentity(app.Client, "bad", "a", "secret");
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Client.GetAsync("/secured")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Client.PostAsJsonAsync("/_sp/commit_context", new { })).StatusCode);
        await AssertCleanAsync(app);
        SetIdentity(app.Client, "truncated", "a", "secret");
        Assert.Equal(HttpStatusCode.InternalServerError, (await app.Client.GetAsync("/secured")).StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, (await app.Client.PostAsJsonAsync("/_sp/commit_context", new { })).StatusCode);
        await AssertCleanAsync(app);
        SetIdentity(app.Client, "reader", "a,b", "secret");
        Assert.Equal(2, (await app.GetAsync("/secured")).GetArrayLength());
        SetIdentity(app.Client, "reader", "a'); DROP TABLE public.secured; --", "secret");
        Assert.Empty((await app.GetAsync("/secured")).EnumerateArray());
        SetIdentity(app.Client, "reader", "", "secret");
        var json = Assert.Single((await app.PostAsync("/_fn/request_context", new { })).EnumerateArray())
            .GetProperty("result").GetString()!;
        Assert.DoesNotContain("\"tenant\"", json);
        Assert.DoesNotContain("secret", json);
    }

    [Fact]
    public async Task DefaultRoleAppliesOnlyWhenNoRoleMatchesAndStillEnforcesRls()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var reader = "reader_" + suffix;
        var writer = "writer_" + suffix;
        await using var app = await fixture.CreateAsync(
            configure: AddAuthentication,
            configureOptions: options =>
            {
                var mapping = Mapping(reader, writer);
                mapping.DefaultRole = reader;
                options.DatabaseRoleMapping = mapping;
            },
            initializeDatabase: connection => SetupAsync(connection, reader, writer), pooled: true);

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client.GetAsync("/secured")).StatusCode);
        var database = app.Services.GetRequiredService<RequestDatabaseContext>();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            database.ExecuteAsync(new DefaultHttpContext(), false, _ => Task.FromResult(true)));

        SetIdentity(app.Client, ",", "a", "secret");
        var response = await app.Client.GetAsync("/secured");
        var rows = await app.JsonAsync(response);
        Assert.Equal("1", Assert.Single(response.Headers.GetValues("X-Total-Count")));
        Assert.Equal("a", Assert.Single(rows.EnumerateArray()).GetProperty("tenant").GetString());
        Assert.Equal(1, Assert.Single((await app.PostAsync("/_fn/visible_secured", new { })).EnumerateArray())
            .GetProperty("result").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Client.PostAsJsonAsync("/secured", new { id = 3, tenant = "a" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Client.PostAsJsonAsync("/_sp/commit_context", new { })).StatusCode);
        await AssertCleanAsync(app);

        SetIdentity(app.Client, "unknown", "b", "secret");
        Assert.Equal("b", Assert.Single((await app.GetAsync("/secured")).EnumerateArray()).GetProperty("tenant").GetString());
        SetIdentity(app.Client, "writer,unknown", "a", "secret");
        await app.PostAsync("/secured", new { id = 3, tenant = "a" });
        await app.PostAsync("/_sp/commit_context", new { });
        Assert.Equal(writer + ":a:2", await app.ScalarAsync<string>("SELECT value FROM context_audit"));
        await AssertCleanAsync(app);
        SetIdentity(app.Client, "reader,writer", "a", "secret");
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.GetAsync("/secured")).StatusCode);
        SetIdentity(app.Client, "bad", "a", "secret");
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Client.GetAsync("/secured")).StatusCode);
        await AssertCleanAsync(app);
    }

    private static DatabaseRoleMapping Mapping(string reader, string writer) => new()
    {
        ClaimType = "db_role",
        Roles = new()
        {
            ["reader"] = reader, ["writer"] = writer, ["alias"] = writer,
            ["bad"] = "missing_" + reader, ["truncated"] = LongRole(reader) + "extra"
        },
        ExposedClaims = ["tenant", "db_role"]
    };

    private static string LongRole(string reader) => ("long_" + reader).PadRight(63, 'x')[..63];

    private static void AddAuthentication(IServiceCollection services) =>
        services.AddAuthentication(RoleTestAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, RoleTestAuthenticationHandler>(RoleTestAuthenticationHandler.SchemeName, _ => { });

    private static void SetIdentity(HttpClient client, string roles, string tenants, string secret)
    {
        client.DefaultRequestHeaders.Remove("X-Roles");
        client.DefaultRequestHeaders.Remove("X-Tenants");
        client.DefaultRequestHeaders.Remove("X-Secret");
        client.DefaultRequestHeaders.Add("X-Roles", roles);
        if (tenants.Length != 0) client.DefaultRequestHeaders.Add("X-Tenants", tenants);
        client.DefaultRequestHeaders.Add("X-Secret", secret);
    }

    private static async Task SetupAsync(NpgsqlConnection connection, string reader, string writer)
    {
        var longRole = Sql.Quote(LongRole(reader));
        reader = Sql.Quote(reader);
        writer = Sql.Quote(writer);
        var sql = $"""
            CREATE ROLE {reader} NOLOGIN;
            CREATE ROLE {writer} NOLOGIN;
            CREATE ROLE {longRole} NOLOGIN;
            CREATE TABLE public.secured (id integer PRIMARY KEY, tenant text NOT NULL);
            INSERT INTO public.secured VALUES (1, 'a'), (2, 'b');
            ALTER TABLE public.secured ENABLE ROW LEVEL SECURITY;
            CREATE POLICY tenant_policy ON public.secured
                USING ((current_setting('request.jwt.claims', true)::jsonb->'tenant') ? tenant)
                WITH CHECK ((current_setting('request.jwt.claims', true)::jsonb->'tenant') ? tenant);
            CREATE TABLE public.context_audit (value text);
            CREATE FUNCTION public.request_context() RETURNS text LANGUAGE sql
                AS $$ SELECT current_setting('request.jwt.claims', true) $$;
            CREATE FUNCTION public.visible_secured() RETURNS integer LANGUAGE sql
                AS $$ SELECT count(*)::integer FROM public.secured $$;
            CREATE PROCEDURE public.commit_context() LANGUAGE plpgsql AS $$
                BEGIN
                    COMMIT;
                    INSERT INTO public.context_audit VALUES
                        (current_user::text || ':' || (current_setting('request.jwt.claims')::jsonb->'tenant'->>0)
                         || ':' || (SELECT count(*) FROM public.secured)::text);
                END $$;
            CREATE PROCEDURE public.fail_context() LANGUAGE plpgsql AS $$
                BEGIN COMMIT; RAISE EXCEPTION 'expected failure'; END $$;
            CREATE PROCEDURE public.wait_context() LANGUAGE plpgsql AS $$
                BEGIN PERFORM pg_sleep(30); END $$;
            GRANT USAGE ON SCHEMA public TO {reader}, {writer};
            GRANT SELECT ON public.secured TO {reader}, {writer};
            GRANT INSERT, UPDATE, DELETE ON public.secured TO {writer};
            GRANT INSERT ON public.context_audit TO {writer};
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task AssertCleanAsync(TestApplication app)
    {
        var source = app.Services.GetRequiredService<NpgsqlDataSource>();
        await using var connection = await source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT current_user::text, current_setting('request.jwt.claims', true)", connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("postgres", reader.GetString(0));
        Assert.True(reader.IsDBNull(1) || reader.GetString(1) == "");
    }
}

internal sealed class RoleTestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "RoleTest";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Roles", out var roles))
            return Task.FromResult(AuthenticateResult.NoResult());
        var claims = roles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => new Claim("db_role", value)).ToList();
        claims.AddRange(Request.Headers["X-Tenants"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => new Claim("tenant", value)));
        claims.Add(new Claim("secret", Request.Headers["X-Secret"].ToString()));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        principal.AddIdentity(new ClaimsIdentity([new Claim("db_role", "writer"), new Claim("tenant", "untrusted")]));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}
