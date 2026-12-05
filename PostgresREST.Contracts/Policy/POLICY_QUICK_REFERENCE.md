# Policy Configuration Quick Reference

## JSON Structure

```json
{
  "Version": "1.0",
  "Policy": {
    "Excluded_Tables": ["TableName"],
    "Excluded_Procs": ["ProcName"],
    "Multitenancy": {
      "Tenant_Id_Column_or_Parameter": "tenant_id"
    },
    "RBAC": {
      "Allow_If_Not_Defined": false,
      "Tables": [
        {
          "Name": "TableName",
          "RoleActions": [
            {
              "Name": "RoleName",
              "Allowed_VERBS": ["GET", "POST", "PUT", "DELETE"],
              "Denied_VERBS": ["PATCH"],
              "Columns": {
                "Allow_View": ["col1", "col2"],
                "Allow_Edit": ["col2"],
                "Deny_View": ["col3"],
                "Deny_Edit": ["col1", "col3"]
              }
            },
            {
              "Name": "*",
              "Allowed_VERBS": ["GET"],
              "Denied_VERBS": ["DELETE"],
              "Columns": {
                "Allow_View": ["*"],
                "Deny_View": ["password", "ssn"]
              }
            }
          ]
        }
      ],
      "Procs": [
        {
          "Name": "ProcName",
          "RoleActions": [
            {
              "Name": "RoleName",
              "Allowed_VERBS": ["POST"],
              "Denied_VERBS": []
            }
          ]
        }
      ]
    }
  }
}
```

## C# Class Hierarchy

```
PolicyConfiguration
??? Policy
    ??? ExcludedTables (List<string>)
    ??? ExcludedProcs (List<string>)
    ??? Multitenancy
    ?   ??? TenantIdColumnOrParameter (string)
    ??? Rbac
        ??? AllowIfNotDefined (bool)
        ??? Tables (List<TablePermission>)
        ?   ??? TablePermission
        ?       ??? Name (string)
        ?       ??? RoleActions (List<RoleTableAccess>)
        ?           ??? RoleTableAccess
        ?               ??? Name (string) - Can be "*" for wildcard
        ?               ??? AllowedVerbs (List<string>) - Can include "*"
        ?               ??? DeniedVerbs (List<string>) - Takes precedence
        ?               ??? Columns (ColumnPermissions)
        ?                   ??? AllowView (List<string>) - Can include "*"
        ?                   ??? AllowEdit (List<string>) - Can include "*"
        ?                   ??? DenyView (List<string>) - Can include "*"
        ?                   ??? DenyEdit (List<string>) - Can include "*"
        ??? Procs (List<ProcPermission>)
            ??? ProcPermission
                ??? Name (string)
                ??? RoleActions (List<RoleProcAccess>)
                    ??? RoleProcAccess
                        ??? Name (string) - Can be "*" for wildcard
                        ??? AllowedVerbs (List<string>) - Can include "*"
                        ??? DeniedVerbs (List<string>) - Takes precedence
```

## Common Code Snippets

### Load Policy
```csharp
var parser = new PolicyParser();
var policy = await parser.ParseFromFileAsync("policy.json");
```

### Check Single Role Table Access
```csharp
bool isExcluded = policy.Policy.IsTableExcluded("TableName");
var tablePerms = policy.Policy.Rbac?.GetTablePermission("TableName");
bool hasAccess = tablePerms?.HasTableAccess("RoleName", "GET") ?? false;
```

### Check Multiple Roles Table Access (OR Logic)
```csharp
var tablePerms = policy.Policy.Rbac?.GetTablePermission("TableName");
var userRoles = new[] { "Admin", "User", "ReadOnly" };
bool hasAccess = tablePerms?.HasTableAccessForMultipleRoles(userRoles, "GET") ?? false;
```

### Check Column Permissions (Single Role)
```csharp
var roleAccess = tablePerms?.GetRoleAccess("RoleName");
if (roleAccess != null)
{
    bool canView = roleAccess.CanViewColumn("column_name");
    bool canEdit = roleAccess.CanEditColumn("column_name");
}
```

### Check Column Permissions (Multiple Roles)
```csharp
var userRoles = new[] { "Admin", "User" };
bool canView = tablePerms?.CanViewColumnForMultipleRoles(userRoles, "column_name") ?? false;
bool canEdit = tablePerms?.CanEditColumnForMultipleRoles(userRoles, "column_name") ?? false;
```

### Check Proc Access
```csharp
bool isExcluded = policy.Policy.IsProcExcluded("ProcName");
var procPerms = policy.Policy.Rbac?.GetProcPermission("ProcName");

// Single role
bool hasAccess = procPerms?.HasProcAccess("RoleName", "POST") ?? false;

// Multiple roles
var userRoles = new[] { "Admin", "User" };
bool hasAccessMulti = procPerms?.HasProcAccessForMultipleRoles(userRoles, "POST") ?? false;
```

## Valid HTTP Verbs
- `GET` - Read operations
- `POST` - Create operations
- `PUT` - Update operations
- `DELETE` - Delete operations
- `PATCH` - Partial update operations
- `*` - **Wildcard** (matches all verbs)

## Wildcard Support

### Wildcard Roles (`*`)
- **Purpose**: Define rules that apply to ALL roles
- **Behavior**: Always evaluated alongside specific role rules
- **Use Case**: Set baseline permissions or global restrictions

```json
{
  "Name": "*",
  "Allowed_VERBS": ["GET"],
  "Denied_VERBS": ["DELETE"]
}
```

### Wildcard Verbs (`*`)
- **Purpose**: Match all HTTP verbs at once
- **Behavior**: Expands to all valid verbs (GET, POST, PUT, DELETE, PATCH)
- **Use Case**: Grant or deny all operations

```json
{
  "Name": "Admin",
  "Allowed_VERBS": ["*"],
  "Denied_VERBS": []
}
```

### Wildcard Columns (`*`)
- **Purpose**: Match all columns in a table
- **Behavior**: Applies permission to every column
- **Use Case**: Grant broad access or global restrictions

```json
"Columns": {
  "Allow_View": ["*"],
  "Deny_View": ["password", "ssn"]
}
```

## Permission Precedence Rules

### DENY Always Takes Precedence
**Rule**: If ANY role denies an action, access is DENIED regardless of other allows

```
Deny > Allow
```

### HTTP Verb Access
1. ? **Denied_VERBS** (highest priority - blocks even if in Allowed_VERBS)
2. ? **Allowed_VERBS** (grants access if verb is listed)
3. ? **Default Deny** (if not in either list)

### Column Viewing
1. ? **Deny_View** (highest priority - always blocks)
2. ? **Allow_View** (if list is non-empty, only these columns allowed)
3. ? **Default Allow** (if Allow_View is empty and column not in Deny_View)

### Column Editing
1. ? **Deny_Edit** (highest priority - always blocks)
2. ? **Allow_Edit** (if list is non-empty, only these columns allowed)
3. ? **Default Allow** (if Allow_Edit is empty and column not in Deny_Edit)

## Multi-Role Permission Evaluation (OR Logic)

### Concept
When a user has multiple roles, their permissions are the **UNION** of all role permissions:
- If **ANY** role allows an action ? **ALLOW** (unless denied)
- If **ANY** role denies an action ? **DENY**

### Example
```
User has roles: ["Admin", "User"]
- Admin: Allowed_VERBS = ["GET", "POST"]
- User: Allowed_VERBS = ["GET", "PUT"]

Result: User can perform GET, POST, and PUT (union)
```

### With DENY Precedence
```
User has roles: ["Admin", "User"]
- Admin: Allowed_VERBS = ["GET", "POST", "DELETE"]
- User: Allowed_VERBS = ["GET", "POST"], Denied_VERBS = ["DELETE"]

Result: User can GET and POST, but CANNOT DELETE (deny wins)
```

## Extension Methods Cheat Sheet

### Single Role Methods
| Method | Purpose | Returns |
|--------|---------|---------|
| `IsTableExcluded(tableName)` | Check if table is excluded | bool |
| `IsProcExcluded(procName)` | Check if proc is excluded | bool |
| `GetTablePermission(tableName)` | Get table permissions | TablePermission? |
| `GetProcPermission(procName)` | Get proc permissions | ProcPermission? |
| `HasTableAccess(role, verb)` | Check role+verb access | bool |
| `HasProcAccess(role, verb)` | Check role+verb access | bool |
| `CanViewColumn(columnName)` | Check column view permission | bool |
| `CanEditColumn(columnName)` | Check column edit permission | bool |
| `GetRoleAccess(roleName)` | Get role access details | RoleTableAccess? |

### Multi-Role Methods (OR Logic)
| Method | Purpose | Returns |
|--------|---------|---------|
| `HasTableAccessForMultipleRoles(roles, verb)` | Check if ANY role allows verb | bool |
| `HasProcAccessForMultipleRoles(roles, verb)` | Check if ANY role allows verb | bool |
| `CanViewColumnForMultipleRoles(roles, column)` | Check if ANY role allows view | bool |
| `CanEditColumnForMultipleRoles(roles, column)` | Check if ANY role allows edit | bool |

## Example: Complete Authorization Check

### Single Role Authorization
```csharp
public class AuthService
{
    private readonly PolicyConfiguration _policy;

    public bool Authorize(string resource, string type, string role, string verb, string? column = null)
    {
        var rbac = _policy.Policy.Rbac;
        if (rbac == null) return false;

        if (type == "table")
        {
            // Check exclusion
            if (_policy.Policy.IsTableExcluded(resource))
                return false;

            // Get permissions
            var perms = rbac.GetTablePermission(resource);
            if (perms == null)
                return rbac.AllowIfNotDefined;

            // Check verb access (includes wildcard role evaluation)
            if (!perms.HasTableAccess(role, verb))
                return false;

            // Check column access if specified
            if (column != null)
            {
                var access = perms.GetRoleAccess(role);
                if (access == null)
                    return false;

                return verb == "GET"
                    ? access.CanViewColumn(column)
                    : access.CanEditColumn(column);
            }

            return true;
        }
        else if (type == "proc")
        {
            // Check exclusion
            if (_policy.Policy.IsProcExcluded(resource))
                return false;

            // Get permissions
            var perms = rbac.GetProcPermission(resource);
            if (perms == null)
                return rbac.AllowIfNotDefined;

            // Check verb access (includes wildcard role evaluation)
            return perms.HasProcAccess(role, verb);
        }

        return false;
    }
}
```

### Multi-Role Authorization
```csharp
public class MultiRoleAuthService
{
    private readonly PolicyConfiguration _policy;

    public bool AuthorizeMultiRole(string resource, string type, IEnumerable<string> roles,
                                   string verb, string? column = null)
    {
        var rbac = _policy.Policy.Rbac;
        if (rbac == null) return false;

        if (type == "table")
        {
            if (_policy.Policy.IsTableExcluded(resource))
                return false;

            var perms = rbac.GetTablePermission(resource);
            if (perms == null)
                return rbac.AllowIfNotDefined;

            // Check verb access for all roles (OR logic)
            if (!perms.HasTableAccessForMultipleRoles(roles, verb))
                return false;

            // Check column access if specified
            if (column != null)
            {
                return verb == "GET"
                    ? perms.CanViewColumnForMultipleRoles(roles, column)
                    : perms.CanEditColumnForMultipleRoles(roles, column);
            }

            return true;
        }
        else if (type == "proc")
        {
            if (_policy.Policy.IsProcExcluded(resource))
                return false;

            var perms = rbac.GetProcPermission(resource);
            if (perms == null)
                return rbac.AllowIfNotDefined;

            // Check verb access for all roles (OR logic)
            return perms.HasProcAccessForMultipleRoles(roles, verb);
        }

        return false;
    }
}

// Usage
var authService = new MultiRoleAuthService(policy);
var userRoles = new[] { "Admin", "User", "ReadOnly" };

// Check table GET access
bool canGetTable = authService.AuthorizeMultiRole("Accounts", "table", userRoles, "GET");

// Check specific column view
bool canViewColumn = authService.AuthorizeMultiRole("Accounts", "table", userRoles, "GET", "balance");

// Check column edit
bool canEditColumn = authService.AuthorizeMultiRole("Accounts", "table", userRoles, "PUT", "balance");

// Check proc access
bool canCallProc = authService.AuthorizeMultiRole("CreateAccount", "proc", userRoles, "POST");
```

## Real-World Scenarios

### Scenario 1: Wildcard Baseline + Role-Specific Overrides
```json
{
  "Name": "Accounts",
  "RoleActions": [
    {
      "Name": "*",
      "Allowed_VERBS": ["GET"],
      "Denied_VERBS": ["DELETE"],
      "Columns": {
        "Allow_View": ["*"],
        "Deny_View": ["password", "ssn", "salary"]
      }
    },
    {
      "Name": "Admin",
      "Allowed_VERBS": ["*"],
      "Denied_VERBS": [],
      "Columns": {
        "Allow_View": ["*"],
        "Deny_View": []
      }
    }
  ]
}
```
**Result**:
- All roles can GET but not DELETE (wildcard deny)
- Admin can see all columns including password/ssn
- Admin still cannot DELETE (wildcard deny applies to everyone)

### Scenario 2: Multiple Roles with Overlapping Permissions
```json
{
  "Name": "Orders",
  "RoleActions": [
    {
      "Name": "Sales",
      "Allowed_VERBS": ["GET", "POST"],
      "Columns": {
        "Allow_View": ["order_id", "customer", "amount"],
        "Allow_Edit": ["customer", "amount"]
      }
    },
    {
      "Name": "Accounting",
      "Allowed_VERBS": ["GET", "PUT"],
      "Columns": {
        "Allow_View": ["order_id", "amount", "payment_status"],
        "Allow_Edit": ["payment_status"]
      }
    }
  ]
}
```
**Result for user with both roles**:
- Can perform: GET, POST, PUT (union)
- Can view: order_id, customer, amount, payment_status (union)
- Can edit: customer, amount, payment_status (union)

### Scenario 3: DENY Overrides in Multi-Role
```json
{
  "Name": "SensitiveData",
  "RoleActions": [
    {
      "Name": "DataAnalyst",
      "Allowed_VERBS": ["GET", "POST"],
      "Columns": {
        "Allow_View": ["*"]
      }
    },
    {
      "Name": "Auditor",
      "Allowed_VERBS": ["GET"],
      "Denied_VERBS": ["POST", "PUT", "DELETE"],
      "Columns": {
        "Allow_View": ["*"],
        "Deny_View": ["financial_details"]
      }
    }
  ]
}
```
**Result for user with both roles**:
- Cannot POST (Auditor denies it, despite DataAnalyst allowing)
- Can view all columns EXCEPT financial_details (Auditor deny wins)

## Testing Tips

1. **Test exclusions first** - Ensure excluded resources are properly blocked
2. **Test deny precedence** - Verify deny rules override allow rules
3. **Test wildcards** - Verify `*` works for roles, verbs, and columns
4. **Test multi-role scenarios** - Verify OR logic (union of permissions)
5. **Test deny in multi-role** - Verify ANY deny blocks access
6. **Test case insensitivity** - Resource names and verbs should be case-insensitive
7. **Test default behavior** - Verify `Allow_If_Not_Defined` works correctly
8. **Test empty allow lists** - Empty allow lists should permit all (except denied)

## Common Pitfalls

? **Don't** assume empty lists mean deny<br>
? **Do** remember empty allow lists mean "allow all except denied"

? **Don't** forget wildcard roles are ALWAYS evaluated<br>
? **Do** ensure wildcard denies don't block legitimate admin access

? **Don't** assume specific role overrides wildcard<br>
? **Do** remember DENY from ANY source (including wildcard) wins

? **Don't** forget to check exclusion lists first<br>
? **Do** always check `Excluded_Tables` and `Excluded_Procs` before RBAC

? **Don't** rely on undefined behavior<br>
? **Do** set `Allow_If_Not_Defined` to `false` for security

? **Don't** think multi-role is AND logic<br>
? **Do** remember multi-role uses OR logic (union of permissions)

## Security Best Practices

1. **Default Deny**: Set `Allow_If_Not_Defined: false`
2. **Explicit Permissions**: Define permissions for all sensitive resources
3. **Least Privilege**: Grant minimum necessary permissions
4. **Wildcard Caution**: Be careful with wildcard denies - they affect ALL roles
5. **Multi-Role Testing**: Test all role combinations your users might have
6. **Audit Logging**: Log all authorization decisions with role details
7. **Regular Review**: Periodically review policies for role conflicts
8. **Validation**: Validate policy at startup to catch errors early
9. **Version Control**: Keep policy files in version control
10. **Separation**: Use different policies for dev/staging/production

## Performance Notes

- All permission checks are **O(1)** using cached hash lookups
- Wildcard role checks add minimal overhead (one additional lookup)
- Multi-role evaluation scales linearly with number of roles
- Policy is parsed once at startup and cached
- Thread-safe for concurrent read access
