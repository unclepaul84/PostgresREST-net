using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PostgresREST.Contracts.Policy;
using PostgresREST.Models;
using PostgresREST.Services;

namespace PostgresREST.Tests;

[Collection(PostgresCollection.Name)]
public sealed class SchemaAndOpenApiTests(PostgresFixture fixture)
{
    [Fact]
    public async Task SnapshotPreservesOrderedPrimaryKeysWritableMetadataAndComments()
    {
        await using var app = await fixture.CreateAsync();
        var snapshot = await app.Services.GetRequiredService<PostgresSchemaExplorer>().GetSnapshotAsync();
        var items = Assert.Single(snapshot.Tables, table => table.Name == "items");
        Assert.Equal(new[] { "item_key" }, items.PrimaryKeys.Select(column => column.Name));
        var key = Assert.Single(items.Columns, column => column.Name == "item_key");
        Assert.True(key.IsIdentity);
        Assert.False(key.IsIdentityAlways);
        var alwaysIdentity = Assert.Single(snapshot.Tables, table => table.Name == "always_identity").PrimaryKeys[0];
        Assert.True(alwaysIdentity.IsIdentity);
        Assert.True(alwaysIdentity.IsIdentityAlways);
        Assert.True(Assert.Single(snapshot.Tables, table => table.Name == "uuid_items").PrimaryKeys[0].HasDefault);
        var generated = Assert.Single(items.Columns, column => column.Name == "doubled");
        Assert.True(generated.IsGenerated);
        var timestamp = Assert.Single(items.Columns, column => column.Name == "created_at");
        Assert.True(timestamp.HasDefault);
        Assert.False(timestamp.IsGenerated);
        var composite = Assert.Single(snapshot.Tables, table => table.Name == "composite_items");
        Assert.Equal(new[] { "right_key", "left_key" }, composite.PrimaryKeys.Select(column => column.Name));
        Assert.Equal(new[] { 1, 2 }, composite.PrimaryKeys.Select(column => column.PrimaryKeyOrder));
        Assert.True(CommentMetadata.Parse(items.Comment).IsProto);
        Assert.Equal("Inventory records", CommentMetadata.Parse(items.Comment).ProtoComment);
        var metadata = CommentMetadata.Parse(Assert.Single(items.Columns, column => column.Name == "quantity").Comment);
        Assert.Equal("Quantity status", metadata.ProtoComment);
        Assert.Equal(1, metadata.ParseEnumValues()["ACTIVE"]);
        Assert.DoesNotContain(snapshot.Tables, table => table.Name == "only_alternate");
        Assert.DoesNotContain(snapshot.Tables, table => table.Name == "no_pk");
    }

    [Fact]
    public async Task SnapshotIdentifiesRoutineArgumentsDefaultsOutputsAndDistinctOverloads()
    {
        await using var app = await fixture.CreateAsync();
        var snapshot = await app.Services.GetRequiredService<PostgresSchemaExplorer>().GetSnapshotAsync();
        var defaultEcho = Assert.Single(snapshot.Routines, routine => routine.Name == "default_echo");
        Assert.True(Assert.Single(defaultEcho.Arguments).HasDefault);
        Assert.Equal("/_fn/default_echo", defaultEcho.Path);
        var add = Assert.Single(snapshot.Routines, routine => routine.Name == "add_numbers");
        Assert.Equal(new[] { "a", "b" }, add.Arguments.Select(argument => argument.Name));
        Assert.All(add.Arguments, argument => Assert.False(argument.HasDefault));
        Assert.Equal("Add two numbers", CommentMetadata.Parse(add.Comment).ProtoComment);
        var procedure = Assert.Single(snapshot.Routines, routine => routine.Name == "with_output");
        Assert.Equal(new[] { "i", "o", "b" }, procedure.Arguments.Select(argument => argument.Mode));
        Assert.Equal(new[] { "value", "doubled", "running" }, procedure.Arguments.Select(argument => argument.Name));
        var overloads = snapshot.Routines.Where(routine => routine.Name == "overloaded").ToArray();
        Assert.Equal(2, overloads.Length);
        Assert.Equal(2, overloads.Select(routine => routine.SignatureId).Distinct().Count());
        Assert.All(overloads, routine =>
        {
            Assert.NotEmpty(routine.SignatureId);
            Assert.Equal("/_fn/overloaded/" + routine.SignatureId, routine.Path);
        });
    }

    [Fact]
    public async Task SwaggerRoutesMatchRuntimeAndSnapshotButNeverExposeTablesWithoutKeys()
    {
        await using var app = await fixture.CreateAsync();
        var swagger = await app.GetAsync("/swagger/v1/swagger.json");
        var paths = swagger.GetProperty("paths");
        foreach (var table in new[] { "items", "uuid_items", "composite_items", "defaults_only", "physical_id", "MixedCase" })
        {
            var collection = paths.GetProperty("/" + table);
            Assert.True(collection.TryGetProperty("get", out _));
            Assert.True(collection.TryGetProperty("post", out _));
            var item = paths.GetProperty("/" + table + "/{id}");
            Assert.True(item.TryGetProperty("put", out _));
            Assert.True(item.TryGetProperty("delete", out _));
        }
        Assert.False(paths.TryGetProperty("/no_pk", out _));
        Assert.False(paths.TryGetProperty("/no_pk/{id}", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/no_pk")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.PostAsJsonAsync("/no_pk", new { value = "bad" })).StatusCode);
        var snapshot = await app.Services.GetRequiredService<PostgresSchemaExplorer>().GetSnapshotAsync();
        foreach (var routine in snapshot.Routines)
        {
            var route = paths.GetProperty(routine.Path);
            Assert.True(route.TryGetProperty("post", out _));
            Assert.False(route.TryGetProperty("get", out _));
        }
        Assert.Equal(3, (await app.GetAsync("/items")).GetArrayLength());
    }

    [Fact]
    public async Task SwaggerPreservesEndpointsRegisteredByTheEmbeddingApplication()
    {
        await using var app = await fixture.CreateAsync(
            configureApplication: application => application.MapGet("/health", () => Results.Ok()));
        var paths = (await app.GetAsync("/swagger/v1/swagger.json")).GetProperty("paths");
        Assert.True(paths.GetProperty("/health").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty("/items").TryGetProperty("get", out _));
    }

    [Fact]
    public async Task SwaggerDescribesActualFilterParametersAndRoutineRequiredVersusDefaultArguments()
    {
        await using var app = await fixture.CreateAsync();
        var swagger = await app.GetAsync("/swagger/v1/swagger.json");
        var paths = swagger.GetProperty("paths");
        var parameters = paths.GetProperty("/items").GetProperty("get").GetProperty("parameters")
            .EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString()).ToArray();
        foreach (var name in new[] { "limit", "offset", "order_by", "order_dir", "filter" })
            Assert.Contains(name, parameters);
        JsonElement RequestSchema(string path) => RoutineTests.ResolveSchema(swagger, paths.GetProperty(path)
            .GetProperty("post").GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema"));
        var add = RequestSchema("/_fn/add_numbers");
        Assert.Equal(new[] { "a", "b" }, add.GetProperty("required").EnumerateArray()
            .Select(value => value.GetString()).Order());
        var echo = RequestSchema("/_fn/default_echo");
        Assert.True(echo.GetProperty("properties").TryGetProperty("value", out _));
        Assert.False(echo.TryGetProperty("required", out var required) &&
            required.EnumerateArray().Any(value => value.GetString() == "value"));
        var output = RequestSchema("/_sp/with_output");
        Assert.True(output.GetProperty("properties").TryGetProperty("running", out _));
        Assert.False(output.GetProperty("properties").TryGetProperty("doubled", out _));
        var insert = RequestSchema("/always_identity");
        Assert.False(insert.GetProperty("properties").TryGetProperty("item_key", out _));
    }

    [Fact]
    public async Task SelectedSchemaControlsDiscoveryCrudAndRoutineRoutes()
    {
        await using var app = await fixture.CreateAsync(schema: "alternate");
        var row = Assert.Single((await app.GetAsync("/items")).EnumerateArray());
        Assert.Equal(77, row.GetProperty("item_key").GetInt32());
        Assert.Equal("alternate schema", row.GetProperty("name").GetString());
        await app.PostAsync("/items", new { item_key = 88, name = "New alternate" });
        await app.PutAsync("/items/77", new { name = "Changed alternate" });
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM public.items"));
        Assert.Equal(2L, await app.ScalarAsync<long>("SELECT count(*) FROM alternate.items"));
        Assert.Equal("alternate", Assert.Single((await app.PostAsync("/_fn/schema_name", new { }))
            .EnumerateArray()).GetProperty("result").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/uuid_items")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.PostAsJsonAsync("/_fn/add_numbers",
            new { a = 1, b = 2 })).StatusCode);
        var snapshot = await app.Services.GetRequiredService<PostgresSchemaExplorer>().GetSnapshotAsync();
        Assert.Equal(new[] { "items", "only_alternate" }, snapshot.Tables.Select(table => table.Name).Order());
        Assert.Equal("schema_name", Assert.Single(snapshot.Routines).Name);
    }

    [Fact]
    public async Task QuotedIdentifiersArePreservedAndFieldValidationIsCaseSensitive()
    {
        await using var app = await fixture.CreateAsync();
        var row = Assert.Single((await app.GetAsync("/MixedCase?DisplayName=Exact%20case&order_by=Key"))
            .EnumerateArray());
        Assert.Equal(1, row.GetProperty("Key").GetInt32());
        Assert.Equal("1", row.GetProperty("id").GetString());
        await app.PostAsync("/MixedCase", new Dictionary<string, object> { ["Key"] = 2, ["DisplayName"] = "Second" });
        await app.PutAsync("/MixedCase/2", new Dictionary<string, object> { ["DisplayName"] = "Changed" });
        Assert.Equal("Changed", await app.ScalarAsync<string>("SELECT \"DisplayName\" FROM \"MixedCase\" WHERE \"Key\"=2"));
        await app.JsonAsync(await app.Client.GetAsync("/MixedCase?displayname=Second"), HttpStatusCode.BadRequest);
        await app.JsonAsync(await app.Client.GetAsync("/MixedCase?order_by=key"), HttpStatusCode.BadRequest);
        await app.JsonAsync(await app.Client.PostAsJsonAsync("/MixedCase", new { key = 3, displayname = "Wrong" }),
            HttpStatusCode.BadRequest);
        Assert.Equal(1, (await app.JsonAsync(await app.Client.DeleteAsync("/MixedCase/2")))
            .GetProperty("affected").GetInt32());
    }

    [Fact]
    public async Task SingletonPolicyExclusionsHideTablesAndBothRoutineKindsFromRuntimeAndSwagger()
    {
        var policy = new Policy
        {
            ExcludedTables = ["hidden"],
            ExcludedProcs = ["hidden_fn", "hidden_proc"]
        };
        await using var app = await fixture.CreateAsync(configure: services => services.AddSingleton<IPolicy>(policy));
        var paths = (await app.GetAsync("/swagger/v1/swagger.json")).GetProperty("paths");
        Assert.False(paths.TryGetProperty("/hidden", out _));
        Assert.False(paths.TryGetProperty("/hidden/{id}", out _));
        Assert.False(paths.TryGetProperty("/_fn/hidden_fn", out _));
        Assert.False(paths.TryGetProperty("/_sp/hidden_proc", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/hidden")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.PostAsJsonAsync("/hidden", new { id = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.PostAsJsonAsync("/_fn/hidden_fn", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.PostAsJsonAsync("/_sp/hidden_proc", new { })).StatusCode);
        Assert.Equal(1L, await app.ScalarAsync<long>("SELECT count(*) FROM hidden"));
        Assert.Equal(3, (await app.GetAsync("/items")).GetArrayLength());
    }

    [Fact]
    public async Task SignatureSpecificExclusionHidesOnlyOneOverload()
    {
        await using var discovery = await fixture.CreateAsync();
        var snapshot = await discovery.Services.GetRequiredService<PostgresSchemaExplorer>().GetSnapshotAsync();
        var excluded = Assert.Single(snapshot.Routines, routine => routine.Name == "overloaded" &&
            routine.Arguments.Single().DataType == "int4");
        var remaining = Assert.Single(snapshot.Routines, routine => routine.Name == "overloaded" &&
            routine.Arguments.Single().DataType == "text");
        var policy = new Policy { ExcludedProcs = [excluded.PolicyName] };
        await using var app = await fixture.CreateAsync(configure: services => services.AddSingleton<IPolicy>(policy));
        var paths = (await app.GetAsync("/swagger/v1/swagger.json")).GetProperty("paths");
        Assert.False(paths.TryGetProperty(excluded.Path, out _));
        Assert.True(paths.TryGetProperty(remaining.Path, out _));
        Assert.Equal(HttpStatusCode.NotFound,
            (await app.Client.PostAsJsonAsync(excluded.Path, new { value = 7 })).StatusCode);
        Assert.Equal("text:allowed", Assert.Single((await app.PostAsync(remaining.Path, new { value = "allowed" }))
            .EnumerateArray()).GetProperty("result").GetString());
    }
}
