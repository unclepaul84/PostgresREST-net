using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace PostgresREST.Tests;

[Collection(PostgresCollection.Name)]
public sealed class RoutineTests(PostgresFixture fixture)
{
    internal static JsonElement ResolveSchema(JsonElement document, JsonElement schema)
    {
        if (!schema.TryGetProperty("$ref", out var reference))
            return schema;
        var current = document;
        foreach (var part in reference.GetString()![2..].Split('/'))
            current = current.GetProperty(part.Replace("~1", "/").Replace("~0", "~"));
        return ResolveSchema(document, current);
    }

    private static async Task<string> OverloadPathAsync(TestApplication app, string prefix, string type)
    {
        var swagger = await app.GetAsync("/swagger/v1/swagger.json");
        var paths = swagger.GetProperty("paths").EnumerateObject()
            .Where(path => path.Name.StartsWith(prefix + "/", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, paths.Length);
        Assert.False(swagger.GetProperty("paths").TryGetProperty(prefix, out _));
        var matches = paths.Where(path =>
        {
            var schema = ResolveSchema(swagger, path.Value.GetProperty("post")
                .GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
                .GetProperty("schema"));
            return ResolveSchema(swagger, schema.GetProperty("properties").GetProperty("value"))
                .GetProperty("type").GetString() == type;
        }).ToArray();
        return Assert.Single(matches).Name;
    }

    [Fact]
    public async Task ScalarFunctionUsesPostAndReturnsArrayWithResultColumn()
    {
        await using var app = await fixture.CreateAsync();
        var result = await app.PostAsync("/_fn/add_numbers", new { a = 4, b = 7 });
        Assert.Equal(JsonValueKind.Array, result.ValueKind);
        Assert.Equal(11, Assert.Single(result.EnumerateArray()).GetProperty("result").GetInt32());
        var get = await app.Client.GetAsync("/_fn/add_numbers?a=4&b=7");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
    }

    [Fact]
    public async Task SetOfScalarAndTableAndRecordFunctionsUseNaturalColumnNames()
    {
        await using var app = await fixture.CreateAsync();
        var scalars = await app.PostAsync("/_fn/scalar_series", new { n = 3 });
        Assert.Equal(new[] { 1, 2, 3 }, scalars.EnumerateArray()
            .Select(row => row.GetProperty("scalar_series").GetInt32()));
        var table = await app.PostAsync("/_fn/table_rows", new { minimum = 1 });
        var row = Assert.Single(table.EnumerateArray());
        Assert.Equal(2, row.GetProperty("item_key").GetInt32());
        Assert.Equal("Beta", row.GetProperty("name").GetString());
        Assert.Equal(5, row.GetProperty("quantity").GetInt32());
        var records = await app.PostAsync("/_fn/record_rows", new { });
        Assert.Equal(3, records.GetArrayLength());
        Assert.Equal("Alpha", records[0].GetProperty("name").GetString());
        Assert.True(records[0].GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task RoutineDefaultsOnlyApplyToMissingArgumentsNotExplicitNull()
    {
        await using var app = await fixture.CreateAsync();
        Assert.Equal("fallback", Assert.Single((await app.PostAsync("/_fn/default_echo", new { }))
            .EnumerateArray()).GetProperty("result").GetString());
        Assert.Equal(JsonValueKind.Null, Assert.Single((await app.PostAsync("/_fn/default_echo",
            new { value = (string?)null })).EnumerateArray()).GetProperty("result").ValueKind);
        Assert.Equal(JsonValueKind.Null, Assert.Single((await app.PostAsync("/_fn/null_echo",
            new { value = (string?)null })).EnumerateArray()).GetProperty("result").ValueKind);
        Assert.Equal("explicit", Assert.Single((await app.PostAsync("/_fn/default_echo", new { value = "explicit" }))
            .EnumerateArray()).GetProperty("result").GetString());
        Assert.Equal(2, (await app.PostAsync("/_fn/table_rows", new { })).GetArrayLength());
    }

    [Fact]
    public async Task EarlierDefaultCanBeOmittedWhenLaterArgumentIsSupplied()
    {
        await using var app = await fixture.CreateAsync();
        var function = await app.PostAsync("/_fn/default_pair", new { second_value = "later supplied" });
        Assert.Equal("first default|later supplied", Assert.Single(function.EnumerateArray())
            .GetProperty("result").GetString());
        var explicitNull = await app.PostAsync("/_fn/default_pair",
            new { first_value = (string?)null, second_value = "later supplied" });
        Assert.Equal("later supplied", Assert.Single(explicitNull.EnumerateArray()).GetProperty("result").GetString());
        await app.PostAsync("/_sp/default_pair_proc", new { second_value = "later supplied" });
        Assert.Equal("first default|later supplied", await app.ScalarAsync<string>("SELECT label FROM defaults_only"));
    }

    [Fact]
    public async Task RoutineReturningNoRowsReturnsEmptyArray()
    {
        await using var app = await fixture.CreateAsync();
        Assert.Empty((await app.PostAsync("/_fn/table_rows", new { minimum = 999 })).EnumerateArray());
        Assert.Empty((await app.PostAsync("/_fn/scalar_series", new { n = 0 })).EnumerateArray());
    }

    [Fact]
    public async Task ProcedureWithoutOutputsReturnsSuccessMessageAndExecutesOnce()
    {
        await using var app = await fixture.CreateAsync();
        var result = await app.PostAsync("/_sp/no_output", new { });
        Assert.Equal("Procedure executed successfully", result.GetProperty("message").GetString());
        Assert.Equal("routine default", await app.ScalarAsync<string>("SELECT label FROM defaults_only"));
        await app.PostAsync("/_sp/no_output", new { label = "Explicit" });
        Assert.Equal(2L, await app.ScalarAsync<long>("SELECT count(*) FROM defaults_only"));
        Assert.Equal("Explicit", await app.ScalarAsync<string>("SELECT label FROM defaults_only ORDER BY item_key DESC LIMIT 1"));
    }

    [Fact]
    public async Task VoidFunctionReturnsEmptyArrayAndExecutesItsSideEffect()
    {
        await using var app = await fixture.CreateAsync();
        Assert.Empty((await app.PostAsync("/_fn/void_action", new { label = "void executed" })).EnumerateArray());
        Assert.Equal("void executed", await app.ScalarAsync<string>("SELECT label FROM defaults_only"));
        Assert.Equal(1L, await app.ScalarAsync<long>("SELECT count(*) FROM defaults_only"));
    }

    [Fact]
    public async Task OutAndInOutParametersReturnNamedOutputObject()
    {
        await using var app = await fixture.CreateAsync();
        var result = await app.PostAsync("/_sp/with_output", new { value = 6, running = 10 });
        var outputs = result.GetProperty("outputParameters");
        Assert.Equal(12, outputs.GetProperty("doubled").GetInt32());
        Assert.Equal(16, outputs.GetProperty("running").GetInt32());
        Assert.False(outputs.TryGetProperty("value", out _));
        var nullOutput = await app.PostAsync("/_sp/with_output", new { value = 6, running = (int?)null });
        Assert.Equal(JsonValueKind.Null, nullOutput.GetProperty("outputParameters").GetProperty("running").ValueKind);
    }

    [Fact]
    public async Task FunctionOverloadsAreDiscoveredFromSwaggerAndExecuteDistinctSignatures()
    {
        await using var app = await fixture.CreateAsync();
        var integerPath = await OverloadPathAsync(app, "/_fn/overloaded", "integer");
        var textPath = await OverloadPathAsync(app, "/_fn/overloaded", "string");
        Assert.NotEqual(integerPath, textPath);
        Assert.Equal("integer:7", Assert.Single((await app.PostAsync(integerPath, new { value = 7 }))
            .EnumerateArray()).GetProperty("result").GetString());
        Assert.Equal("text:seven", Assert.Single((await app.PostAsync(textPath, new { value = "seven" }))
            .EnumerateArray()).GetProperty("result").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.PostAsJsonAsync("/_fn/overloaded",
            new { value = 7 })).StatusCode);
    }

    [Fact]
    public async Task ProcedureOverloadsAreDiscoveredFromSwaggerAndExecuteDistinctSignatures()
    {
        await using var app = await fixture.CreateAsync();
        var integerPath = await OverloadPathAsync(app, "/_sp/overloaded_proc", "integer");
        var textPath = await OverloadPathAsync(app, "/_sp/overloaded_proc", "string");
        await app.PostAsync(integerPath, new { value = 7 });
        await app.PostAsync(textPath, new { value = "seven" });
        Assert.Equal("integer:7", await app.ScalarAsync<string>("SELECT label FROM defaults_only WHERE item_key=1"));
        Assert.Equal("text:seven", await app.ScalarAsync<string>("SELECT label FROM defaults_only WHERE item_key=2"));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.PostAsJsonAsync("/_sp/overloaded_proc",
            new { value = 7 })).StatusCode);
    }

    [Fact]
    public async Task ManyTypedRoutineParametersPreserveExactValues()
    {
        await using var app = await fixture.CreateAsync();
        var uuid = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var rows = await app.PostAsync("/_fn/many_args", new
        {
            a_value = -4,
            b_value = true,
            c_value = uuid,
            d_value = "2025-02-03",
            e_value = 1234567890.12345678m,
            f_value = new { name = "O'Brien" },
            g_value = new[] { 1, 5, -9 }
        });
        var row = Assert.Single(rows.EnumerateArray());
        Assert.Equal(-4, row.GetProperty("a").GetInt32());
        Assert.True(row.GetProperty("b").GetBoolean());
        Assert.Equal(uuid, row.GetProperty("c").GetGuid());
        Assert.Equal("2025-02-03", row.GetProperty("d").GetString());
        Assert.Equal(1234567890.12345678m, row.GetProperty("e").GetDecimal());
        Assert.Equal("O'Brien", row.GetProperty("f").GetProperty("name").GetString());
        Assert.Equal(new[] { 1, 5, -9 }, row.GetProperty("g").EnumerateArray().Select(x => x.GetInt32()));
    }

    [Theory]
    [InlineData("/_fn/add_numbers", """{"a":1}""")]
    [InlineData("/_fn/add_numbers", """{"a":"bad","b":1}""")]
    [InlineData("/_fn/add_numbers", """{"a":1,"b":2,"unknown":3}""")]
    [InlineData("/_fn/add_numbers", """{"a":1,"A":2,"b":2}""")]
    [InlineData("/_fn/null_echo", "{}")]
    [InlineData("/_sp/with_output", """{"value":3}""")]
    [InlineData("/_sp/with_output", """{"running":3}""")]
    [InlineData("/_sp/no_output", """{"unknown":1}""")]
    public async Task MissingUnknownOrInvalidArgumentsAreBadRequest(string path, string json)
    {
        await using var app = await fixture.CreateAsync();
        await app.JsonAsync(await app.Client.PostAsync(path,
            new StringContent(json, System.Text.Encoding.UTF8, "application/json")), HttpStatusCode.BadRequest);
        Assert.Equal(0L, await app.ScalarAsync<long>("SELECT count(*) FROM defaults_only"));
    }

    [Fact]
    public async Task RoutineArgumentNamesAreCaseInsensitive()
    {
        await using var app = await fixture.CreateAsync();
        var result = await app.PostAsync("/_fn/add_numbers", new { A = 1, B = 2 });
        Assert.Equal(3, Assert.Single(result.EnumerateArray()).GetProperty("result").GetInt32());
    }

    [Fact]
    public async Task RoutineValuesAreParameterizedAndInvalidNamesCannotInjectSql()
    {
        await using var app = await fixture.CreateAsync();
        const string injection = "'; DROP TABLE items; --";
        var row = Assert.Single((await app.PostAsync("/_fn/default_echo", new { value = injection })).EnumerateArray());
        Assert.Equal(injection, row.GetProperty("result").GetString());
        var invalid = await app.Client.PostAsJsonAsync(
            "/_fn/" + Uri.EscapeDataString("add_numbers;DROP TABLE items;--"), new { a = 1, b = 2 });
        Assert.Equal(HttpStatusCode.NotFound, invalid.StatusCode);
        Assert.Equal(3L, await app.ScalarAsync<long>("SELECT count(*) FROM items"));
    }
}
