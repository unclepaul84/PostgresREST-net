namespace PostgresREST.Contracts.Policy
{
    public interface IPolicy
    {
        List<string> ExcludedProcs { get; set; }
        List<string> ExcludedTables { get; set; }
    }
}