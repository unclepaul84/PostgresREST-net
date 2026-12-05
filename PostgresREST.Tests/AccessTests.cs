using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PostgresREST.Contracts;
using PostgresREST.Contracts.Policy;
using PostgresREST.Models;

namespace PostgresREST.Tests;

[Collection(PostgresCollection.Name)]
public sealed class AccessTests(PostgresFixture fixture)
{
    [Fact]
    public async Task RequireAuthenticationChallengesEveryEndpointAndHonorsHostAuthenticationScheme()
    {
        await using var app = await fixture.CreateAsync(requireAuthentication: true, configure: services =>
            services.AddAuthentication(TestAuthenticationHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                    TestAuthenticationHandler.SchemeName, _ => { }));
        var responses = new[]
        {
            await app.Client.GetAsync("/items"),
            await app.Client.PostAsJsonAsync("/items", new { name = "unauthorized" }),
            await app.Client.PutAsJsonAsync("/items/1", new { name = "unauthorized" }),
            await app.Client.DeleteAsync("/items/1"),
            await app.Client.PostAsJsonAsync("/_fn/add_numbers", new { a = 1, b = 2 }),
            await app.Client.PostAsJsonAsync("/_sp/no_output", new { })
        };
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode));
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
        Assert.Equal(0L, await app.ScalarAsync<long>("SELECT count(*) FROM defaults_only"));
        app.Client.DefaultRequestHeaders.Add("X-Test-User", "alice");
        Assert.Equal(3, (await app.GetAsync("/items")).GetArrayLength());
        await app.PostAsync("/items", new { name = "authorized" });
        Assert.Equal(1, (await app.PutAsync("/items/4", new { name = "changed" })).GetProperty("affected").GetInt32());
        Assert.Equal(1, (await app.JsonAsync(await app.Client.DeleteAsync("/items/4"))).GetProperty("affected").GetInt32());
        await app.PostAsync("/_sp/no_output", new { });
        Assert.Equal(3, Assert.Single((await app.PostAsync("/_fn/add_numbers", new { a = 1, b = 2 }))
            .EnumerateArray()).GetProperty("result").GetInt32());
    }

    [Fact]
    public async Task AnonymousAccessWorksWhenAuthenticationIsNotRequired()
    {
        await using var app = await fixture.CreateAsync();
        Assert.Equal(3, (await app.GetAsync("/items")).GetArrayLength());
        Assert.Equal("4", (await app.PostAsync("/items", new { name = "anonymous" })).GetProperty("id").GetString());
    }

    [Fact]
    public async Task StandaloneHooksConstrainRowsRedactFieldsModifyBodiesAndProtectDeletes()
    {
        var validator = new RecordingAccessValidator { Modify = true };
        await using var app = await fixture.CreateAsync(configure: services =>
            services.AddSingleton<IAccessValidator>(validator));
        var response = await app.Client.GetAsync("/items?order_by=item_key");
        var rows = await app.JsonAsync(response);
        Assert.Equal(new[] { 1, 2 }, rows.EnumerateArray().Select(row => row.GetProperty("item_key").GetInt32()));
        Assert.Equal("2", Assert.Single(response.Headers.GetValues("X-Total-Count")));
        Assert.All(rows.EnumerateArray(), row => Assert.False(row.TryGetProperty("note", out _)));
        Assert.Empty((await app.GetAsync("/items?quantity=-2")).EnumerateArray());
        Assert.Contains("GET:items", validator.Calls);
        Assert.Contains("FILTER:items", validator.Calls);

        var inserted = await app.PostAsync("/items", new { name = "client supplied" });
        Assert.Equal("hooked insert", inserted.GetProperty("name").GetString());
        await app.PutAsync("/items/4", new { name = "client supplied" });
        Assert.Equal("hooked update", await app.ScalarAsync<string>("SELECT name FROM items WHERE item_key=4"));
        Assert.Equal(new[] { "item_key" }, validator.LastPrimaryKeys);
        Assert.Equal(new[] { "4" }, validator.LastIdParts);
        Assert.Equal(0, (await app.JsonAsync(await app.Client.DeleteAsync("/items/3"))).GetProperty("affected").GetInt32());
        Assert.Equal(1, (await app.JsonAsync(await app.Client.DeleteAsync("/items/4"))).GetProperty("affected").GetInt32());
        var sum = await app.PostAsync("/_fn/add_numbers", new { a = 1, b = 2 });
        Assert.Equal(12, Assert.Single(sum.EnumerateArray()).GetProperty("result").GetInt32());
        await app.PostAsync("/_sp/no_output", new { label = "client supplied" });
        Assert.Equal("hooked procedure", await app.ScalarAsync<string>("SELECT label FROM defaults_only"));
        foreach (var expected in new[] { "POST:items", "PUT:items", "DELETE:items", "ROUTINE:add_numbers", "ROUTINE:no_output" })
            Assert.Contains(expected, validator.Calls);
        Assert.True(validator.SawContext);
        Assert.True(validator.SawTypedRoutineArgument);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("FILTER")]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("ROUTINE")]
    public async Task HookAccessDenialsReturnForbiddenWithoutChangingDatabase(string denied)
    {
        var validator = new RecordingAccessValidator { Denied = denied };
        await using var app = await fixture.CreateAsync(configure: services =>
            services.AddSingleton<IAccessValidator>(validator));
        var response = denied switch
        {
            "GET" or "FILTER" => await app.Client.GetAsync("/items"),
            "POST" => await app.Client.PostAsJsonAsync("/items", new { name = "denied" }),
            "PUT" => await app.Client.PutAsJsonAsync("/items/1", new { name = "denied" }),
            "DELETE" => await app.Client.DeleteAsync("/items/1"),
            _ => await app.Client.PostAsJsonAsync("/_sp/no_output", new { })
        };
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Alpha", await app.ScalarAsync<string>("SELECT name FROM items WHERE item_key=1"));
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
        Assert.Equal(0L, await app.ScalarAsync<long>("SELECT count(*) FROM defaults_only"));
        if (denied == "ROUTINE")
            Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.PostAsJsonAsync("/_fn/add_numbers",
                new { a = 1, b = 2 })).StatusCode);
    }

    [Fact]
    public async Task WildcardPolicyDeniedVerbsOverrideWildcardAllowsWithoutDomainRbac()
    {
        var policy = new Policy
        {
            Rbac = new RbacConfiguration
            {
                AllowIfNotDefined = true,
                Tables =
                [
                    new TablePermission
                    {
                        Name = "items",
                        RoleActions = [new RoleTableAccess { Name = "*", AllowedVerbs = ["*"], DeniedVerbs = ["DELETE"] }]
                    }
                ],
                Procs =
                [
                    new ProcPermission
                    {
                        Name = "add_numbers",
                        RoleActions = [new RoleProcAccess { Name = "*", AllowedVerbs = ["POST"], DeniedVerbs = ["POST"] }]
                    }
                ]
            }
        };
        await using var app = await fixture.CreateAsync(configure: services => services.AddSingleton<IPolicy>(policy));
        Assert.Equal(3, (await app.GetAsync("/items")).GetArrayLength());
        await app.PostAsync("/items", new { name = "allowed" });
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.DeleteAsync("/items/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.PostAsJsonAsync("/_fn/add_numbers",
            new { a = 1, b = 2 })).StatusCode);
        Assert.Equal(4L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
    }

    [Fact]
    public async Task HookRejectsEntireWriteWhenOneOfSeveralColumnsIsForbidden()
    {
        var validator = new RecordingAccessValidator { DeniedColumn = "price" };
        await using var app = await fixture.CreateAsync(configure: services =>
            services.AddSingleton<IAccessValidator>(validator));
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.PostAsJsonAsync("/items",
            new { name = "allowed column", price = 9 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.PutAsJsonAsync("/items/1",
            new { name = "allowed column", price = 9 })).StatusCode);
        Assert.Equal("Alpha", await app.ScalarAsync<string>("SELECT name FROM items WHERE item_key=1"));
        Assert.Equal(0m, await app.ScalarAsync<decimal>("SELECT price FROM items WHERE item_key=1"));
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
    }

    [Fact]
    public async Task GlobalWildcardDeniedVerbBlocksAllVerbsAndHidesDocumentedOperations()
    {
        var policy = new Policy
        {
            Rbac = new RbacConfiguration
            {
                Tables =
                [
                    new TablePermission
                    {
                        Name = "items",
                        RoleActions = [new RoleTableAccess { Name = "*", AllowedVerbs = ["*"], DeniedVerbs = ["*"] }]
                    }
                ],
                Procs =
                [
                    new ProcPermission
                    {
                        Name = "add_numbers",
                        RoleActions = [new RoleProcAccess { Name = "*", AllowedVerbs = ["*"], DeniedVerbs = ["*"] }]
                    }
                ]
            }
        };
        await using var app = await fixture.CreateAsync(configure: services => services.AddSingleton<IPolicy>(policy));
        var responses = new[]
        {
            await app.Client.GetAsync("/items"),
            await app.Client.PostAsJsonAsync("/items", new { name = "denied" }),
            await app.Client.PutAsJsonAsync("/items/1", new { name = "denied" }),
            await app.Client.DeleteAsync("/items/1"),
            await app.Client.PostAsJsonAsync("/_fn/add_numbers", new { a = 1, b = 2 })
        };
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
        var paths = (await app.GetAsync("/swagger/v1/swagger.json")).GetProperty("paths");
        Assert.False(paths.TryGetProperty("/items", out _));
        Assert.False(paths.TryGetProperty("/items/{id}", out _));
        Assert.False(paths.TryGetProperty("/_fn/add_numbers", out _));
    }
}

internal sealed class TestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "StandaloneTest";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Request.Headers["X-Test-User"].ToString();
        if (string.IsNullOrEmpty(user))
            return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}

internal sealed class RecordingAccessValidator : IAccessValidator
{
    public bool Modify { get; init; }
    public string? Denied { get; init; }
    public string? DeniedColumn { get; init; }
    public List<string> Calls { get; } = [];
    public string[] LastPrimaryKeys { get; private set; } = [];
    public string[] LastIdParts { get; private set; } = [];
    public bool SawContext { get; private set; }
    public bool SawTypedRoutineArgument { get; private set; }

    private void Check(string operation, string table, IHttpContextAccessor accessor)
    {
        Calls.Add(operation + ":" + table);
        SawContext |= accessor.HttpContext is not null;
        if (operation == Denied)
            throw new UnauthorizedAccessException("Denied by standalone access validator");
    }

    public void Check_Access_and_Modify_WHERE_for_GET(IHttpContextAccessor accessor, string table,
        IImmutableDictionary<string, ColumnInfo> columns, List<ColumnInfo> pkColumns, List<string> conditions)
    {
        Check("GET", table, accessor);
        if (Modify && table == "items")
            conditions.Add("\"quantity\" >= 0");
    }

    public IEnumerable<dynamic> Filter_Response_for_GET(IHttpContextAccessor accessor, string table,
        IImmutableDictionary<string, ColumnInfo> columns, IEnumerable<dynamic> result)
    {
        Check("FILTER", table, accessor);
        if (!Modify)
            return result;
        return result.Select(row =>
        {
            var fields = (IDictionary<string, object>)row;
            return (dynamic)fields.Where(pair => pair.Key != "note").ToDictionary(pair => pair.Key, pair => pair.Value);
        }).ToArray();
    }

    public void Check_Access_and_Modify_BODY_for_POST(IHttpContextAccessor accessor, string table,
        IImmutableDictionary<string, ColumnInfo> columns, Dictionary<string, object> body)
    {
        Check("POST", table, accessor);
        if (DeniedColumn is not null && body.ContainsKey(DeniedColumn))
            throw new UnauthorizedAccessException("Column denied by standalone access validator");
        if (Modify)
            body["name"] = "hooked insert";
    }

    public void Check_Access_and_Modify_BODY_for_PUT(IHttpContextAccessor accessor, string table,
        IImmutableDictionary<string, ColumnInfo> columns, List<ColumnInfo> pkColumns, string[] idParts,
        Dictionary<string, object> body)
    {
        Check("PUT", table, accessor);
        if (DeniedColumn is not null && body.ContainsKey(DeniedColumn))
            throw new UnauthorizedAccessException("Column denied by standalone access validator");
        LastPrimaryKeys = pkColumns.Select(column => column.Name).ToArray();
        LastIdParts = idParts;
        if (Modify)
            body["name"] = "hooked update";
    }

    public void Check_Access_for_DELETE(IHttpContextAccessor accessor, string table,
        IImmutableDictionary<string, ColumnInfo> columns, List<ColumnInfo> pkColumns, string[] idParts,
        out string additionalFilter)
    {
        Check("DELETE", table, accessor);
        additionalFilter = Modify ? "\"quantity\" >= 0" : "";
    }

    public void Check_Access_for_StoredProcedure_POST(IHttpContextAccessor accessor, string procedureName,
        Dictionary<string, string> parameterLookup, Dictionary<string, object?> convertedParams)
    {
        Check("ROUTINE", procedureName, accessor);
        if (!Modify)
            return;
        if (procedureName == "add_numbers")
        {
            SawTypedRoutineArgument = convertedParams["a"] is int && parameterLookup.ContainsKey("a");
            convertedParams["a"] = 10;
        }
        if (procedureName == "no_output")
            convertedParams["label"] = "hooked procedure";
    }
}
