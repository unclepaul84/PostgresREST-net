namespace PostgresREST.Models
{
    /// <summary>
    /// Represents information about a stored procedure
    /// </summary>
    public class StoredProcedureInfo
    {
     public string Name { get; set; } = string.Empty;
        public List<ParameterInfo> Parameters { get; set; } = new();
  }
}
