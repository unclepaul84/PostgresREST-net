using Microsoft.OpenApi.Models;
using PostgresREST.Contracts.Policy;
using PostgresREST.Helpers;
using PostgresREST.Models;
using PostgresREST.Services;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace PostgresREST.Filters;

public sealed class DynamicDocumentFilter(PostgresSchemaExplorer explorer, IPolicy? policy = null) : IDocumentFilter
{
    public void Apply(OpenApiDocument document, DocumentFilterContext context)
    {
        var snapshot = explorer.GetSnapshotAsync().GetAwaiter().GetResult();
        foreach (var table in snapshot.Tables)
        {
            document.Paths.Remove("/" + table.Name);
            document.Paths.Remove("/" + table.Name + "/{id}");
            var row = new OpenApiSchema
            {
                Type = "object",
                Properties = table.Columns.ToDictionary(c => c.Name, c => ColumnSchema(c))
            };
            if (!table.IsView) row.Properties["id"] = new() { Type = "string", Description = "Primary key components joined with :::." };
            var array = new OpenApiSchema { Type = "array", Items = row };
            var path = new OpenApiPathItem();
            var itemPath = new OpenApiPathItem();
            var query = table.Columns.Where(c => !new[] { table.IsView ? "" : "id", "limit", "offset", "order_by", "order_dir", "filter" }.Contains(c.Name)).Select(c =>
                Parameter(c.Name, ColumnSchema(c), ParameterLocation.Query)).ToList();
            if (!table.IsView) query.Add(Parameter("id", new() { Type = "string" }, ParameterLocation.Query));
            foreach (var name in new[] { "limit", "offset", "order_by", "order_dir", "filter" })
                query.Add(Parameter(name, new()
                {
                    Type = name is "limit" or "offset" ? "integer" : "string",
                    Minimum = name is "limit" or "offset" ? 0 : null,
                    Maximum = name == "limit" ? 1000 : null,
                    Description = name == "filter" ? "JSON array of {field, operator, value} filters." : null
                }, ParameterLocation.Query));
            var get = Operation(table.Name, "Query rows", Describe(table.Comment), array);
            get.Parameters = query;
            get.Responses["200"].Headers["X-Total-Count"] = new() { Schema = new() { Type = "integer", Format = "int64" } };
            path.Operations[OperationType.Get] = get;
            if (table.IsView)
            {
                var viewDenied = (policy as Policy)?.Rbac?.GetTablePermission(table.Name)?.GetRoleAccess("*")?.DeniedVerbs;
                if (!PolicyAccess.IsDenied(viewDenied, "GET")) document.Paths["/" + table.Name] = path;
                continue;
            }
            var post = Operation(table.Name, "Insert row", Describe(table.Comment), row);
            post.RequestBody = Body(WriteSchema(table, false));
            path.Operations[OperationType.Post] = post;
            var put = Operation(table.Name, "Update row", Describe(table.Comment), Affected());
            put.Parameters = [Parameter("id", new() { Type = "string" }, ParameterLocation.Path)];
            put.RequestBody = Body(WriteSchema(table, true));
            itemPath.Operations[OperationType.Put] = put;
            var delete = Operation(table.Name, "Delete row", Describe(table.Comment), Affected());
            delete.Parameters = put.Parameters;
            itemPath.Operations[OperationType.Delete] = delete;
            var denied = (policy as Policy)?.Rbac?.GetTablePermission(table.Name)?.GetRoleAccess("*")?.DeniedVerbs;
            foreach (var verb in new[] { OperationType.Get, OperationType.Post, OperationType.Put, OperationType.Delete })
                if (PolicyAccess.IsDenied(denied, verb.ToString()))
                {
                    path.Operations.Remove(verb);
                    itemPath.Operations.Remove(verb);
                }
            if (path.Operations.Count > 0) document.Paths["/" + table.Name] = path;
            if (itemPath.Operations.Count > 0) document.Paths["/" + table.Name + "/{id}"] = itemPath;
        }
        foreach (var routine in snapshot.Routines)
        {
            document.Paths.Remove(routine.Path);
            var rbac = (policy as Policy)?.Rbac;
            if (PolicyAccess.IsDenied((rbac?.GetProcPermission(routine.PolicyName)
                ?? rbac?.GetProcPermission(routine.Name))?.GetRoleAccess("*")?.DeniedVerbs, "POST"))
                continue;
            var request = new OpenApiSchema
            {
                Type = "object",
                Properties = routine.Arguments.Where(a => a.Mode is "i" or "b")
                    .ToDictionary(a => a.Name, a => TypeSchema(a.DataType)),
                Required = routine.Arguments.Where(a => a.Mode is "i" or "b" && !a.HasDefault)
                    .Select(a => a.Name).ToHashSet()
            };
            var outputArguments = routine.Arguments.Where(a => a.Mode is "o" or "b").ToList();
            var response = routine.Kind == "p"
                ? new OpenApiSchema
                {
                    Type = "object",
                    Properties = outputArguments.Count > 0
                        ? new Dictionary<string, OpenApiSchema>
                        {
                            ["outputParameters"] = new()
                            {
                                Type = "object", Properties = outputArguments.ToDictionary(a => a.Name, a => TypeSchema(a.DataType))
                            }
                        }
                        : new Dictionary<string, OpenApiSchema> { ["message"] = new() { Type = "string" } }
                }
                : new OpenApiSchema
                {
                    Type = "array", Items = new()
                    {
                        Type = "object", AdditionalPropertiesAllowed = true
                    }
                };
            var operation = Operation(routine.Kind == "p" ? "Stored Procedures" : "Functions",
                routine.Name + "(" + routine.IdentityArguments + ")", Describe(routine.Comment), response);
            operation.RequestBody = Body(request);
            operation.Extensions["x-signature-id"] = new Microsoft.OpenApi.Any.OpenApiString(routine.SignatureId);
            document.Paths[routine.Path] = new() { Operations = { [OperationType.Post] = operation } };
        }
    }

    private static OpenApiSchema Affected() => new()
    {
        Type = "object", Properties = new Dictionary<string, OpenApiSchema> { ["affected"] = new() { Type = "integer" } }
    };

    private static OpenApiSchema WriteSchema(TableSchema table, bool update) => new()
    {
        Type = "object",
        Properties = table.Columns.Where(c => !c.IsGenerated && !c.IsIdentityAlways && (!update || c.PrimaryKeyOrder == 0))
            .ToDictionary(c => c.Name, c => ColumnSchema(c)),
        Required = update ? [] : table.Columns
            .Where(c => !c.IsGenerated && !c.IsIdentity && !c.HasDefault && c.IsNullable == "NO")
            .Select(c => c.Name).ToHashSet()
    };

    private static OpenApiSchema ColumnSchema(ColumnInfo column)
    {
        var schema = TypeSchema(column.DataType);
        schema.Nullable = column.IsNullable == "YES";
        schema.Description = Describe(column.Comment);
        schema.ReadOnly = column.IsGenerated || column.IsIdentityAlways;
        var metadata = CommentMetadata.Parse(column.Comment);
        if (metadata.EnumValues is not null && schema.Type == "integer")
            schema.Enum = metadata.ParseEnumValues().Values.Select(v =>
                (Microsoft.OpenApi.Any.IOpenApiAny)new Microsoft.OpenApi.Any.OpenApiInteger(v)).ToList();
        return schema;
    }

    private static string Describe(string comment) => CommentMetadata.Parse(comment).ProtoComment ?? comment;

    private static OpenApiSchema TypeSchema(string type)
    {
        if (type.StartsWith('_')) return new() { Type = "array", Items = TypeSchema(type[1..]) };
        return type switch
        {
            "int2" or "int4" => new() { Type = "integer", Format = "int32" },
            "int8" => new() { Type = "integer", Format = "int64" },
            "numeric" => new() { Type = "number" },
            "float4" => new() { Type = "number", Format = "float" },
            "float8" => new() { Type = "number", Format = "double" },
            "bool" => new() { Type = "boolean" },
            "uuid" => new() { Type = "string", Format = "uuid" },
            "date" => new() { Type = "string", Format = "date" },
            "timestamp" or "timestamptz" => new() { Type = "string", Format = "date-time" },
            "bytea" => new() { Type = "string", Format = "byte" },
            "json" or "jsonb" => new() { Nullable = true, AdditionalPropertiesAllowed = true },
            _ => new() { Type = "string" }
        };
    }

    private static OpenApiParameter Parameter(string name, OpenApiSchema schema, ParameterLocation location) =>
        new() { Name = name, In = location, Required = location == ParameterLocation.Path, Schema = schema };

    private static OpenApiRequestBody Body(OpenApiSchema schema) => new()
    {
        Required = true, Content = { ["application/json"] = new() { Schema = schema } }
    };

    private static OpenApiOperation Operation(string tag, string summary, string description, OpenApiSchema response) => new()
    {
        Summary = summary, Description = description, Tags = [new() { Name = tag }],
        Responses = new()
        {
            ["200"] = new() { Description = "OK", Content = { ["application/json"] = new() { Schema = response } } },
            ["400"] = new() { Description = "Invalid request or PostgreSQL error" },
            ["401"] = new() { Description = "Authentication required when enabled" },
            ["403"] = new() { Description = "Access denied" },
            ["500"] = new() { Description = "Unexpected server failure" }
        }
    };
}
