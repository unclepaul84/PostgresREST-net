namespace PostgresREST.Models
{
    /// <summary>
    /// Represents information about a database table
    /// </summary>
    public class TableInfo
    {
        public string Name { get; set; } = string.Empty;
        public string Comment { get; set; } = string.Empty;
    }
}
