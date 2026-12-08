using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Npgsql;
using PostgresREST.Contracts;
using PostgresREST.Contracts.Policy;
using PostgresREST.Helpers;
using PostgresREST.Models;

namespace PostgresREST.Services;

internal sealed class RestHandlers(RequestDatabaseContext database, PostgresRestOptions options,
    IHttpContextAccessor accessor, IAccessValidator? validator = null, IPolicy? policy = null)
{
    private static readonly string[] Meta = ["limit", "offset", "order_by", "order_dir", "filter"];
    private static readonly string[] Operators = ["=", ">", "<", ">=", "<=", "<>", "LIKE"];

    public async Task<IResult> GetAsync(TableSchema table, HttpContext ctx)
    {
        CheckVerb(table.Name, "GET");
        var query = ctx.Request.Query;
        var limit = Math.Min(ParsePage(query["limit"], 1000, "limit"), 1000);
        var offset = ParsePage(query["offset"], 0, "offset");
        var filters = new List<string>();
        var parameters = new List<NpgsqlParameter>();
        foreach (var item in query.Where(q => !Meta.Contains(q.Key)))
        {
            if (item.Value.Count != 1) throw new ArgumentException($"Expected one value for '{item.Key}'.");
            if (item.Key == "id" && !table.IsView)
                AddKeyFilters(table, item.Value.ToString(), "=", filters, parameters);
            else
            {
                var column = Column(table, item.Key);
                AddFilter(column, "=", PostgresTypes.ConvertText(item.Value.ToString(), column.DataType), filters, parameters);
            }
        }
        if (query.TryGetValue("filter", out var filter))
        {
            using var doc = JsonDocument.Parse(filter.ToString());
            if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new ArgumentException("filter must be a JSON array.");
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("field", out var field)
                    || field.ValueKind != JsonValueKind.String || !item.TryGetProperty("operator", out var op)
                    || op.ValueKind != JsonValueKind.String || !item.TryGetProperty("value", out var value))
                    throw new ArgumentException("Each filter requires field, operator, and value.");
                var operatorName = op.GetString()!;
                if (!Operators.Contains(operatorName)) throw new ArgumentException("Invalid filter operator.");
                if (field.GetString() == "id" && !table.IsView)
                {
                    if (value.ValueKind == JsonValueKind.String)
                        AddKeyFilters(table, value.GetString()!, operatorName, filters, parameters);
                    else if (table.PrimaryKeys.Count == 1)
                        AddFilter(table.PrimaryKeys[0], operatorName,
                            PostgresTypes.ConvertValue(value, table.PrimaryKeys[0].DataType), filters, parameters);
                    else throw new ArgumentException("A composite id must be a string.");
                }
                else
                {
                    var column = Column(table, field.GetString()!);
                    AddFilter(column, operatorName, PostgresTypes.ConvertValue(value, column.DataType), filters, parameters);
                }
            }
        }
        validator?.Check_Access_and_Modify_WHERE_for_GET(accessor, table.Name, Map(table), table.PrimaryKeys, filters);
        var where = filters.Count == 0 ? "" : " WHERE " + string.Join(" AND ", filters.Select(filter => "(" + filter + ")"));
        var order = "";
        if (query.TryGetValue("order_dir", out var direction) && !new[] { "ASC", "DESC" }.Contains(direction.ToString().ToUpperInvariant()))
            throw new ArgumentException("order_dir must be ASC or DESC.");
        if (query.TryGetValue("order_by", out var sort))
        {
            var dir = query.TryGetValue("order_dir", out var d) ? d.ToString().ToUpperInvariant() : "ASC";
            var columns = sort.ToString() == "id" && !table.IsView ? table.PrimaryKeys : [Column(table, sort.ToString())];
            order = " ORDER BY " + string.Join(", ", columns.Select(c => Sql.Quote(c.Name) + " " + dir));
        }
        var name = Sql.Qualified(options.Schema, table.Name);
        return await database.ExecuteAsync<IResult>(ctx, false, async conn =>
        {
            await using var count = new NpgsqlCommand("SELECT count(*) FROM " + name + where, conn);
            AddParameters(count, parameters);
            var total = await count.ExecuteScalarAsync(ctx.RequestAborted);
            ctx.Response.Headers["X-Total-Count"] = System.Convert.ToString(total, CultureInfo.InvariantCulture);
            await using var cmd = new NpgsqlCommand("SELECT " + SelectColumns(table) + " FROM " + name
                + where + order + " LIMIT @limit OFFSET @offset", conn);
            AddParameters(cmd, parameters);
            cmd.Parameters.AddWithValue("limit", limit);
            cmd.Parameters.AddWithValue("offset", offset);
            var rows = await Sql.ReadAsync(cmd, ctx.RequestAborted);
            IEnumerable<dynamic> result = rows;
            result = validator?.Filter_Response_for_GET(accessor, table.Name, Map(table), result) ?? result;
            return Results.Ok(result);
        });
    }

    public async Task<IResult> PostAsync(TableSchema table, HttpContext ctx)
    {
        CheckVerb(table.Name, "POST");
        var body = await ReadBody(ctx);
        ConvertBody(table, body, false);
        validator?.Check_Access_and_Modify_BODY_for_POST(accessor, table.Name, Map(table), body);
        var parameters = BodyParameters(table, body, false);
        var values = body.Count == 0 ? " DEFAULT VALUES" :
            " (" + string.Join(", ", body.Keys.Select(Sql.Quote)) + ") VALUES ("
            + string.Join(", ", body.Keys.Select((_, i) => "@p" + i)) + ")";
        return await database.ExecuteAsync<IResult>(ctx, false, async conn =>
        {
            await using var cmd = new NpgsqlCommand("INSERT INTO " + Sql.Qualified(options.Schema, table.Name)
                + values + " RETURNING " + SelectColumns(table), conn);
            AddParameters(cmd, parameters);
            var rows = await Sql.ReadAsync(cmd, ctx.RequestAborted);
            return Results.Ok(rows.Single());
        });
    }

    public async Task<IResult> PutAsync(TableSchema table, string id, HttpContext ctx)
    {
        CheckVerb(table.Name, "PUT");
        var body = await ReadBody(ctx);
        ConvertBody(table, body, true);
        var parts = KeyParts(table, id);
        validator?.Check_Access_and_Modify_BODY_for_PUT(accessor, table.Name, Map(table), table.PrimaryKeys, parts, body);
        if (body.Count == 0) throw new ArgumentException("An update must contain at least one writable column.");
        var parameters = BodyParameters(table, body, true);
        var filters = new List<string>();
        AddKeyFilters(table, id, "=", filters, parameters);
        var sql = "UPDATE " + Sql.Qualified(options.Schema, table.Name) + " SET "
            + string.Join(", ", body.Keys.Select((k, i) => Sql.Quote(k) + " = @p" + i))
            + " WHERE " + string.Join(" AND ", filters);
        return Results.Ok(new { affected = await Execute(sql, parameters, ctx) });
    }

    public async Task<IResult> DeleteAsync(TableSchema table, string id, HttpContext ctx)
    {
        CheckVerb(table.Name, "DELETE");
        var parts = KeyParts(table, id);
        var additional = "";
        validator?.Check_Access_for_DELETE(accessor, table.Name, Map(table), table.PrimaryKeys, parts, out additional);
        var parameters = new List<NpgsqlParameter>();
        var filters = new List<string>();
        AddKeyFilters(table, id, "=", filters, parameters);
        if (!string.IsNullOrWhiteSpace(additional)) filters.Add("(" + additional + ")");
        return Results.Ok(new
        {
            affected = await Execute("DELETE FROM " + Sql.Qualified(options.Schema, table.Name)
                + " WHERE " + string.Join(" AND ", filters), parameters, ctx)
        });
    }

    public async Task<IResult> RoutineAsync(RoutineSchema routine, HttpContext ctx)
    {
        var body = await ReadBody(ctx);
        var inputs = routine.Arguments.Where(a => a.Mode is "i" or "b").ToList();
        var converted = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var key in body.Keys)
            if (!inputs.Any(a => a.Name.Equals(key, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Unknown routine input '{key}'.");
        foreach (var input in inputs)
        {
            var keys = body.Keys.Where(k => k.Equals(input.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (keys.Count > 1) throw new ArgumentException($"Duplicate routine input '{input.Name}'.");
            if (keys.Count == 0)
            {
                if (!input.HasDefault) throw new ArgumentException($"Missing required routine input '{input.Name}'.");
                continue;
            }
            converted[input.Name] = body[keys[0]] is JsonElement value
                ? PostgresTypes.ConvertValue(value, input.DataType) : null;
        }
        CheckRoutinePolicy(routine);
        validator?.Check_Access_for_StoredProcedure_POST(accessor, routine.Name,
            inputs.ToDictionary(a => a.Name, a => a.DataType, StringComparer.OrdinalIgnoreCase), converted);
        var parameters = new List<NpgsqlParameter>();
        var arguments = new List<string>();
        var omitted = false;
        var named = routine.Arguments.Where(a => a.Mode is "i" or "b" || routine.Kind == "p" && a.Mode == "o")
            .All(a => a.IsNamed);
        foreach (var arg in routine.Arguments.Where(a => a.Mode != "t"))
        {
            if (arg.Mode == "o")
            {
                if (routine.Kind == "p") arguments.Add((named ? Sql.Quote(arg.Name) + " => " : "") + "NULL::" + arg.DatabaseType);
                continue;
            }
            if (!converted.TryGetValue(arg.Name, out var value))
            {
                if (!arg.HasDefault) throw new ArgumentException($"Missing required routine input '{arg.Name}'.");
                omitted = true;
                continue;
            }
            if (omitted && !named) throw new ArgumentException("Omitted arguments of unnamed routines must be trailing.");
            var name = "p" + parameters.Count;
            parameters.Add(PostgresTypes.Parameter(name, arg.DataType, value));
            arguments.Add((named ? Sql.Quote(arg.Name) + " => " : "") + "@" + name + "::" + arg.DatabaseType);
        }
        var invocation = Sql.Qualified(options.Schema, routine.Name) + "(" + string.Join(", ", arguments) + ")";
        var hasOutput = routine.Arguments.Any(a => a.Mode is "o" or "b" or "t");
        var sql = routine.Kind == "p" ? "CALL " + invocation :
            routine.ReturnsSet || routine.ReturnType == "record" || hasOutput
            ? "SELECT * FROM " + invocation : "SELECT " + invocation + " AS result";
        return await database.ExecuteAsync<IResult>(ctx, routine.Kind == "p", async conn =>
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            AddParameters(cmd, parameters);
            if (routine.Kind == "f" && routine.ReturnType == "void")
            {
                await cmd.ExecuteNonQueryAsync(ctx.RequestAborted);
                return Results.Ok(Array.Empty<object>());
            }
            var rows = await Sql.ReadAsync(cmd, ctx.RequestAborted);
            if (routine.Kind != "p") return Results.Ok(rows);
            if (rows.Count != 0) return Results.Ok(new { outputParameters = rows.Single() });
            return Results.Ok(new { message = "Procedure executed successfully" });
        });
    }

    private void CheckVerb(string table, string verb)
    {
        var global = (policy as Policy)?.Rbac?.GetTablePermission(table)?.GetRoleAccess("*");
        if (PolicyAccess.IsDenied(global?.DeniedVerbs, verb))
            throw new UnauthorizedAccessException($"Operation {verb} is denied for '{table}'.");
    }

    private void CheckRoutinePolicy(RoutineSchema routine)
    {
        var rbac = (policy as Policy)?.Rbac;
        var global = (rbac?.GetProcPermission(routine.PolicyName)
            ?? rbac?.GetProcPermission(routine.Name))?.GetRoleAccess("*");
        if (PolicyAccess.IsDenied(global?.DeniedVerbs, "POST"))
            throw new UnauthorizedAccessException($"Routine '{routine.Name}' is denied.");
    }

    private static int ParsePage(Microsoft.Extensions.Primitives.StringValues value, int fallback, string name)
    {
        if (value.Count == 0) return fallback;
        if (value.Count != 1 || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            throw new ArgumentException($"{name} must be a nonnegative integer.");
        return parsed;
    }

    private static ColumnInfo Column(TableSchema table, string name) => table.Columns.FirstOrDefault(c => c.Name == name)
        ?? throw new ArgumentException($"Unknown column '{name}'.");
    private static IImmutableDictionary<string, ColumnInfo> Map(TableSchema table) =>
        table.Columns.ToImmutableDictionary(c => c.Name, StringComparer.Ordinal);

    private static void AddFilter(ColumnInfo column, string op, object? value, List<string> filters, List<NpgsqlParameter> parameters)
    {
        if (value is null)
        {
            if (op is not ("=" or "<>")) throw new ArgumentException("NULL filters support only = and <>.");
            filters.Add(Sql.Quote(column.Name) + (op == "=" ? " IS NULL" : " IS NOT NULL"));
            return;
        }
        if (op == "LIKE")
        {
            if (value is not string text || column.DataType is not ("text" or "varchar" or "bpchar" or "name"))
                throw new ArgumentException("LIKE requires a text column and string value.");
            value = "%" + text + "%";
        }
        var name = "p" + parameters.Count;
        filters.Add(Sql.Quote(column.Name) + " " + op + " @" + name);
        parameters.Add(PostgresTypes.Parameter(name, column.DataType, value));
    }

    private static string[] KeyParts(TableSchema table, string id)
    {
        var parts = id.Split(":::", StringSplitOptions.None);
        if (parts.Length != table.PrimaryKeys.Count) throw new ArgumentException("Invalid composite primary key.");
        return parts;
    }

    private static void AddKeyFilters(TableSchema table, string id, string op, List<string> filters, List<NpgsqlParameter> parameters)
    {
        var parts = KeyParts(table, id);
        for (var i = 0; i < parts.Length; i++)
            AddFilter(table.PrimaryKeys[i], op, PostgresTypes.ConvertText(parts[i], table.PrimaryKeys[i].DataType), filters, parameters);
    }

    private static string SelectColumns(TableSchema table) =>
        table.IsView
            ? string.Join(", ", table.Columns.Select(c => Sql.Quote(c.Name)))
            : string.Join(", ", table.Columns.Where(c => c.Name != "id").Select(c => Sql.Quote(c.Name)).Append(
                "concat_ws(':::', " + string.Join(", ", table.PrimaryKeys.Select(c => Sql.Quote(c.Name))) + ") AS id"));

    private static async Task<Dictionary<string, object>> ReadBody(HttpContext ctx)
    {
        var body = await JsonSerializer.DeserializeAsync<Dictionary<string, object>>(ctx.Request.Body,
            cancellationToken: ctx.RequestAborted);
        return body ?? throw new ArgumentException("A JSON object body is required.");
    }

    private static void ConvertBody(TableSchema table, Dictionary<string, object> body, bool update)
    {
        if (!table.Columns.Any(c => c.Name == "id")) body.Remove("id");
        foreach (var key in body.Keys.ToList())
        {
            var column = Column(table, key);
            ValidateWritable(column, update);
            body[key] = body[key] is JsonElement value
                ? PostgresTypes.ConvertValue(value, column.DataType)! : null!;
        }
    }

    private static List<NpgsqlParameter> BodyParameters(TableSchema table, Dictionary<string, object> body, bool update)
    {
        return body.Select((pair, i) =>
        {
            var column = Column(table, pair.Key);
            ValidateWritable(column, update);
            return PostgresTypes.Parameter("p" + i, column.DataType, pair.Value);
        }).ToList();
    }

    private static void ValidateWritable(ColumnInfo column, bool update)
    {
        if (column.IsGenerated || column.IsIdentityAlways || update && column.PrimaryKeyOrder > 0)
            throw new ArgumentException($"Column '{column.Name}' is read-only for this operation.");
    }

    private async Task<int> Execute(string sql, List<NpgsqlParameter> parameters, HttpContext ctx)
    {
        return await database.ExecuteAsync(ctx, false, async conn =>
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            AddParameters(cmd, parameters);
            return await cmd.ExecuteNonQueryAsync(ctx.RequestAborted);
        });
    }

    private static void AddParameters(NpgsqlCommand command, List<NpgsqlParameter> parameters)
    {
        foreach (var parameter in parameters) command.Parameters.Add(parameter.Clone());
    }
}
