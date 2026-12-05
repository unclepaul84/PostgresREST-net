using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace PostgresREST.Tests;

[Collection(PostgresCollection.Name)]
public sealed class CrudTests(PostgresFixture fixture)
{
    [Fact]
    public async Task IdentityCrudReturnsInsertedRowAndPersistsUpdatesAndDeletes()
    {
        await using var app = await fixture.CreateAsync();
        var inserted = await app.PostAsync("/items", new { name = "New", quantity = 8 });
        Assert.Equal(JsonValueKind.Object, inserted.ValueKind);
        Assert.Equal(4, inserted.GetProperty("item_key").GetInt32());
        Assert.Equal("4", inserted.GetProperty("id").GetString());
        Assert.Equal(16, inserted.GetProperty("doubled").GetInt32());
        Assert.True(inserted.GetProperty("enabled").GetBoolean());
        Assert.Equal(0m, inserted.GetProperty("price").GetDecimal());
        Assert.NotEmpty(inserted.GetProperty("created_at").GetString()!);

        var update = await app.PutAsync("/items/4", new { name = "Updated", quantity = 9, note = (string?)null });
        Assert.Equal(1, update.GetProperty("affected").GetInt32());
        var row = Assert.Single((await app.GetAsync("/items?id=4")).EnumerateArray());
        Assert.Equal("Updated", row.GetProperty("name").GetString());
        Assert.Equal(18, row.GetProperty("doubled").GetInt32());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("note").ValueKind);
        Assert.Equal("Updated", await app.ScalarAsync<string>("SELECT name FROM items WHERE item_key=4"));

        var deleted = await app.JsonAsync(await app.Client.DeleteAsync("/items/4"));
        Assert.Equal(1, deleted.GetProperty("affected").GetInt32());
        Assert.Empty((await app.GetAsync("/items?id=4")).EnumerateArray());
        Assert.Equal(0L, await app.ScalarAsync<long>("SELECT count(*) FROM items WHERE item_key=4"));
    }

    [Fact]
    public async Task ExplicitIdentityKeyIsWritableOnInsertButNeverOnUpdate()
    {
        await using var app = await fixture.CreateAsync();
        var row = await app.PostAsync("/items", new { item_key = 100, name = "Explicit" });
        Assert.Equal("100", row.GetProperty("id").GetString());
        await app.JsonAsync(await app.Client.PutAsJsonAsync("/items/100", new { item_key = 101 }),
            HttpStatusCode.BadRequest);
        Assert.Equal("Explicit", await app.ScalarAsync<string>("SELECT name FROM items WHERE item_key=100"));
    }

    [Fact]
    public async Task AlwaysGeneratedIdentityRejectsExplicitWrites()
    {
        await using var app = await fixture.CreateAsync();
        var row = await app.PostAsync("/always_identity", new { name = "Generated" });
        Assert.Equal("1", row.GetProperty("id").GetString());
        var invalid = await app.Client.PostAsJsonAsync("/always_identity", new { item_key = 20, name = "Explicit" });
        await app.JsonAsync(invalid, HttpStatusCode.BadRequest);
        Assert.Equal(1L, await app.ScalarAsync<long>("SELECT count(*) FROM always_identity"));
    }

    [Fact]
    public async Task UuidDefaultAndExplicitKeysSupportCompleteCrud()
    {
        await using var app = await fixture.CreateAsync();
        var generated = await app.PostAsync("/uuid_items", new { });
        var key = generated.GetProperty("item_key").GetGuid();
        Assert.NotEqual(Guid.Empty, key);
        Assert.Equal(key.ToString(), generated.GetProperty("id").GetString());
        var explicitKey = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var explicitRow = await app.PostAsync("/uuid_items", new { item_key = explicitKey, name = "Explicit UUID" });
        Assert.Equal(explicitKey, explicitRow.GetProperty("item_key").GetGuid());
        Assert.Equal(1, (await app.PutAsync($"/uuid_items/{key}", new { name = "Changed" }))
            .GetProperty("affected").GetInt32());
        Assert.Equal("Changed", Assert.Single((await app.GetAsync($"/uuid_items?id={key}"))
            .EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(1, (await app.JsonAsync(await app.Client.DeleteAsync($"/uuid_items/{key}")))
            .GetProperty("affected").GetInt32());
        Assert.Equal(1L, await app.ScalarAsync<long>("SELECT count(*) FROM uuid_items"));
    }

    [Fact]
    public async Task CompositeIdUsesPrimaryKeyOrderNotColumnOrderAndTargetsOneRow()
    {
        await using var app = await fixture.CreateAsync();
        var row = await app.PostAsync("/composite_items", new { left_key = 11, right_key = "north", value = "new" });
        Assert.Equal("north:::11", row.GetProperty("id").GetString());
        var existing = Assert.Single((await app.GetAsync("/composite_items?id=east%3A%3A%3A7")).EnumerateArray());
        Assert.Equal("first", existing.GetProperty("value").GetString());
        Assert.Equal(1, (await app.PutAsync("/composite_items/east:::7", new { value = "changed" }))
            .GetProperty("affected").GetInt32());
        Assert.Equal("second", await app.ScalarAsync<string>(
            "SELECT value FROM composite_items WHERE right_key='west' AND left_key=7"));
        Assert.Equal(1, (await app.JsonAsync(await app.Client.DeleteAsync("/composite_items/east:::7")))
            .GetProperty("affected").GetInt32());
        Assert.Equal(2L, await app.ScalarAsync<long>("SELECT count(*) FROM composite_items"));
    }

    [Theory]
    [InlineData("east")]
    [InlineData("east:::7:::extra")]
    [InlineData("east:::not-an-integer")]
    public async Task InvalidCompositeKeysAreRejectedForReadsUpdatesAndDeletes(string key)
    {
        await using var app = await fixture.CreateAsync();
        var encoded = Uri.EscapeDataString(key);
        await app.JsonAsync(await app.Client.GetAsync($"/composite_items?id={encoded}"), HttpStatusCode.BadRequest);
        await app.JsonAsync(await app.Client.PutAsJsonAsync($"/composite_items/{encoded}", new { value = "bad" }),
            HttpStatusCode.BadRequest);
        await app.JsonAsync(await app.Client.DeleteAsync($"/composite_items/{encoded}"), HttpStatusCode.BadRequest);
        Assert.Equal(2L, await app.ScalarAsync<long>("SELECT count(*) FROM composite_items"));
    }

    [Fact]
    public async Task EmptyBodyUsesDatabaseDefaultsWithoutInventingValues()
    {
        await using var app = await fixture.CreateAsync();
        var row = await app.PostAsync("/defaults_only", new { });
        Assert.Equal("database default", row.GetProperty("label").GetString());
        Assert.Equal("1", row.GetProperty("id").GetString());
        Assert.NotEmpty(row.GetProperty("created_at").GetString()!);
        Assert.Equal(1L, await app.ScalarAsync<long>("SELECT count(*) FROM defaults_only"));
        await app.JsonAsync(await app.Client.PostAsJsonAsync("/items", new { }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SyntheticIdIsIgnoredButPhysicalIdRemainsWritableAndTyped()
    {
        await using var app = await fixture.CreateAsync();
        var row = await app.PostAsync("/items", new { id = "ignored", name = "Synthetic" });
        Assert.Equal("4", row.GetProperty("id").GetString());
        Assert.Equal(1, (await app.PutAsync("/items/4", new { id = "also ignored", name = "Updated" }))
            .GetProperty("affected").GetInt32());
        var physical = await app.PostAsync("/physical_id", new { id = 10, name = "Real" });
        Assert.Equal("10", physical.GetProperty("id").GetString());
        Assert.Equal(10, await app.ScalarAsync<int>("SELECT id FROM physical_id WHERE name='Real'"));
        await app.JsonAsync(await app.Client.PutAsJsonAsync("/physical_id/10", new { id = 11 }),
            HttpStatusCode.BadRequest);
        Assert.Equal("Real", Assert.Single((await app.GetAsync("/physical_id?id=10")).EnumerateArray())
            .GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("""{"name":"bad","doubled":40}""")]
    [InlineData("""{"name":"bad","unknown":1}""")]
    [InlineData("""{"name":"bad","Name":"wrong case"}""")]
    [InlineData("""{"name":null}""")]
    [InlineData("""{"name":"bad","quantity":"not a number"}""")]
    [InlineData("""{"name":"bad","token":"invalid uuid"}""")]
    [InlineData("""{"name":"bad","created_at":"not a timestamp"}""")]
    [InlineData("""{"name":"bad","event_date":"invalid date"}""")]
    [InlineData("""{"name":"bad","quantity":2147483648}""")]
    [InlineData("""{"name":"bad","scores":["not an integer"]}""")]
    public async Task InvalidInsertIsBadRequestAndDoesNotMutateDatabase(string json)
    {
        await using var app = await fixture.CreateAsync();
        await app.JsonAsync(await app.Client.PostAsync("/items",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json")), HttpStatusCode.BadRequest);
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
    }

    [Theory]
    [InlineData("""{"doubled":40}""")]
    [InlineData("""{"item_key":2}""")]
    [InlineData("""{"unknown":1}""")]
    [InlineData("""{"name":null}""")]
    [InlineData("""{"quantity":"invalid"}""")]
    public async Task InvalidUpdateIsBadRequestAndLeavesOriginalRecordIntact(string json)
    {
        await using var app = await fixture.CreateAsync();
        await app.JsonAsync(await app.Client.PutAsync("/items/1",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json")), HttpStatusCode.BadRequest);
        Assert.Equal("Alpha", await app.ScalarAsync<string>("SELECT name FROM items WHERE item_key=1"));
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT quantity FROM items WHERE item_key=1"));
    }

    [Fact]
    public async Task DuplicatePrimaryKeyIsBadRequestRatherThanServerFailure()
    {
        await using var app = await fixture.CreateAsync();
        await app.JsonAsync(await app.Client.PostAsJsonAsync("/items", new { item_key = 1, name = "Duplicate" }),
            HttpStatusCode.BadRequest);
        Assert.Equal("Alpha", await app.ScalarAsync<string>("SELECT name FROM items WHERE item_key=1"));
    }

    [Fact]
    public async Task MissingRowsReturnEmptyArrayOrZeroAffected()
    {
        await using var app = await fixture.CreateAsync();
        Assert.Empty((await app.GetAsync("/items?id=9999")).EnumerateArray());
        Assert.Equal(0, (await app.PutAsync("/items/9999", new { name = "Absent" }))
            .GetProperty("affected").GetInt32());
        Assert.Equal(0, (await app.JsonAsync(await app.Client.DeleteAsync("/items/9999")))
            .GetProperty("affected").GetInt32());
    }

    [Fact]
    public async Task UnsupportedDatabaseTypeFailsExplicitlyAtStartup()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.CreateAsync(includeUnsupportedTable: true));
        Assert.Contains("Unsupported PostgreSQL type", error.Message);
        Assert.Contains("unsupported.location", error.Message);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("{ invalid json }")]
    public async Task NonObjectOrMalformedBodiesAreBadRequestForWritesAndRoutines(string json)
    {
        await using var app = await fixture.CreateAsync();
        foreach (var path in new[] { "/items", "/_fn/add_numbers", "/_sp/no_output" })
            await app.JsonAsync(await app.Client.PostAsync(path,
                new StringContent(json, System.Text.Encoding.UTF8, "application/json")), HttpStatusCode.BadRequest);
        await app.JsonAsync(await app.Client.PutAsync("/items/1",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json")), HttpStatusCode.BadRequest);
        Assert.Equal("Alpha", await app.ScalarAsync<string>("SELECT name FROM items WHERE item_key=1"));
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
        Assert.Equal(0L, await app.ScalarAsync<long>("SELECT count(*) FROM defaults_only"));
    }
}
