namespace PostgresREST.Helpers;

internal static class PolicyAccess
{
    public static bool IsDenied(IEnumerable<string>? deniedVerbs, string verb) =>
        deniedVerbs?.Any(denied =>
            denied == "*" || denied.Equals(verb, StringComparison.OrdinalIgnoreCase)) == true;
}
