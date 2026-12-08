namespace PostgresREST.Models;

public sealed record TableSchema(string Name, string Comment, IReadOnlyList<ColumnInfo> Columns)
{
    public bool IsView { get; init; }

    public List<ColumnInfo> PrimaryKeys => Columns.Where(c => c.PrimaryKeyOrder > 0)
        .OrderBy(c => c.PrimaryKeyOrder).ToList();
}

public sealed record RoutineArgument(string Name, string DataType, string DatabaseType,
    string Mode, int Position, bool HasDefault)
{
    public bool IsNamed { get; init; }
}

public sealed record RoutineSchema(string Name, string Kind, string SignatureId,
    string IdentityArguments, string ReturnType, bool ReturnsSet, string Comment,
    IReadOnlyList<RoutineArgument> Arguments)
{
    public string Path { get; init; } = "";
    public string PolicyName => Name + "/" + SignatureId;
}

public sealed record SchemaSnapshot(IReadOnlyList<TableSchema> Tables, IReadOnlyList<RoutineSchema> Routines);
