using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace PostgresREST.Tests;

[Collection(PostgresCollection.Name)]
public sealed class TypeTests(PostgresFixture fixture)
{
    [Fact]
    public async Task DecimalBooleanUuidJsonAndArraysRoundTripWithoutLoss()
    {
        await using var app = await fixture.CreateAsync();
        var token = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        const decimal price = 12345678901234567890.12345678m;
        var body = new
        {
            name = "O'Brien <tag> ; DROP TABLE items; --",
            quantity = -17,
            price,
            enabled = false,
            token,
            payload = new { text = "quoted \" value", nested = new { enabled = true }, values = new[] { 1, 2 } },
            tags = new[] { "a,b", "quote\"", "O'Brien", "::: 日本語" },
            scores = new[] { int.MinValue, 0, int.MaxValue }
        };
        var inserted = await app.PostAsync("/items", body);
        var loaded = Assert.Single((await app.GetAsync("/items?id=4")).EnumerateArray());
        foreach (var row in new[] { inserted, loaded })
        {
            Assert.Equal(price, row.GetProperty("price").GetDecimal());
            Assert.False(row.GetProperty("enabled").GetBoolean());
            Assert.Equal(token, row.GetProperty("token").GetGuid());
            Assert.Equal(body.name, row.GetProperty("name").GetString());
            Assert.Equal(body.tags, row.GetProperty("tags").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.Equal(body.scores, row.GetProperty("scores").EnumerateArray().Select(x => x.GetInt32()).ToArray());
            Assert.Equal("quoted \" value", row.GetProperty("payload").GetProperty("text").GetString());
            Assert.True(row.GetProperty("payload").GetProperty("nested").GetProperty("enabled").GetBoolean());
        }
        Assert.Equal(price, await app.ScalarAsync<decimal>("SELECT price FROM items WHERE item_key=4"));
        Assert.Equal(4L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
    }

    [Fact]
    public async Task WritableTimestampsKeepUtcInstantSeparateFromUnspecifiedWallClock()
    {
        await using var app = await fixture.CreateAsync();
        var row = await app.PostAsync("/items", new
        {
            name = "Times",
            created_at = "2025-06-01T12:34:56+02:00",
            local_time = "2025-06-01T12:34:56",
            event_date = "2025-06-01"
        });
        Assert.Equal(DateTimeOffset.Parse("2025-06-01T10:34:56Z"),
            DateTimeOffset.Parse(row.GetProperty("created_at").GetString()!, CultureInfo.InvariantCulture));
        var wallClock = DateTime.Parse(row.GetProperty("local_time").GetString()!,
            CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        Assert.Equal(DateTimeKind.Unspecified, wallClock.Kind);
        Assert.Equal(new DateTime(2025, 6, 1, 12, 34, 56), wallClock);
        Assert.Equal("2025-06-01", row.GetProperty("event_date").GetString());

        await app.PutAsync("/items/4", new
        {
            created_at = "2025-07-02T08:00:00Z",
            local_time = "2025-07-02T08:00:00",
            event_date = "2025-07-02"
        });
        var updated = Assert.Single((await app.GetAsync("/items?id=4")).EnumerateArray());
        Assert.Equal(DateTimeOffset.Parse("2025-07-02T08:00:00Z"),
            DateTimeOffset.Parse(updated.GetProperty("created_at").GetString()!, CultureInfo.InvariantCulture));
        Assert.Equal(DateTimeKind.Unspecified, DateTime.Parse(updated.GetProperty("local_time").GetString()!,
            CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).Kind);
        Assert.Equal(new DateTime(2025, 7, 2, 8, 0, 0, DateTimeKind.Utc),
            await app.ScalarAsync<DateTime>("SELECT created_at FROM items WHERE item_key=4"));
        Assert.Equal(new DateTime(2025, 7, 2, 8, 0, 0),
            await app.ScalarAsync<DateTime>("SELECT local_time FROM items WHERE item_key=4"));
    }

    [Fact]
    public async Task ExplicitNullAndEmptyArraysAreDifferentFromOmittedDefaults()
    {
        await using var app = await fixture.CreateAsync();
        var row = await app.PostAsync("/items", new
        {
            name = "Nulls",
            note = (string?)null,
            token = (Guid?)null,
            local_time = (string?)null,
            event_date = (string?)null,
            payload = (object?)null,
            tags = Array.Empty<string>(),
            scores = Array.Empty<int>()
        });
        foreach (var name in new[] { "note", "token", "local_time", "event_date", "payload" })
            Assert.Equal(JsonValueKind.Null, row.GetProperty(name).ValueKind);
        Assert.Empty(row.GetProperty("tags").EnumerateArray());
        Assert.Empty(row.GetProperty("scores").EnumerateArray());
        Assert.True(row.GetProperty("enabled").GetBoolean());
        await app.JsonAsync(await app.Client.PostAsJsonAsync("/items",
            new { name = "Bad null", enabled = (bool?)null }), HttpStatusCode.BadRequest);
        await app.PutAsync("/items/4", new { tags = (string[]?)null, scores = (int[]?)null });
        var updated = Assert.Single((await app.GetAsync("/items?id=4")).EnumerateArray());
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("tags").ValueKind);
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("scores").ValueKind);
    }

    [Theory]
    [InlineData("01/02/2025")]
    [InlineData("tomorrow")]
    [InlineData("2025-99-99")]
    public async Task AmbiguousAndInvalidDatesAreRejected(string date)
    {
        await using var app = await fixture.CreateAsync();
        await app.JsonAsync(await app.Client.PostAsJsonAsync("/items", new { name = "Bad date", event_date = date }),
            HttpStatusCode.BadRequest);
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
    }

    [Theory]
    [InlineData("created_at", "2025-06-01T12:00:00")]
    [InlineData("local_time", "2025-06-01T12:00:00Z")]
    [InlineData("local_time", "2025-06-01T12:00:00+02:00")]
    public async Task TimestampTimezoneRequirementsAreEnforced(string field, string value)
    {
        await using var app = await fixture.CreateAsync();
        var body = new Dictionary<string, object> { ["name"] = "Wrong timezone", [field] = value };
        await app.JsonAsync(await app.Client.PostAsJsonAsync("/items", body), HttpStatusCode.BadRequest);
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
    }

    [Fact]
    public async Task UnspecifiedSqlStyleTimestampIsWritableAndFilterable()
    {
        await using var app = await fixture.CreateAsync();
        await app.PostAsync("/items", new { name = "SQL time", local_time = "2025-08-09 10:11:12" });
        var row = Assert.Single((await app.GetAsync("/items?local_time=2025-08-09%2010%3A11%3A12")).EnumerateArray());
        Assert.Equal("SQL time", row.GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("""{"name":"json string","payload":"text scalar"}""", JsonValueKind.String)]
    [InlineData("""{"name":"json boolean","payload":true}""", JsonValueKind.True)]
    [InlineData("""{"name":"json number","payload":123.45}""", JsonValueKind.Number)]
    [InlineData("""{"name":"json array","payload":[1,"two",null]}""", JsonValueKind.Array)]
    public async Task JsonbPreservesScalarAndArrayJsonKinds(string json, JsonValueKind expected)
    {
        await using var app = await fixture.CreateAsync();
        var row = await app.JsonAsync(await app.Client.PostAsync("/items",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json")));
        Assert.Equal(expected, row.GetProperty("payload").ValueKind);
        var loaded = Assert.Single((await app.GetAsync("/items?id=4")).EnumerateArray());
        Assert.Equal(row.GetProperty("payload").GetRawText(), loaded.GetProperty("payload").GetRawText());
    }
}
