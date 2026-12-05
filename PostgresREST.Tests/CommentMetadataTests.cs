using PostgresREST.Models;

namespace PostgresREST.Tests;

public sealed class CommentMetadataTests
{
    [Theory]
    [InlineData("""{"is_proto":"true","proto_comment":"Documented","enum_values":"ACTIVE=1"}""")]
    [InlineData("""{"is_proto":true,"proto_comment":"Documented","enum_values":"ACTIVE=1"}""")]
    [InlineData("""  {"is_proto":"TRUE","proto_comment":"Documented","enum_values":"ACTIVE=1"}  """)]
    [InlineData("\uFEFF{\"is_proto\":true,\"proto_comment\":\"Documented\",\"enum_values\":\"ACTIVE=1\"}")]
    public void StructuredCommentsPreserveBooleanStringAndWhitespaceMetadata(string comment)
    {
        var metadata = CommentMetadata.Parse(comment);
        Assert.True(metadata.IsValidJson);
        Assert.Null(metadata.ParsingError);
        Assert.True(metadata.IsProto);
        Assert.Equal("Documented", metadata.ProtoComment);
        Assert.Equal(1, metadata.ParseEnumValues()["ACTIVE"]);
    }

    [Fact]
    public void PartialJsonAndPlainTextRemainUsefulRatherThanThrowing()
    {
        var partial = CommentMetadata.Parse("""{"proto_comment":"Partial"}""");
        Assert.Equal("Partial", partial.ProtoComment);
        Assert.False(partial.IsProto);
        Assert.Null(partial.EnumValues);
        var plain = CommentMetadata.Parse("Legacy documentation");
        Assert.False(plain.IsValidJson);
        Assert.Equal("Legacy documentation", plain.ProtoComment);
        Assert.NotEmpty(plain.ParsingError!);
        var malformed = CommentMetadata.Parse("{broken");
        Assert.False(malformed.IsValidJson);
        Assert.Null(malformed.ProtoComment);
        Assert.NotEmpty(malformed.ParsingError!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void AbsentCommentsHaveNoMetadata(string? comment)
    {
        var metadata = CommentMetadata.Parse(comment!);
        Assert.False(metadata.IsProto);
        Assert.False(metadata.IsValidJson);
        Assert.Null(metadata.ProtoComment);
        Assert.Null(metadata.EnumValues);
        Assert.Empty(metadata.ParseEnumValues());
    }

    [Fact]
    public void EnumParsingIgnoresMalformedPairsNormalizesAndKeepsFirstDuplicate()
    {
        var metadata = CommentMetadata.Parse("""
            {"enum_values":" ACTIVE = 1,active=9,,INVALID,BAD=xyz, MISSING=, DONE = 2, MAX=2147483647, MIN=-2147483648, OVER=2147483648,"}
            """);
        var values = metadata.ParseEnumValues();
        Assert.Equal(4, values.Count);
        Assert.Equal(1, values["active"]);
        Assert.Equal(2, values["DONE"]);
        Assert.Equal(int.MaxValue, values["max"]);
        Assert.Equal(int.MinValue, values["MIN"]);
        Assert.False(values.ContainsKey("BAD"));
        Assert.False(values.ContainsKey("OVER"));
    }

    [Fact]
    public void MetadataWrappersRetainDatabaseNamesCommentsAndParsedMeaning()
    {
        var table = TableInfoWithMetadata.FromTableInfo(new TableInfo
        {
            Name = "items", Comment = """{"proto_comment":"Inventory"}"""
        });
        var column = ColumnInfoWithMetadata.FromColumnInfo(new ColumnInfo
        {
            Name = "state", DataType = "integer", IsNullable = "NO", ColumnKey = "PRI",
            Comment = """{"is_proto":true,"enum_values":"READY=1"}"""
        });
        Assert.Equal("items", table.Name);
        Assert.Equal("Inventory", table.Metadata.ProtoComment);
        Assert.Equal("state", column.Name);
        Assert.Equal("integer", column.DataType);
        Assert.Equal("NO", column.IsNullable);
        Assert.Equal("PRI", column.ColumnKey);
        Assert.True(column.Metadata.IsProto);
        Assert.Equal(1, column.Metadata.ParseEnumValues()["READY"]);
    }
}
