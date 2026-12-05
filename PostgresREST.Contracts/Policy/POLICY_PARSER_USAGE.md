# Policy Parser Usage Guide

## Overview

The Policy Parser provides a strongly-typed way to work with PostgreSQL REST API access control policies. It includes JSON schema validation, serialization/deserialization, and helper methods for querying policy rules with support for:
- **Wildcard roles** (`*`) for universal rules
- **Wildcard verbs** (`*`) and **wildcard columns** (`*`)
- **Denied_VERBS** with precedence over allowed verbs
- **Multi-role evaluation** with OR logic (union of permissions)
- **DENY precedence** - any deny blocks access

## Components

### 1. JSON Schema (`policy-schema.json`)
Defines the structure and validation rules for policy files.

### 2. C# Classes
- `PolicyConfiguration` - Root configuration object
- `Policy` - Main policy definition
- `MultitenancyConfiguration` - Multi-tenancy settings
- `RbacConfiguration` - Role-based access control settings
- `TablePermission` - Table-level permissions
- `ProcPermission` - Stored procedure-level permissions
- `RoleTableAccess` - Role access for tables (with AllowedVerbs and DeniedVerbs)
- `RoleProcAccess` - Role access for procedures (with AllowedVerbs and DeniedVerbs)
- `ColumnPermissions` - Column-level permissions

### 3. Parser (`PolicyParser`)
Main parser class with serialization/deserialization capabilities.

### 4. Extension Methods (`PolicyExtensions`)
Helper methods for querying policy rules, including multi-role support.

## Basic Usage

### Parse Policy from JSON String

```csharp
using PostgresREST.Contracts.Policy;

var parser = new PolicyParser();
var json = File.ReadAllText("policy.json");
var policy = parser.Parse(json);

// Access policy properties
Console.WriteLine($"Version: {policy.Version}");
Console.WriteLine($"Excluded Tables: {string.Join(", ", policy.Policy.ExcludedTables)}");
```

### Parse Policy from File

```csharp
var parser = new PolicyParser();
var policy = await parser.ParseFromFileAsync("policy.json");
```

### Create and Save Policy with Wildcards and Denied_VERBS

```csharp
var policy = new PolicyConfiguration
{
    Version = "1.0",
    Policy = new Policy
    {
        ExcludedTables = new List<string> { "AuditLog", "SystemConfig" },
        ExcludedProcs = new List<string> { "sp_AdminOnly" },
        Multitenancy = new MultitenancyConfiguration
        {
            TenantIdColumnOrParameter = "tenant_id"
        },
        Rbac = new RbacConfiguration
        {
            AllowIfNotDefined = false,
            Tables = new List<TablePermission>
            {
                new TablePermission
                {
                    Name = "Accounts",
                    RoleActions = new List<RoleTableAccess>
                    {
                        // Wildcard role - applies to everyone
                        new RoleTableAccess
                        {
                            Name = "*",
                            AllowedVerbs = new List<string> { "GET" },
                            DeniedVerbs = new List<string> { "DELETE" },
                            Columns = new ColumnPermissions
                            {
                                AllowView = new List<string> { "*" },
                                DenyView = new List<string> { "password", "ssn" }
                            }
                        },
                        // Admin role - full access
                        new RoleTableAccess
                        {
                            Name = "Admin",
                            AllowedVerbs = new List<string> { "*" },
                            DeniedVerbs = new List<string>(),
                            Columns = new ColumnPermissions
                            {
                                AllowView = new List<string> { "*" },
                                AllowEdit = new List<string> { "*" }
                            }
                        },
                        // User role - limited access
                        new RoleTableAccess
                        {
                            Name = "User",
                            AllowedVerbs = new List<string> { "GET", "PUT" },
                            DeniedVerbs = new List<string> { "POST", "DELETE" },
                            Columns = new ColumnPermissions
                            {
                                AllowView = new List<string> { "account_id", "account_name", "balance" },
                                AllowEdit = new List<string> { "account_name" },
                                DenyView = new List<string> { "password", "ssn" },
                                DenyEdit = new List<string> { "account_id", "balance" }
                            }
                        }
                    }
                }
            },
            Procs = new List<ProcPermission>
            {
                new ProcPermission
                {
                    Name = "CreateAccount",
                    RoleActions = new List<RoleProcAccess>
                    {
                        new RoleProcAccess
                        {
                            Name = "Admin",
                            AllowedVerbs = new List<string> { "POST" },
                            DeniedVerbs = new List<string>()
                        },
                        new RoleProcAccess
                        {
                            Name = "User",
                            AllowedVerbs = new List<string>(),
                            DeniedVerbs = new List<string> { "*" }
                        }
                    }
                }
            }
        }
    }
};

var parser = new PolicyParser();
await parser.SaveToFileAsync(policy, "new-policy.json");
```

## Query Policy Rules

### Check if Table/Procedure is Excluded

```csharp
var policy = parser.Parse(json);

if (policy.Policy.IsTableExcluded("SensitiveTable"))
{
    Console.WriteLine("Table is excluded from API");
}

if (policy.Policy.IsProcExcluded("AdminProc"))
{
    Console.WriteLine("Procedure is excluded from API");
}
```

### Get Permissions for a Table

```csharp
var rbac = policy.Policy.Rbac;
var tablePermission = rbac?.GetTablePermission("Accounts");

if (tablePermission != null)
{
    Console.WriteLine($"Found permissions for table: {tablePermission.Name}");
}
```

### Check Single Role Access

```csharp
var tablePermission = rbac.GetTablePermission("Accounts");

if (tablePermission != null)
{
    // Single role check (includes wildcard role evaluation)
    bool canGet = tablePermission.HasTableAccess("Admin", "GET");
    bool canDelete = tablePermission.HasTableAccess("User", "DELETE");

    Console.WriteLine($"Admin can GET: {canGet}");
    Console.WriteLine($"User can DELETE: {canDelete}");  // False due to wildcard deny
}
```

### Check Multiple Roles Access (OR Logic)

```csharp
var tablePermission = rbac.GetTablePermission("Accounts");

if (tablePermission != null)
{
    // User has multiple roles - check combined permissions
    var userRoles = new[] { "User", "DataAnalyst", "ReadOnly" };

    // OR logic: if ANY role allows the verb, access is granted
    bool canGet = tablePermission.HasTableAccessForMultipleRoles(userRoles, "GET");
    bool canPost = tablePermission.HasTableAccessForMultipleRoles(userRoles, "POST");
    bool canDelete = tablePermission.HasTableAccessForMultipleRoles(userRoles, "DELETE");

    Console.WriteLine($"Combined roles can GET: {canGet}");
    Console.WriteLine($"Combined roles can POST: {canPost}");
    Console.WriteLine($"Combined roles can DELETE: {canDelete}");  // False if any role denies
}
```

### Check Column-Level Permissions (Single Role)

```csharp
var tablePermission = rbac.GetTablePermission("Accounts");
if (tablePermission != null)
{
    var roleAccess = tablePermission.GetRoleAccess("User");
    if (roleAccess != null)
    {
        bool canViewBalance = roleAccess.CanViewColumn("balance");
        bool canEditBalance = roleAccess.CanEditColumn("balance");
        bool canViewPassword = roleAccess.CanViewColumn("password");

        Console.WriteLine($"User can view balance: {canViewBalance}");
        Console.WriteLine($"User can edit balance: {canEditBalance}");
        Console.WriteLine($"User can view password: {canViewPassword}");  // False (denied)
    }
}
```

### Check Column-Level Permissions (Multiple Roles)

```csharp
var tablePermission = rbac.GetTablePermission("Accounts");
if (tablePermission != null)
{
    var userRoles = new[] { "User", "DataAnalyst" };

    // OR logic: if ANY role allows column access
    bool canView = tablePermission.CanViewColumnForMultipleRoles(userRoles, "balance");
    bool canEdit = tablePermission.CanEditColumnForMultipleRoles(userRoles, "balance");
    bool canViewPassword = tablePermission.CanViewColumnForMultipleRoles(userRoles, "password");

    Console.WriteLine($"Combined roles can view balance: {canView}");
    Console.WriteLine($"Combined roles can edit balance: {canEdit}");
    Console.WriteLine($"Combined roles can view password: {canViewPassword}");  // False if any denies
}
```

### Check Procedure Access

```csharp
var procPermission = rbac.GetProcPermission("CreateAccount");

if (procPermission != null)
{
    // Single role
    bool adminCanPost = procPermission.HasProcAccess("Admin", "POST");
    bool userCanPost = procPermission.HasProcAccess("User", "POST");

    Console.WriteLine($"Admin can POST: {adminCanPost}");
    Console.WriteLine($"User can POST: {userCanPost}");

    // Multiple roles (OR logic)
    var roles = new[] { "Admin", "User", "Guest" };
    bool canPost = procPermission.HasProcAccessForMultipleRoles(roles, "POST");
    Console.WriteLine($"Combined roles can POST: {canPost}");
}
```

## Permission Evaluation Logic

### HTTP Verb Permissions (with Denied_VERBS)
1. If verb is in `Denied_VERBS` (or wildcard `*` is in Denied_VERBS), access is **DENIED**
2. If verb is in `Allowed_VERBS` (or wildcard `*` is in Allowed_VERBS), access is **ALLOWED**
3. Otherwise, access is **DENIED**
4. **DENY always takes precedence over ALLOW**

### Column View Permissions
1. If column is in `Deny_View` (or wildcard `*` is in Deny_View), access is **DENIED**
2. If `Allow_View` is empty or contains wildcard `*`, all columns are allowed (except denied)
3. If `Allow_View` has entries, only those columns are allowed
4. If no `Columns` object exists, all columns are allowed

### Column Edit Permissions
1. If column is in `Deny_Edit` (or wildcard `*` is in Deny_Edit), access is **DENIED**
2. If `Allow_Edit` is empty or contains wildcard `*`, all columns are allowed (except denied)
3. If `Allow_Edit` has entries, only those columns are allowed
4. If no `Columns` object exists, all columns are allowed

### Multi-Role Evaluation (OR Logic)
When a user has multiple roles:
1. Collect permissions from ALL roles (union)
2. If **ANY** role explicitly denies an action ? **DENY**
3. If **ANY** role allows and **NO** role denies ? **ALLOW**
4. Otherwise ? **DENY**

**Example**:
```
User has roles: ["Admin", "User"]
- Admin: Allowed_VERBS = ["GET", "POST"]
- User: Allowed_VERBS = ["GET", "PUT"]

Result: User can GET, POST, and PUT (union of permissions)
```

**Example with DENY**:
```
User has roles: ["Admin", "User"]
- Admin: Allowed_VERBS = ["GET", "POST", "DELETE"]
- User: Allowed_VERBS = ["GET", "POST"], Denied_VERBS = ["DELETE"]

Result: User can GET and POST, but CANNOT DELETE (deny wins)
```

### Wildcard Role Evaluation
The wildcard role (`*`) is **always** evaluated alongside specific roles:
1. Check specific role permissions
2. Check wildcard role (`*`) permissions
3. If **either** denies ? **DENY**
4. If **either** allows ? **ALLOW**
5. Otherwise ? **DENY**

## Complete Example: Authorization Middleware

### Single Role Authorization Service

```csharp
public class PolicyAuthorizationService
{
    private readonly PolicyConfiguration _policy;

    public PolicyAuthorizationService(PolicyConfiguration policy)
    {
        _policy = policy;
    }

    public bool CanAccessTable(string tableName, string roleName, string httpVerb)
    {
        // Check if table is excluded
        if (_policy.Policy.IsTableExcluded(tableName))
            return false;

        var rbac = _policy.Policy.Rbac;
        if (rbac == null)
            return false;

        // Get table permissions
        var tablePermission = rbac.GetTablePermission(tableName);
        if (tablePermission == null)
            return rbac.AllowIfNotDefined;

        // Check role access (includes wildcard role evaluation and Denied_VERBS)
        return tablePermission.HasTableAccess(roleName, httpVerb);
    }

    public bool CanViewColumn(string tableName, string roleName, string columnName)
    {
        var rbac = _policy.Policy.Rbac;
        if (rbac == null) return true;

        var tablePermission = rbac.GetTablePermission(tableName);
        if (tablePermission == null) return true;

        var roleAccess = tablePermission.GetRoleAccess(roleName);
        if (roleAccess == null)
        {
            // Check wildcard role
            roleAccess = tablePermission.GetRoleAccess("*");
            if (roleAccess == null)
                return rbac.AllowIfNotDefined;
        }

        return roleAccess.CanViewColumn(columnName);
    }

    public bool CanEditColumn(string tableName, string roleName, string columnName)
    {
        var rbac = _policy.Policy.Rbac;
        if (rbac == null) return true;

        var tablePermission = rbac.GetTablePermission(tableName);
        if (tablePermission == null) return true;

        var roleAccess = tablePermission.GetRoleAccess(roleName);
        if (roleAccess == null)
        {
            // Check wildcard role
            roleAccess = tablePermission.GetRoleAccess("*");
            if (roleAccess == null)
                return rbac.AllowIfNotDefined;
        }

        return roleAccess.CanEditColumn(columnName);
    }

    public bool CanAccessProc(string procName, string roleName, string httpVerb)
    {
        // Check if proc is excluded
        if (_policy.Policy.IsProcExcluded(procName))
            return false;

        var rbac = _policy.Policy.Rbac;
        if (rbac == null)
            return false;

        // Get proc permissions
        var procPermission = rbac.GetProcPermission(procName);
        if (procPermission == null)
            return rbac.AllowIfNotDefined;

        // Check role access (includes wildcard role evaluation and Denied_VERBS)
        return procPermission.HasProcAccess(roleName, httpVerb);
    }
}
```

### Multi-Role Authorization Service

```csharp
public class MultiRoleAuthorizationService
{
    private readonly PolicyConfiguration _policy;

    public MultiRoleAuthorizationService(PolicyConfiguration policy)
    {
        _policy = policy;
    }

    public bool CanAccessTable(string tableName, IEnumerable<string> roles, string httpVerb)
    {
        // Check if table is excluded
        if (_policy.Policy.IsTableExcluded(tableName))
            return false;

        var rbac = _policy.Policy.Rbac;
        if (rbac == null)
            return false;

        // Get table permissions
        var tablePermission = rbac.GetTablePermission(tableName);
        if (tablePermission == null)
            return rbac.AllowIfNotDefined;

        // Check multi-role access with OR logic
        return tablePermission.HasTableAccessForMultipleRoles(roles, httpVerb);
    }

    public bool CanViewColumn(string tableName, IEnumerable<string> roles, string columnName)
    {
        var rbac = _policy.Policy.Rbac;
        if (rbac == null) return true;

        var tablePermission = rbac.GetTablePermission(tableName);
        if (tablePermission == null) return true;

        // Check multi-role column access with OR logic
        return tablePermission.CanViewColumnForMultipleRoles(roles, columnName);
    }

    public bool CanEditColumn(string tableName, IEnumerable<string> roles, string columnName)
    {
        var rbac = _policy.Policy.Rbac;
        if (rbac == null) return true;

        var tablePermission = rbac.GetTablePermission(tableName);
        if (tablePermission == null) return true;

        // Check multi-role column access with OR logic
        return tablePermission.CanEditColumnForMultipleRoles(roles, columnName);
    }

    public bool CanAccessProc(string procName, IEnumerable<string> roles, string httpVerb)
    {
        // Check if proc is excluded
        if (_policy.Policy.IsProcExcluded(procName))
            return false;

        var rbac = _policy.Policy.Rbac;
        if (rbac == null)
            return false;

        // Get proc permissions
        var procPermission = rbac.GetProcPermission(procName);
        if (procPermission == null)
            return rbac.AllowIfNotDefined;

        // Check multi-role access with OR logic
        return procPermission.HasProcAccessForMultipleRoles(roles, httpVerb);
    }

    public List<string> GetViewableColumns(string tableName, IEnumerable<string> roles)
    {
        var rbac = _policy.Policy.Rbac;
        if (rbac == null) return new List<string>();

        var tablePermission = rbac.GetTablePermission(tableName);
        if (tablePermission == null) return new List<string>();

        // Get union of all viewable columns from all roles
        var viewableColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deniedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var roleName in roles)
        {
            var roleAccess = tablePermission.GetRoleAccess(roleName);
            if (roleAccess?.Columns != null)
            {
                // Collect denied columns (highest priority)
                foreach (var col in roleAccess.Columns.DenyView)
                {
                    deniedColumns.Add(col);
                }

                // Collect allowed columns
                if (roleAccess.Columns.AllowView.Count == 0 ||
                    roleAccess.Columns.AllowView.Contains("*"))
                {
                    // This role allows all columns - would need schema info
                    // For now, just track what's explicitly allowed
                }
                else
                {
                    foreach (var col in roleAccess.Columns.AllowView)
                    {
                        viewableColumns.Add(col);
                    }
                }
            }
        }

        // Remove denied columns
        return viewableColumns.Except(deniedColumns).ToList();
    }
}
```

## Error Handling

The parser performs validation and throws exceptions for invalid configurations:

```csharp
try
{
    var policy = parser.Parse(json);
}
catch (ArgumentException ex)
{
    // Empty or null JSON
    Console.WriteLine($"Invalid input: {ex.Message}");
}
catch (InvalidOperationException ex)
{
    // Invalid JSON format or validation errors
    Console.WriteLine($"Policy validation failed: {ex.Message}");
}
catch (FileNotFoundException ex)
{
    // File not found (when using ParseFromFileAsync)
    Console.WriteLine($"File not found: {ex.Message}");
}
```

## Validation Rules

The parser validates:
- Version is not empty
- Policy section exists
- Table names are not empty in RBAC configuration
- Procedure names are not empty in RBAC configuration
- Role names are not empty
- HTTP verbs are valid (GET, POST, PUT, DELETE, PATCH, `*`)
- Both `Allowed_VERBS` and `Denied_VERBS` are validated

## Integration with Dependency Injection

```csharp
// In Program.cs or Startup.cs
builder.Services.AddSingleton<PolicyParser>();
builder.Services.AddSingleton(sp =>
{
    var parser = sp.GetRequiredService<PolicyParser>();
    var policyPath = builder.Configuration["PolicyFilePath"] ?? "policy.json";
    return parser.ParseFromFileAsync(policyPath).GetAwaiter().GetResult();
});

// Register single-role service
builder.Services.AddScoped<PolicyAuthorizationService>();

// Register multi-role service
builder.Services.AddScoped<MultiRoleAuthorizationService>();
```

## Best Practices

1. **Cache the parsed policy** - Parse once at startup, not on every request
2. **Use extension methods** - They provide cleaner, more readable code
3. **Handle deny lists carefully** - Deny always takes precedence over allow
4. **Use wildcard roles wisely** - Wildcard denies affect ALL roles including admins
5. **Test multi-role scenarios** - Users often have multiple roles in real applications
6. **Default to secure** - Set `Allow_If_Not_Defined` to `false` for production
7. **Validate early** - Parse and validate policy at application startup
8. **Use strongly-typed access** - Avoid raw JSON manipulation
9. **Log access decisions** - Include role information for audit and debugging
10. **Version control policies** - Track changes to permission rules over time

## Performance Considerations

- All permission checks are **O(1)** using ConcurrentDictionary
- Wildcard role evaluation adds minimal overhead (one additional lookup)
- Multi-role evaluation scales linearly with the number of roles
- Policy is parsed once at startup and cached in memory
- All cached structures are thread-safe using ConcurrentDictionary
- No locking is required for read operations

## Testing Recommendations

### Unit Test Coverage
1. **Single role scenarios**
   - Test Allowed_VERBS
   - Test Denied_VERBS precedence
   - Test column permissions (view/edit)
   - Test wildcards (roles, verbs, columns)

2. **Multi-role scenarios**
   - Test OR logic (union of permissions)
   - Test DENY precedence across roles
   - Test wildcard role combined with specific roles
   - Test overlapping permissions

3. **Edge cases**
   - Empty role lists
   - Unknown/undefined roles
   - Missing permissions
   - Conflicting rules

### Example Test

```csharp
[Fact]
public void MultiRole_WithDeny_ShouldDenyAccess()
{
    // Arrange
    var policy = CreateTestPolicy();
    var service = new MultiRoleAuthorizationService(policy);
    var roles = new[] { "Admin", "Auditor" };

    // Admin allows DELETE, but Auditor denies it

    // Act
    bool canDelete = service.CanAccessTable("Accounts", roles, "DELETE");

    // Assert
    Assert.False(canDelete);  // DENY wins
}
