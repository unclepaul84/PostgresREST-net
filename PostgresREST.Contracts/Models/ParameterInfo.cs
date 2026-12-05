namespace PostgresREST.Models
{
    /// <summary>
 /// Represents information about a stored procedure parameter
    /// </summary>
    public class ParameterInfo
    {
        public string ParameterName { get; set; } = string.Empty;
  public string DataType { get; set; } = string.Empty;
        public string ParameterMode { get; set; } = string.Empty;
        public int OrdinalPosition { get; set; }
    }
}
