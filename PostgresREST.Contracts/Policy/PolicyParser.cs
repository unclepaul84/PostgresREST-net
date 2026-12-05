using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PostgresREST.Contracts.Policy;

/// <summary>
/// Represents the root policy configuration
/// </summary>
public class PolicyConfiguration
{
    [JsonPropertyName("Version")]
    public string Version { get; set; } = "1.0";

    [JsonPropertyName("Policy")]
    public Policy Policy { get; set; } = new();
}

/// <summary>
/// Main policy definition with optimized caching using ConcurrentDictionary
/// </summary>
public class Policy : IPolicy
{
    private ConcurrentDictionary<string, byte>? _excludedTablesCache;
    private ConcurrentDictionary<string, byte>? _excludedProcsCache;

    [JsonPropertyName("Excluded_Tables")]
    public List<string> ExcludedTables { get; set; } = new();

    [JsonPropertyName("Excluded_Procs")]
    public List<string> ExcludedProcs { get; set; } = new();

    [JsonPropertyName("Multitenancy")]
    public MultitenancyConfiguration? Multitenancy { get; set; }

    [JsonPropertyName("RBAC")]
    public RbacConfiguration? Rbac { get; set; }

    /// <summary>
    /// Get thread-safe cached ConcurrentDictionary of excluded tables (used as a set)
    /// </summary>
    internal ConcurrentDictionary<string, byte> GetExcludedTablesCache()
    {
        if (_excludedTablesCache == null)
        {
            var cache = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in ExcludedTables)
            {
                cache.TryAdd(table, 0);
            }
            Interlocked.CompareExchange(ref _excludedTablesCache, cache, null);
        }
        return _excludedTablesCache;
    }

    /// <summary>
    /// Get thread-safe cached ConcurrentDictionary of excluded procedures (used as a set)
    /// </summary>
    internal ConcurrentDictionary<string, byte> GetExcludedProcsCache()
    {
        if (_excludedProcsCache == null)
        {
            var cache = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var proc in ExcludedProcs)
            {
                cache.TryAdd(proc, 0);
            }
            Interlocked.CompareExchange(ref _excludedProcsCache, cache, null);
        }
        return _excludedProcsCache;
    }
}

/// <summary>
/// Multi-tenancy configuration
/// </summary>
public class MultitenancyConfiguration
{
    [JsonPropertyName("Tenant_Id_Column_or_Parameter")]
    public string? TenantIdColumnOrParameter { get; set; }
}

/// <summary>
/// Role-Based Access Control configuration with optimized lookups
/// </summary>
public class RbacConfiguration
{
    private ConcurrentDictionary<string, TablePermission>? _tablePermissionsCache;
    private ConcurrentDictionary<string, ProcPermission>? _procPermissionsCache;

    [JsonPropertyName("Allow_If_Not_Defined")]
    public bool AllowIfNotDefined { get; set; } = false;

    [JsonPropertyName("Tables")]
    public List<TablePermission> Tables { get; set; } = new();

    [JsonPropertyName("Procs")]
    public List<ProcPermission> Procs { get; set; } = new();

    /// <summary>
    /// Get thread-safe cached dictionary of table permissions
    /// </summary>
    internal ConcurrentDictionary<string, TablePermission> GetTablePermissionsCache()
    {
        if (_tablePermissionsCache == null)
        {
            var cache = new ConcurrentDictionary<string, TablePermission>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in Tables)
            {
                cache.TryAdd(table.Name, table);
            }
            Interlocked.CompareExchange(ref _tablePermissionsCache, cache, null);
        }
        return _tablePermissionsCache;
    }

    /// <summary>
    /// Get thread-safe cached dictionary of procedure permissions
    /// </summary>
    internal ConcurrentDictionary<string, ProcPermission> GetProcPermissionsCache()
    {
        if (_procPermissionsCache == null)
        {
            var cache = new ConcurrentDictionary<string, ProcPermission>(StringComparer.OrdinalIgnoreCase);
            foreach (var proc in Procs)
            {
                cache.TryAdd(proc.Name, proc);
            }
            Interlocked.CompareExchange(ref _procPermissionsCache, cache, null);
        }
        return _procPermissionsCache;
    }
}

/// <summary>
/// Table-level permissions with optimized role lookups
/// </summary>
public class TablePermission
{
    private ConcurrentDictionary<string, RoleTableAccess>? _roleAccessCache;

    [JsonPropertyName("Name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("RoleActions")]
    public List<RoleTableAccess> RoleActions { get; set; } = new();

    // Deprecated: Keep for backward compatibility
    [JsonPropertyName("Roles")]
    public List<Dictionary<string, RoleTableAccess>>? Roles { get; set; }

    /// <summary>
    /// Get thread-safe cached dictionary of role access
    /// </summary>
    internal ConcurrentDictionary<string, RoleTableAccess> GetRoleAccessCache()
    {
        if (_roleAccessCache == null)
        {
            var cache = new ConcurrentDictionary<string, RoleTableAccess>(StringComparer.OrdinalIgnoreCase);

            // New format: RoleActions
            if (RoleActions != null && RoleActions.Count > 0)
            {
                foreach (var action in RoleActions)
                {
                    if (!string.IsNullOrWhiteSpace(action.Name))
                    {
                        cache.TryAdd(action.Name, action);
                    }
                }
            }
            // Backward compatibility: Roles format
            else if (Roles != null && Roles.Count > 0)
            {
                foreach (var roleDict in Roles)
                {
                    foreach (var (roleName, access) in roleDict)
                    {
                        cache.TryAdd(roleName, access);
                    }
                }
            }

            Interlocked.CompareExchange(ref _roleAccessCache, cache, null);
        }
        return _roleAccessCache;
    }
}

/// <summary>
/// Stored procedure-level permissions with optimized role lookups
/// </summary>
public class ProcPermission
{
    private ConcurrentDictionary<string, RoleProcAccess>? _roleAccessCache;

    [JsonPropertyName("Name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("RoleActions")]
    public List<RoleProcAccess> RoleActions { get; set; } = new();

    // Deprecated: Keep for backward compatibility
    [JsonPropertyName("Roles")]
    public List<Dictionary<string, RoleProcAccess>>? Roles { get; set; }

    /// <summary>
    /// Get thread-safe cached dictionary of role access
    /// </summary>
    internal ConcurrentDictionary<string, RoleProcAccess> GetRoleAccessCache()
    {
        if (_roleAccessCache == null)
        {
            var cache = new ConcurrentDictionary<string, RoleProcAccess>(StringComparer.OrdinalIgnoreCase);

            // New format: RoleActions
            if (RoleActions != null && RoleActions.Count > 0)
            {
                foreach (var action in RoleActions)
                {
                    if (!string.IsNullOrWhiteSpace(action.Name))
                    {
                        cache.TryAdd(action.Name, action);
                    }
                }
            }
            // Backward compatibility: Roles format
            else if (Roles != null && Roles.Count > 0)
            {
                foreach (var roleDict in Roles)
                {
                    foreach (var (roleName, access) in roleDict)
                    {
                        cache.TryAdd(roleName, access);
                    }
                }
            }

            Interlocked.CompareExchange(ref _roleAccessCache, cache, null);
        }
        return _roleAccessCache;
    }
}

/// <summary>
/// Role access definition for tables with optimized verb and column lookups
/// </summary>
public class RoleTableAccess
{
    private ConcurrentDictionary<string, byte>? _allowedVerbsCache;
    private ConcurrentDictionary<string, byte>? _deniedVerbsCache;

    [JsonPropertyName("Name")]
    public string? Name { get; set; }

    [JsonPropertyName("Allowed_VERBS")]
    public List<string> AllowedVerbs { get; set; } = new();

    [JsonPropertyName("Denied_VERBS")]
    public List<string> DeniedVerbs { get; set; } = new();

    [JsonPropertyName("Columns")]
    public ColumnPermissions? Columns { get; set; }

    /// <summary>
    /// Get thread-safe cached ConcurrentDictionary of allowed verbs (used as a set)
    /// </summary>
    internal ConcurrentDictionary<string, byte> GetAllowedVerbsCache()
    {
        if (_allowedVerbsCache == null)
        {
            var cache = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var verb in AllowedVerbs)
            {
                cache.TryAdd(verb, 0);
            }
            Interlocked.CompareExchange(ref _allowedVerbsCache, cache, null);
        }
        return _allowedVerbsCache;
    }

    /// <summary>
    /// Get thread-safe cached ConcurrentDictionary of denied verbs (used as a set)
    /// </summary>
    internal ConcurrentDictionary<string, byte> GetDeniedVerbsCache()
    {
        if (_deniedVerbsCache == null)
        {
            var cache = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var verb in DeniedVerbs)
            {
                cache.TryAdd(verb, 0);
            }
            Interlocked.CompareExchange(ref _deniedVerbsCache, cache, null);
        }
        return _deniedVerbsCache;
    }
}

/// <summary>
/// Role access definition for stored procedures with optimized verb lookups
/// </summary>
public class RoleProcAccess
{
    private ConcurrentDictionary<string, byte>? _allowedVerbsCache;
    private ConcurrentDictionary<string, byte>? _deniedVerbsCache;

    [JsonPropertyName("Name")]
    public string? Name { get; set; }

    [JsonPropertyName("Allowed_VERBS")]
    public List<string> AllowedVerbs { get; set; } = new();

    [JsonPropertyName("Denied_VERBS")]
    public List<string> DeniedVerbs { get; set; } = new();

    /// <summary>
    /// Get thread-safe cached ConcurrentDictionary of allowed verbs (used as a set)
    /// </summary>
    internal ConcurrentDictionary<string, byte> GetAllowedVerbsCache()
    {
        if (_allowedVerbsCache == null)
        {
            var cache = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var verb in AllowedVerbs)
            {
                cache.TryAdd(verb, 0);
            }
            Interlocked.CompareExchange(ref _allowedVerbsCache, cache, null);
        }
        return _allowedVerbsCache;
    }

    /// <summary>
    /// Get thread-safe cached ConcurrentDictionary of denied verbs (used as a set)
    /// </summary>
    internal ConcurrentDictionary<string, byte> GetDeniedVerbsCache()
    {
        if (_deniedVerbsCache == null)
        {
            var cache = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var verb in DeniedVerbs)
            {
                cache.TryAdd(verb, 0);
            }
            Interlocked.CompareExchange(ref _deniedVerbsCache, cache, null);
        }
        return _deniedVerbsCache;
    }
}

/// <summary>
/// Column-level permissions with optimized lookups using ConcurrentDictionary
/// </summary>
public class ColumnPermissions
{
    private ConcurrentDictionary<string, byte>? _allowViewCache;
    private ConcurrentDictionary<string, byte>? _allowEditCache;
    private ConcurrentDictionary<string, byte>? _denyViewCache;
    private ConcurrentDictionary<string, byte>? _denyEditCache;

    [JsonPropertyName("Allow_View")]
    public List<string> AllowView { get; set; } = new();

    [JsonPropertyName("Allow_Edit")]
    public List<string> AllowEdit { get; set; } = new();

    [JsonPropertyName("Deny_View")]
    public List<string> DenyView { get; set; } = new();

    [JsonPropertyName("Deny_Edit")]
    public List<string> DenyEdit { get; set; } = new();

    /// <summary>
    /// Get thread-safe cached ConcurrentDictionary of viewable columns (used as a set)
    /// </summary>
    internal ConcurrentDictionary<string, byte> GetAllowViewCache()
    {
        if (_allowViewCache == null)
        {
            var cache = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var column in AllowView)
            {
                cache.TryAdd(column, 0);
            }
            Interlocked.CompareExchange(ref _allowViewCache, cache, null);
        }
        return _allowViewCache;
    }

    /// <summary>
    /// Get thread-safe cached ConcurrentDictionary of editable columns (used as a set)
    /// </summary>
    internal ConcurrentDictionary<string, byte> GetAllowEditCache()
    {
        if (_allowEditCache == null)
        {
            var cache = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var column in AllowEdit)
            {
                cache.TryAdd(column, 0);
            }
            Interlocked.CompareExchange(ref _allowEditCache, cache, null);
        }
        return _allowEditCache;
    }

    /// <summary>
    /// Get thread-safe cached ConcurrentDictionary of denied view columns (used as a set)
    /// </summary>
    internal ConcurrentDictionary<string, byte> GetDenyViewCache()
    {
        if (_denyViewCache == null)
        {
            var cache = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var column in DenyView)
            {
                cache.TryAdd(column, 0);
            }
            Interlocked.CompareExchange(ref _denyViewCache, cache, null);
        }
        return _denyViewCache;
    }

    /// <summary>
    /// Get thread-safe cached ConcurrentDictionary of denied edit columns (used as a set)
    /// </summary>
    internal ConcurrentDictionary<string, byte> GetDenyEditCache()
    {
        if (_denyEditCache == null)
        {
            var cache = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (var column in DenyEdit)
            {
                cache.TryAdd(column, 0);
            }
            Interlocked.CompareExchange(ref _denyEditCache, cache, null);
        }
        return _denyEditCache;
    }
}

/// <summary>
/// Parser for policy configuration files
/// </summary>
public class PolicyParser
{
    private readonly JsonSerializerOptions _jsonOptions;

    public PolicyParser()
    {
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };
    }

    /// <summary>
    /// Parse policy from JSON string
    /// </summary>
    public PolicyConfiguration Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new ArgumentException("JSON content cannot be null or empty", nameof(json));

        try
        {
            var policy = JsonSerializer.Deserialize<PolicyConfiguration>(json, _jsonOptions);
            if (policy == null)
                throw new InvalidOperationException("Failed to deserialize policy configuration");

            ValidatePolicy(policy);
            return policy;
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Invalid JSON format: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Parse policy from file
    /// </summary>
    public async Task<PolicyConfiguration> ParseFromFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Policy file not found: {filePath}");

        var json = await File.ReadAllTextAsync(filePath, cancellationToken);
        return Parse(json);
    }

    /// <summary>
    /// Serialize policy to JSON string
    /// </summary>
    public string Serialize(PolicyConfiguration policy)
    {
        if (policy == null)
            throw new ArgumentNullException(nameof(policy));

        return JsonSerializer.Serialize(policy, _jsonOptions);
    }

    /// <summary>
    /// Save policy to file
    /// </summary>
    public async Task SaveToFileAsync(PolicyConfiguration policy, string filePath, CancellationToken cancellationToken = default)
    {
        if (policy == null)
            throw new ArgumentNullException(nameof(policy));

        var json = Serialize(policy);
        await File.WriteAllTextAsync(filePath, json, cancellationToken);
    }

    /// <summary>
    /// Validate policy configuration
    /// </summary>
    private void ValidatePolicy(PolicyConfiguration policy)
    {
        if (string.IsNullOrWhiteSpace(policy.Version))
            throw new InvalidOperationException("Policy version is required");

        if (policy.Policy == null)
            throw new InvalidOperationException("Policy section is required");

        // Validate table permissions
        if (policy.Policy.Rbac?.Tables != null)
        {
            foreach (var table in policy.Policy.Rbac.Tables)
            {
                if (string.IsNullOrWhiteSpace(table.Name))
                    throw new InvalidOperationException("Table name is required in RBAC configuration");

                // Validate new RoleActions format
                if (table.RoleActions != null && table.RoleActions.Count > 0)
                {
                    foreach (var action in table.RoleActions)
                    {
                        if (string.IsNullOrWhiteSpace(action.Name))
                            throw new InvalidOperationException($"Action name cannot be empty in table '{table.Name}'");

                        ValidateVerbs(action.AllowedVerbs, $"table '{table.Name}', action '{action.Name}' (Allowed_VERBS)");
                        ValidateVerbs(action.DeniedVerbs, $"table '{table.Name}', action '{action.Name}' (Denied_VERBS)");
                    }
                }
                // Validate legacy Roles format for backward compatibility
                else if (table.Roles != null && table.Roles.Count > 0)
                {
                    foreach (var roleDict in table.Roles)
                    {
                        foreach (var (roleName, access) in roleDict)
                        {
                            if (string.IsNullOrWhiteSpace(roleName))
                                throw new InvalidOperationException("Role name cannot be empty");

                            ValidateVerbs(access.AllowedVerbs, $"table '{table.Name}', role '{roleName}' (Allowed_VERBS)");
                            ValidateVerbs(access.DeniedVerbs, $"table '{table.Name}', role '{roleName}' (Denied_VERBS)");
                        }
                    }
                }
            }
        }

        // Validate procedure permissions
        if (policy.Policy.Rbac?.Procs != null)
        {
            foreach (var proc in policy.Policy.Rbac.Procs)
            {
                if (string.IsNullOrWhiteSpace(proc.Name))
                    throw new InvalidOperationException("Procedure name is required in RBAC configuration");

                // Validate new RoleActions format
                if (proc.RoleActions != null && proc.RoleActions.Count > 0)
                {
                    foreach (var action in proc.RoleActions)
                    {
                        if (string.IsNullOrWhiteSpace(action.Name))
                            throw new InvalidOperationException($"Action name cannot be empty in procedure '{proc.Name}'");

                        ValidateVerbs(action.AllowedVerbs, $"procedure '{proc.Name}', action '{action.Name}' (Allowed_VERBS)");
                        ValidateVerbs(action.DeniedVerbs, $"procedure '{proc.Name}', action '{action.Name}' (Denied_VERBS)");
                    }
                }
                // Validate legacy Roles format for backward compatibility
                else if (proc.Roles != null && proc.Roles.Count > 0)
                {
                    foreach (var roleDict in proc.Roles)
                    {
                        foreach (var (roleName, access) in roleDict)
                        {
                            if (string.IsNullOrWhiteSpace(roleName))
                                throw new InvalidOperationException("Role name cannot be empty");

                            ValidateVerbs(access.AllowedVerbs, $"procedure '{proc.Name}', role '{roleName}' (Allowed_VERBS)");
                            ValidateVerbs(access.DeniedVerbs, $"procedure '{proc.Name}', role '{roleName}' (Denied_VERBS)");
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Validate HTTP verbs
    /// </summary>
    private void ValidateVerbs(List<string> verbs, string context)
    {
        var validVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "GET", "POST", "PUT", "DELETE", "PATCH", "*"
        };

        foreach (var verb in verbs)
        {
            if (!validVerbs.Contains(verb))
                throw new InvalidOperationException(
                    $"Invalid HTTP verb '{verb}' in {context}. Valid verbs are: {string.Join(", ", validVerbs)}");
        }
    }
}

/// <summary>
/// Helper extensions for policy queries with optimized lookups using ConcurrentDictionary
/// </summary>
public static class PolicyExtensions
{
    private static readonly HashSet<string> ValidVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET", "POST", "PUT", "DELETE", "PATCH"
    };

    /// <summary>
    /// Check if a table is excluded (O(1) ConcurrentDictionary lookup)
    /// </summary>
    public static bool IsTableExcluded(this Policy policy, string tableName)
    {
        return policy.GetExcludedTablesCache().ContainsKey(tableName);
    }

    /// <summary>
    /// Check if a procedure is excluded (O(1) ConcurrentDictionary lookup)
    /// </summary>
    public static bool IsProcExcluded(this Policy policy, string procName)
    {
        return policy.GetExcludedProcsCache().ContainsKey(procName);
    }

    /// <summary>
    /// Get table permissions for a specific table (O(1) Dictionary lookup)
    /// </summary>
    public static TablePermission? GetTablePermission(this RbacConfiguration rbac, string tableName)
    {
        rbac.GetTablePermissionsCache().TryGetValue(tableName, out var permission);
        return permission;
    }

    /// <summary>
    /// Get procedure permissions for a specific procedure (O(1) Dictionary lookup)
    /// </summary>
    public static ProcPermission? GetProcPermission(this RbacConfiguration rbac, string procName)
    {
        rbac.GetProcPermissionsCache().TryGetValue(procName, out var permission);
        return permission;
    }

    /// <summary>
    /// Check if a role has access to a table with a specific verb (O(1) lookups)
    /// Supports wildcard (*) matching and DENY precedence
    /// </summary>
    public static bool HasTableAccess(this TablePermission table, string roleName, string verb)
    {
        // Check specific role first
        var roleAccess = table.GetRoleAccess(roleName);

        // Check wildcard role
        var wildcardAccess = table.GetRoleAccess("*");

        // Evaluate specific role
        bool? specificResult = null;
        if (roleAccess != null)
        {
            specificResult = IsVerbAllowed(roleAccess.GetAllowedVerbsCache(), roleAccess.GetDeniedVerbsCache(), verb);
        }

        // Evaluate wildcard role
        bool? wildcardResult = null;
        if (wildcardAccess != null)
        {
            wildcardResult = IsVerbAllowed(wildcardAccess.GetAllowedVerbsCache(), wildcardAccess.GetDeniedVerbsCache(), verb);
        }

        // If either explicitly denies, return false
        if (specificResult == false || wildcardResult == false)
        {
            return false;
        }

        // If either allows, return true
        if (specificResult == true || wildcardResult == true)
        {
            return true;
        }

        // No matching permission found
        return false;
    }

    /// <summary>
    /// Check if multiple roles have access to a table with a specific verb
    /// Combines all role permissions with logical OR (union), DENY takes precedence over ALLOW
    /// If ANY role allows and NO role denies, access is granted
    /// </summary>
    public static bool HasTableAccessForMultipleRoles(this TablePermission table, IEnumerable<string>? roleNames, string verb)
    {
        bool hasAnyAllowedAccess = false;
        bool hasExplicitDeny = false;

        if (roleNames != null)
            foreach (var roleName in roleNames)
            {
                var roleAccess = table.GetRoleAccess(roleName);

                // Check wildcard role
                var wildcardAccess = table.GetRoleAccess("*");

                if (roleAccess == null && wildcardAccess == null)
                {
                    // No permission found for this role - skip to next role
                    continue;
                }

                // Evaluate specific role and wildcard role
                var specificAccess = roleAccess != null ?
                    IsVerbAllowed(roleAccess.GetAllowedVerbsCache(), roleAccess.GetDeniedVerbsCache(), verb) :
                    (bool?)null;

                var wildcardRoleAccess = wildcardAccess != null ?
                    IsVerbAllowed(wildcardAccess.GetAllowedVerbsCache(), wildcardAccess.GetDeniedVerbsCache(), verb) :
                    (bool?)null;

                // If either specific or wildcard explicitly denies, mark as denied
                if (specificAccess == false || wildcardRoleAccess == false)
                {
                    hasExplicitDeny = true;
                }

                // If either allows, mark as having allowed access
                if (specificAccess == true || wildcardRoleAccess == true)
                {
                    hasAnyAllowedAccess = true;
                }
            }

        // DENY takes precedence: if any role denies, deny access
        if (hasExplicitDeny)
        {
            return false;
        }

        // If at least one role allows, grant access
        return hasAnyAllowedAccess;
    }

    /// <summary>
    /// Check if a role has access to a procedure with a specific verb (O(1) lookups)
    /// Supports wildcard (*) matching and DENY precedence
    /// </summary>
    public static bool HasProcAccess(this ProcPermission proc, string roleName, string verb)
    {
        // Check specific role first
        var roleAccess = proc.GetRoleAccess(roleName);

        // Check wildcard role
        var wildcardAccess = proc.GetRoleAccess("*");

        // Evaluate specific role
        bool? specificResult = null;
        if (roleAccess != null)
        {
            specificResult = IsVerbAllowed(roleAccess.GetAllowedVerbsCache(), roleAccess.GetDeniedVerbsCache(), verb);
        }

        // Evaluate wildcard role
        bool? wildcardResult = null;
        if (wildcardAccess != null)
        {
            wildcardResult = IsVerbAllowed(wildcardAccess.GetAllowedVerbsCache(), wildcardAccess.GetDeniedVerbsCache(), verb);
        }

        // If either explicitly denies, return false
        if (specificResult == false || wildcardResult == false)
        {
            return false;
        }

        // If either allows, return true
        if (specificResult == true || wildcardResult == true)
        {
            return true;
        }

        // No matching permission found
        return false;
    }

    /// <summary>
    /// Check if multiple roles have access to a procedure with a specific verb
    /// Combines all role permissions with logical OR (union), DENY takes precedence over ALLOW
    /// If ANY role allows and NO role denies, access is granted
    /// </summary>
    public static bool HasProcAccessForMultipleRoles(this ProcPermission proc, IEnumerable<string> roleNames, string verb)
    {
        bool hasAnyAllowedAccess = false;
        bool hasExplicitDeny = false;

        foreach (var roleName in roleNames)
        {
            var roleAccess = proc.GetRoleAccess(roleName);

            // Check wildcard role
            var wildcardAccess = proc.GetRoleAccess("*");

            if (roleAccess == null && wildcardAccess == null)
            {
                // No permission found for this role - skip to next role
                continue;
            }

            // Evaluate specific role and wildcard role
            var specificAccess = roleAccess != null ?
                IsVerbAllowed(roleAccess.GetAllowedVerbsCache(), roleAccess.GetDeniedVerbsCache(), verb) :
                (bool?)null;

            var wildcardRoleAccess = wildcardAccess != null ?
                IsVerbAllowed(wildcardAccess.GetAllowedVerbsCache(), wildcardAccess.GetDeniedVerbsCache(), verb) :
                (bool?)null;

            // If either specific or wildcard explicitly denies, mark as denied
            if (specificAccess == false || wildcardRoleAccess == false)
            {
                hasExplicitDeny = true;
            }

            // If either allows, mark as having allowed access
            if (specificAccess == true || wildcardRoleAccess == true)
            {
                hasAnyAllowedAccess = true;
            }
        }

        // DENY takes precedence: if any role denies, deny access
        if (hasExplicitDeny)
        {
            return false;
        }

        // If at least one role allows, grant access
        return hasAnyAllowedAccess;
    }

    /// <summary>
    /// Check if a verb is allowed based on allow/deny lists with wildcard support
    /// DENY takes precedence over ALLOW
    /// Returns null if verb is neither explicitly allowed nor denied
    /// </summary>
    private static bool? IsVerbAllowed(ConcurrentDictionary<string, byte> allowedVerbs, ConcurrentDictionary<string, byte> deniedVerbs, string verb)
    {
        // Check if verb is denied (takes precedence)
        if (deniedVerbs.ContainsKey(verb) || deniedVerbs.ContainsKey("*"))
        {
            return false;
        }

        // Check if verb is allowed
        if (allowedVerbs.ContainsKey(verb) || allowedVerbs.ContainsKey("*"))
        {
            return true;
        }

        // Neither allowed nor denied explicitly
        return null;
    }

    /// <summary>
    /// Check if a role can view a specific column (O(1) ConcurrentDictionary lookups)
    /// Supports wildcard (*) matching and DENY precedence
    /// </summary>
    public static bool CanViewColumn(this RoleTableAccess access, string columnName)
    {
        if (access.Columns == null) return true;

        var denyView = access.Columns.GetDenyViewCache();

        // Deny takes precedence - check for explicit deny or wildcard deny
        if (denyView.ContainsKey(columnName) || denyView.ContainsKey("*"))
            return false;

        var allowView = access.Columns.GetAllowViewCache();

        // If Allow_View is empty or contains wildcard, allow all (except denied)
        if (allowView.Count == 0 || allowView.ContainsKey("*"))
            return true;

        // Check if column is explicitly allowed
        return allowView.ContainsKey(columnName);
    }

    /// <summary>
    /// Check if a role can edit a specific column (O(1) ConcurrentDictionary lookups)
    /// Supports wildcard (*) matching and DENY precedence
    /// </summary>
    public static bool CanEditColumn(this RoleTableAccess access, string columnName)
    {
        if (access.Columns == null) return true;

        var denyEdit = access.Columns.GetDenyEditCache();

        // Deny takes precedence - check for explicit deny or wildcard deny
        if (denyEdit.ContainsKey(columnName) || denyEdit.ContainsKey("*"))
            return false;

        var allowEdit = access.Columns.GetAllowEditCache();

        // If Allow_Edit is empty or contains wildcard, allow all (except denied)
        if (allowEdit.Count == 0 || allowEdit.ContainsKey("*"))
            return true;

        // Check if column is explicitly allowed
        return allowEdit.ContainsKey(columnName);
    }

    /// <summary>
    /// Check if multiple roles can view a specific column
    /// Combines all role permissions with logical OR (union), DENY takes precedence over ALLOW
    /// If ANY role allows and NO role denies, access is granted
    /// </summary>
    public static bool CanViewColumnForMultipleRoles(this TablePermission table, IEnumerable<string> roleNames, string columnName)
    {
        bool hasAnyAllowedView = false;

        foreach (var roleName in roleNames)
        {
            var roleAccess = table.GetRoleAccess(roleName);
            var wildcardAccess = table.GetRoleAccess("*");

            if (roleAccess == null && wildcardAccess == null)
            {
                continue;
            }

            // Check if specific role explicitly denies (has DenyView and column is in it)
            if (roleAccess?.Columns != null)
            {
                var denyView = roleAccess.Columns.GetDenyViewCache();
                if (denyView.ContainsKey(columnName) || denyView.ContainsKey("*"))
                {
                    return false; // Explicit deny
                }
            }

            // Check if wildcard role explicitly denies
            if (wildcardAccess?.Columns != null)
            {
                var denyView = wildcardAccess.Columns.GetDenyViewCache();
                if (denyView.ContainsKey(columnName) || denyView.ContainsKey("*"))
                {
                    return false; // Explicit deny
                }
            }

            // Check if specific role allows the column
            if (roleAccess?.Columns != null)
            {
                var allowView = roleAccess.Columns.GetAllowViewCache();
                // If allow list is empty or has wildcard, or contains the column, it's allowed
                if (allowView.Count == 0 || allowView.ContainsKey("*") || allowView.ContainsKey(columnName))
                {
                    hasAnyAllowedView = true;
                }
            }
            else if (roleAccess != null)
            {
                // No column restrictions means allow all
                hasAnyAllowedView = true;
            }

            // Check if wildcard role allows the column
            if (wildcardAccess?.Columns != null)
            {
                var allowView = wildcardAccess.Columns.GetAllowViewCache();
                if (allowView.Count == 0 || allowView.ContainsKey("*") || allowView.ContainsKey(columnName))
                {
                    hasAnyAllowedView = true;
                }
            }
            else if (wildcardAccess != null)
            {
                // No column restrictions means allow all
                hasAnyAllowedView = true;
            }
        }

        return hasAnyAllowedView;
    }

    /// <summary>
    /// Check if multiple roles can edit a specific column
    /// Combines all role permissions with logical OR (union), DENY takes precedence over ALLOW
    /// If ANY role allows and NO role denies, access is granted
    /// </summary>
    public static bool CanEditColumnForMultipleRoles(this TablePermission table, IEnumerable<string> roleNames, string columnName)
    {
        bool hasAnyAllowedEdit = false;

        foreach (var roleName in roleNames)
        {
            var roleAccess = table.GetRoleAccess(roleName);
            var wildcardAccess = table.GetRoleAccess("*");

            if (roleAccess == null && wildcardAccess == null)
            {
                continue;
            }

            // Check if specific role explicitly denies
            if (roleAccess?.Columns != null)
            {
                var denyEdit = roleAccess.Columns.GetDenyEditCache();
                if (denyEdit.ContainsKey(columnName) || denyEdit.ContainsKey("*"))
                {
                    return false; // Explicit deny
                }
            }

            // Check if wildcard role explicitly denies
            if (wildcardAccess?.Columns != null)
            {
                var denyEdit = wildcardAccess.Columns.GetDenyEditCache();
                if (denyEdit.ContainsKey(columnName) || denyEdit.ContainsKey("*"))
                {
                    return false; // Explicit deny
                }
            }

            // Check if specific role allows the column
            if (roleAccess?.Columns != null)
            {
                var allowEdit = roleAccess.Columns.GetAllowEditCache();
                // If allow list is empty or has wildcard, or contains the column, it's allowed
                if (allowEdit.Count == 0 || allowEdit.ContainsKey("*") || allowEdit.ContainsKey(columnName))
                {
                    hasAnyAllowedEdit = true;
                }
            }
            else if (roleAccess != null)
            {
                // No column restrictions means allow all
                hasAnyAllowedEdit = true;
            }

            // Check if wildcard role allows the column
            if (wildcardAccess?.Columns != null)
            {
                var allowEdit = wildcardAccess.Columns.GetAllowEditCache();
                if (allowEdit.Count == 0 || allowEdit.ContainsKey("*") || allowEdit.ContainsKey(columnName))
                {
                    hasAnyAllowedEdit = true;
                }
            }
            else if (wildcardAccess != null)
            {
                // No column restrictions means allow all
                hasAnyAllowedEdit = true;
            }
        }

        return hasAnyAllowedEdit;
    }

    /// <summary>
    /// Get role access for a table (O(1) lookup)
    /// </summary>
    public static RoleTableAccess? GetRoleAccess(this TablePermission table, string roleName)
    {
        table.GetRoleAccessCache().TryGetValue(roleName, out var access);
        return access;
    }

    /// <summary>
    /// Get role access for a procedure (O(1) lookup)
    /// </summary>
    public static RoleProcAccess? GetRoleAccess(this ProcPermission proc, string roleName)
    {
        proc.GetRoleAccessCache().TryGetValue(roleName, out var access);
        return access;
    }
}
