using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace PostgresREST.Tests;

[Collection(PostgresCollection.Name)]
public sealed class QueryTests(PostgresFixture fixture)
{
    private static string Filter(string field, string operation, object? value) =>
        Uri.EscapeDataString(JsonSerializer.Serialize(new[] { new { field, @operator = operation, value } }));

    [Fact]
    public async Task OrderingPaginationAndTotalCountReferToMatchingRowsBeforePagination()
    {
        await using var app = await fixture.CreateAsync();
        var response = await app.Client.GetAsync("/items?enabled=true&order_by=item_key&order_dir=desc&limit=1&offset=1");
        var rows = await app.JsonAsync(response);
        Assert.Equal(1, Assert.Single(rows.EnumerateArray()).GetProperty("item_key").GetInt32());
        Assert.Equal("2", Assert.Single(response.Headers.GetValues("X-Total-Count")));
        var ascending = await app.GetAsync("/items?order_by=name&order_dir=asc");
        Assert.Equal(new[] { "Alpha", "Alpine", "Beta" }, ascending.EnumerateArray()
            .Select(x => x.GetProperty("name").GetString()).ToArray());
        var descending = await app.GetAsync("/items?order_by=quantity&order_dir=desc");
        Assert.Equal(new[] { 5, 0, -2 }, descending.EnumerateArray()
            .Select(x => x.GetProperty("quantity").GetInt32()).ToArray());
        Assert.Empty((await app.GetAsync("/items?offset=9999")).EnumerateArray());
    }

    [Fact]
    public async Task ViewsAreReadOnlyAndQueryable()
    {
        await using var app = await fixture.CreateAsync(initializeDatabase: async connection =>
        {
            await using var cmd = new Npgsql.NpgsqlCommand(
                "CREATE VIEW public.enabled_items AS SELECT item_key, name FROM public.items WHERE enabled", connection);
            await cmd.ExecuteNonQueryAsync();
        });
        var rows = await app.GetAsync("/enabled_items?order_by=item_key");
        Assert.Equal(2, rows.GetArrayLength());
        Assert.False(rows[0].TryGetProperty("id", out _));
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Client.GetAsync("/enabled_items?id=1")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await app.Client.PostAsJsonAsync("/enabled_items", new { name = "x" })).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await app.Client.DeleteAsync("/enabled_items/1")).StatusCode);
        var paths = (await app.GetAsync("/swagger/v1/swagger.json")).GetProperty("paths");
        var path = paths.GetProperty("/enabled_items");
        Assert.True(path.TryGetProperty("get", out _));
        Assert.False(path.TryGetProperty("post", out _));
        Assert.False(paths.TryGetProperty("/enabled_items/{id}", out _));
    }

    [Fact]
    public async Task DefaultAndMaximumLimitBoundResultsToOneThousand()
    {
        await using var app = await fixture.CreateAsync();
        var defaultResponse = await app.Client.GetAsync("/pages?order_by=key");
        var rows = await app.JsonAsync(defaultResponse);
        Assert.Equal(1000, rows.GetArrayLength());
        Assert.Equal(1, rows[0].GetProperty("key").GetInt32());
        Assert.Equal(1000, rows[999].GetProperty("key").GetInt32());
        Assert.Equal("1005", Assert.Single(defaultResponse.Headers.GetValues("X-Total-Count")));
        Assert.Equal(1000, (await app.GetAsync("/pages?limit=100000")).GetArrayLength());
        var emptyResponse = await app.Client.GetAsync("/pages?limit=0");
        Assert.Empty((await app.JsonAsync(emptyResponse)).EnumerateArray());
        Assert.Equal("1005", Assert.Single(emptyResponse.Headers.GetValues("X-Total-Count")));
    }

    [Theory]
    [InlineData("quantity", "=", 0, "1")]
    [InlineData("quantity", ">", 0, "2")]
    [InlineData("quantity", "<", 0, "3")]
    [InlineData("quantity", ">=", 0, "1,2")]
    [InlineData("quantity", "<=", 0, "1,3")]
    [InlineData("quantity", "<>", 0, "2,3")]
    [InlineData("name", "LIKE", "Al%", "1,3")]
    public async Task JsonFiltersImplementEverySupportedOperator(string field, string operation, object value,
        string expectedKeys)
    {
        await using var app = await fixture.CreateAsync();
        var rows = await app.GetAsync($"/items?filter={Filter(field, operation, value)}&order_by=item_key");
        Assert.Equal(expectedKeys.Split(',').Select(int.Parse), rows.EnumerateArray()
            .Select(x => x.GetProperty("item_key").GetInt32()));
    }

    [Theory]
    [InlineData("enabled=false", 2)]
    [InlineData("quantity=0", 1)]
    [InlineData("quantity=-2", 3)]
    [InlineData("price=12.50000000", 2)]
    [InlineData("token=11111111-1111-1111-1111-111111111111", 1)]
    [InlineData("event_date=2025-01-02", 2)]
    [InlineData("local_time=2025-01-03T09%3A30%3A00", 3)]
    [InlineData("name=Beta", 2)]
    [InlineData("note=O%27Brien%20%3A%3A%3A%20%25%20_", 1)]
    [InlineData("id=1", 1)]
    [InlineData("payload=%7B%22kind%22%3A%22first%22%7D", 1)]
    [InlineData("tags=%5B%22one%22%2C%22two%22%5D", 1)]
    [InlineData("scores=%5B1%2C2%5D", 1)]
    public async Task DirectFiltersUseColumnTypesAndTreatSpecialCharactersAsData(string query, int key)
    {
        await using var app = await fixture.CreateAsync();
        var row = Assert.Single((await app.GetAsync($"/items?{query}")).EnumerateArray());
        Assert.Equal(key, row.GetProperty("item_key").GetInt32());
    }

    [Fact]
    public async Task DirectAndJsonFiltersCombineWithAndAndEmptyMatchesHaveZeroCount()
    {
        await using var app = await fixture.CreateAsync();
        var row = Assert.Single((await app.GetAsync(
            $"/items?enabled=true&filter={Filter("quantity", "<", 0)}")).EnumerateArray());
        Assert.Equal(3, row.GetProperty("item_key").GetInt32());
        var response = await app.Client.GetAsync("/items?name=absent");
        Assert.Empty((await app.JsonAsync(response)).EnumerateArray());
        Assert.Equal("0", Assert.Single(response.Headers.GetValues("X-Total-Count")));
    }

    [Fact]
    public async Task JsonNullFiltersUseSqlNullSemanticsAndCompositeIdFiltersUseOrderedKeys()
    {
        await using var app = await fixture.CreateAsync();
        var nullRow = Assert.Single((await app.GetAsync($"/items?filter={Filter("note", "=", null)}"))
            .EnumerateArray());
        Assert.Equal(2, nullRow.GetProperty("item_key").GetInt32());
        Assert.Equal(2, (await app.GetAsync($"/items?filter={Filter("note", "<>", null)}")).GetArrayLength());
        var composite = Assert.Single((await app.GetAsync(
            $"/composite_items?filter={Filter("id", "=", "west:::7")}")).EnumerateArray());
        Assert.Equal("second", composite.GetProperty("value").GetString());
        await app.JsonAsync(await app.Client.GetAsync($"/items?filter={Filter("note", ">", null)}"),
            HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("limit=-1")]
    [InlineData("offset=-1")]
    [InlineData("limit=abc")]
    [InlineData("offset=abc")]
    [InlineData("limit=1.5")]
    [InlineData("limit=9999999999999999999999999999")]
    [InlineData("order_by=unknown")]
    [InlineData("order_by=Name")]
    [InlineData("order_dir=sideways")]
    [InlineData("unknown=value")]
    [InlineData("Name=Alpha")]
    [InlineData("quantity=invalid")]
    [InlineData("enabled=not-bool")]
    [InlineData("token=bad-uuid")]
    [InlineData("event_date=not-date")]
    [InlineData("id=not-number")]
    [InlineData("id=1%3A%3A%3A2")]
    [InlineData("filter=invalid-json")]
    [InlineData("filter=%7B%7D")]
    [InlineData("filter=%5Bnull%5D")]
    public async Task InvalidPaginationIdentifiersAndTypedFiltersReturnBadRequest(string query)
    {
        await using var app = await fixture.CreateAsync();
        await app.JsonAsync(await app.Client.GetAsync($"/items?{query}"), HttpStatusCode.BadRequest);
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
    }

    [Theory]
    [InlineData("unknown", "=", 1)]
    [InlineData("Name", "=", "Alpha")]
    [InlineData("quantity", "IN", 1)]
    [InlineData("quantity", "= OR 1=1 --", 1)]
    [InlineData("quantity", "=", "invalid integer")]
    public async Task InvalidJsonFilterFieldsOperatorsAndTypesReturnBadRequest(
        string field, string operation, object value)
    {
        await using var app = await fixture.CreateAsync();
        await app.JsonAsync(await app.Client.GetAsync($"/items?filter={Filter(field, operation, value)}"),
            HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("order_by=item_key%3B%20DROP%20TABLE%20items%3B--")]
    [InlineData("order_dir=desc%3B%20DROP%20TABLE%20items%3B--")]
    [InlineData("quantity=0%20OR%201%3D1")]
    [InlineData("item_key%22%20OR%201%3D1--=1")]
    public async Task SqlInjectionInStructuralOrTypedInputsIsRejected(string query)
    {
        await using var app = await fixture.CreateAsync();
        await app.JsonAsync(await app.Client.GetAsync($"/items?{query}"), HttpStatusCode.BadRequest);
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
    }

    [Fact]
    public async Task SqlInjectionInTextValuesIsParameterizedAndDoesNotBroadenResults()
    {
        await using var app = await fixture.CreateAsync();
        const string injection = "' OR 1=1; DROP TABLE items; --";
        Assert.Empty((await app.GetAsync($"/items?name={Uri.EscapeDataString(injection)}")).EnumerateArray());
        Assert.Empty((await app.GetAsync($"/items?filter={Filter("name", "=", injection)}")).EnumerateArray());
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
    }

    [Fact]
    public async Task CorsPreflightAndActualResponsesAllowBrowserAccess()
    {
        await using var app = await fixture.CreateAsync();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/items");
        request.Headers.Add("Origin", "https://client.example");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type");
        using var response = await app.Client.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode);
        Assert.Contains(response.Headers.GetValues("Access-Control-Allow-Origin"),
            value => value is "*" or "https://client.example");
        Assert.Contains("POST", string.Join(",", response.Headers.GetValues("Access-Control-Allow-Methods")));
        using var get = new HttpRequestMessage(HttpMethod.Get, "/items");
        get.Headers.Add("Origin", "https://client.example");
        using var actual = await app.Client.SendAsync(get);
        Assert.Equal(HttpStatusCode.OK, actual.StatusCode);
        Assert.True(actual.Headers.Contains("Access-Control-Allow-Origin"));
    }
}
