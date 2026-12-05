using System.Text.Json;

namespace PostgresREST.Models
{
    /// <summary>
    /// Represents parsed metadata from table or column comments
    /// </summary>
    public class CommentMetadata
    {
        public bool IsProto { get; set; }
        public string? ProtoComment { get; set; }
        public string? EnumValues { get; set; }

        /// <summary>
        /// Indicates if the original comment was valid JSON
        /// </summary>
        public bool IsValidJson { get; private set; }

        /// <summary>
        /// Contains any parsing errors or warnings
        /// </summary>
        public string? ParsingError { get; private set; }

        /// <summary>
        /// Parse JSON comment metadata
        /// </summary>
        public static CommentMetadata Parse(string comment)
        {
            var metadata = new CommentMetadata();

            if (string.IsNullOrWhiteSpace(comment))
                return metadata;

            // Try to clean up the comment string before parsing
            var cleanedComment = CleanCommentString(comment);

            try
            {
                using var doc = JsonDocument.Parse(cleanedComment);
                var root = doc.RootElement;

                metadata.IsValidJson = true;

                // Safely extract is_proto
                if (root.TryGetProperty("is_proto", out var isProto))
                {
                    // Handle both string "true"/"false" and boolean values
                    if (isProto.ValueKind == JsonValueKind.String)
                    {
                        var value = isProto.GetString();
                        metadata.IsProto = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (isProto.ValueKind == JsonValueKind.True || isProto.ValueKind == JsonValueKind.False)
                    {
                        metadata.IsProto = isProto.GetBoolean();
                    }
                }

                // Safely extract proto_comment
                if (root.TryGetProperty("proto_comment", out var protoComment))
                {
                    if (protoComment.ValueKind == JsonValueKind.String)
                    {
                        metadata.ProtoComment = protoComment.GetString();
                    }
                }

                // Safely extract enum_values
                if (root.TryGetProperty("enum_values", out var enumValues))
                {
                    if (enumValues.ValueKind == JsonValueKind.String)
                    {
                        metadata.EnumValues = enumValues.GetString();
                    }
                }
            }
            catch (JsonException ex)
            {
                // Not valid JSON, treat as plain text comment
                metadata.IsValidJson = false;
                metadata.ParsingError = $"JSON parsing failed: {ex.Message}";

                // Log the error for debugging purposes but don't throw
                System.Diagnostics.Debug.WriteLine($"Failed to parse comment as JSON: {cleanedComment}. Error: {ex.Message}");

                // Optionally, treat the entire comment as a plain text proto_comment if it's not JSON
                // This allows graceful degradation for legacy or non-JSON comments
                if (!cleanedComment.StartsWith("{") && !cleanedComment.StartsWith("["))
                {
                    metadata.ProtoComment = cleanedComment;
                }
            }
            catch (Exception ex)
            {
                // Catch any other unexpected exceptions (e.g., InvalidOperationException)
                metadata.IsValidJson = false;
                metadata.ParsingError = $"Unexpected error: {ex.GetType().Name} - {ex.Message}";

                System.Diagnostics.Debug.WriteLine($"Unexpected error parsing comment: {cleanedComment}. Error: {ex.GetType().Name}: {ex.Message}");
            }

            return metadata;
        }

        /// <summary>
        /// Cleans and sanitizes a comment string for JSON parsing
        /// </summary>
        private static string CleanCommentString(string comment)
        {
            if (string.IsNullOrWhiteSpace(comment))
                return comment;

            var cleaned = comment.Trim();

            // Remove BOM if present
            if (cleaned.Length > 0 && cleaned[0] == '\uFEFF')
            {
                cleaned = cleaned.Substring(1);
            }

            // Handle escaped quotes that might have been double-escaped
            // This is a common issue when data passes through multiple escaping layers

            cleaned = cleaned.Replace(@"\", "");

            return cleaned;
        }

        /// <summary>
        /// Parse enum values string into dictionary
        /// Example: "PENDING=0, ACTIVE=1, COMPLETED=2" -> { "PENDING": 0, "ACTIVE": 1, "COMPLETED": 2 }
        /// </summary>
        public Dictionary<string, int> ParseEnumValues()
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(EnumValues))
                return result;

            try
            {
                var pairs = EnumValues.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var pair in pairs)
                {
                    var trimmedPair = pair.Trim();
                    if (string.IsNullOrEmpty(trimmedPair))
                        continue;

                    var parts = trimmedPair.Split('=', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length == 2)
                    {
                        var key = parts[0].Trim();
                        var valueStr = parts[1].Trim();

                        if (string.IsNullOrEmpty(key))
                            continue;

                        if (int.TryParse(valueStr, out var value))
                        {
                            // Use case-insensitive dictionary to avoid duplicates with different casing
                            // Only add if key doesn't already exist (first occurrence wins)
                            if (!result.ContainsKey(key))
                            {
                                result[key] = value;
                            }
                            else
                            {
                                System.Diagnostics.Debug.WriteLine($"Duplicate enum key found: {key}. Keeping first occurrence.");
                            }
                        }
                        else
                        {
                            System.Diagnostics.Debug.WriteLine($"Invalid enum value for key '{key}': '{valueStr}' is not a valid integer.");
                        }
                    }
                    else
                    {
                        System.Diagnostics.Debug.WriteLine($"Invalid enum pair format: '{trimmedPair}'. Expected format: 'KEY=VALUE'");
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error parsing enum values '{EnumValues}': {ex.Message}");
            }

            return result;
        }
    }

    /// <summary>
    /// Column information with parsed metadata
    /// </summary>
    public class ColumnInfoWithMetadata : ColumnInfo
    {
        public CommentMetadata Metadata { get; set; } = new();

        public static ColumnInfoWithMetadata FromColumnInfo(ColumnInfo column)
        {
            return new ColumnInfoWithMetadata
            {
                Name = column.Name,
                DataType = column.DataType,
                IsNullable = column.IsNullable,
                ColumnKey = column.ColumnKey,
                DatabaseType = column.DatabaseType,
                PrimaryKeyOrder = column.PrimaryKeyOrder,
                HasDefault = column.HasDefault,
                IsIdentity = column.IsIdentity,
                IsIdentityAlways = column.IsIdentityAlways,
                IsGenerated = column.IsGenerated,
                ArrayDimensions = column.ArrayDimensions,
                Comment = column.Comment,
                Metadata = CommentMetadata.Parse(column.Comment)
            };
        }
    }

    /// <summary>
    /// Table information with parsed metadata
    /// </summary>
    public class TableInfoWithMetadata : TableInfo
    {
        public CommentMetadata Metadata { get; set; } = new();
        public List<ColumnInfoWithMetadata> Columns { get; set; } = new();

        public static TableInfoWithMetadata FromTableInfo(TableInfo table)
        {
            return new TableInfoWithMetadata
            {
                Name = table.Name,
                Comment = table.Comment,
                Metadata = CommentMetadata.Parse(table.Comment)
            };
        }
    }
}
