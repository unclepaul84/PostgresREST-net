# Policy Parser Requirements

## Functional Requirements

### 1. Core Parsing Capabilities

#### FR-1.1: JSON Deserialization
- **Requirement**: Parse policy from JSON string
- **Input**: Valid JSON string conforming to policy schema
- **Output**: Strongly-typed `PolicyConfiguration` object
- **Error Handling**: Throw `InvalidOperationException` for invalid JSON format

#### FR-1.2: File-Based Parsing
- **Requirement**: Parse policy from file asynchronously
- **Input**: File path to policy JSON file
- **Output**: `PolicyConfiguration` object
- **Error Handling**: Throw `FileNotFoundException` if file does not exist

#### FR-1.3: JSON Serialization
- **Requirement**: Serialize policy configuration to JSON string
- **Input**: `PolicyConfiguration` object
- **Output**: JSON string with proper indentation
- **Format**: Pretty-printed JSON with indentation

#### FR-1.4: File-Based Serialization
- **Requirement**: Save policy configuration to file asynchronously
- **Input**: `PolicyConfiguration` object and file path
- **Output**: JSON file written to disk

### 2. Data Model Requirements

#### FR-2.1: Policy Structure
- **Root Object**: `PolicyConfiguration` containing:
  - `Version` (string, required): Policy schema version
  - `Policy` (Policy object, required): Main policy definition

#### FR-2.2: Policy Components
- **Excluded Tables**: List of table names excluded from API exposure
- **Excluded Procedures**: List of stored procedure names excluded from API
- **Multitenancy Configuration**: Optional tenant isolation settings
- **RBAC Configuration**: Role-based access control rules

#### FR-2.3: Multitenancy Settings
- **Tenant ID Column/Parameter**: Name of the column or parameter used for tenant isolation
- **Optional**: Can be null if multitenancy is not required

#### FR-2.4: RBAC Configuration
- **Allow If Not Defined** (boolean): Default behavior when no RBAC rule exists
  - `true`: Allow access if no rule is defined
  - `false`: Deny access if no rule is defined (recommended for production)
- **Tables**: List of table-level permissions
- **Procedures**: List of stored procedure-level permissions

#### FR-2.5: Table Permissions
- **Name** (string, required): Table name
- **RoleActions** (list): New format for role-based access
- **Roles** (list, deprecated): Legacy format for backward compatibility
- Each role contains:
  - **Allowed_VERBS**: List of permitted HTTP verbs
  - **Denied_VERBS**: List of explicitly denied HTTP verbs (takes precedence)
  - **Columns**: Optional column-level permissions

#### FR-2.6: Procedure Permissions
- **Name** (string, required): Stored procedure name
- **Roles** (dictionary): Role-specific permissions
- Each role contains:
  - **Allowed_VERBS**: List of permitted HTTP verbs
  - **Denied_VERBS**: List of explicitly denied HTTP verbs

#### FR-2.7: Column-Level Permissions
- **Allow_View**: List of columns the role can view
  - Empty list = all columns allowed (except denied)
  - Non-empty list = only specified columns allowed
- **Allow_Edit**: List of columns the role can edit
  - Empty list = all columns allowed (except denied)
  - Non-empty list = only specified columns allowed
- **Deny_View**: List of columns the role cannot view (takes precedence)
- **Deny_Edit**: List of columns the role cannot edit (takes precedence)

### 3. Validation Requirements

#### FR-3.1: Schema Validation
- **Version**: Must not be empty or whitespace
- **Policy**: Must exist (not null)

#### FR-3.2: Table Permission Validation
- **Table Name**: Must not be empty or whitespace
- **Action Name**: Must not be empty (in RoleActions format)
- **Role Name**: Must not be empty

#### FR-3.3: Procedure Permission Validation
- **Procedure Name**: Must not be empty or whitespace
- **Role Name**: Must not be empty

#### FR-3.4: HTTP Verb Validation
- **Valid Verbs**: GET, POST, PUT, DELETE, PATCH, * (wildcard)
- **Case Insensitive**: Verb matching is case-insensitive
- **Error**: Throw `InvalidOperationException` for invalid verbs

### 4. Query and Access Control Requirements

#### FR-4.1: Table Exclusion Check
- **Requirement**: Determine if a table is excluded from API
- **Method**: `IsTableExcluded(string tableName)`
- **Return**: Boolean indicating exclusion status
- **Case Sensitivity**: Case-insensitive comparison

#### FR-4.2: Procedure Exclusion Check
- **Requirement**: Determine if a procedure is excluded from API
- **Method**: `IsProcExcluded(string procName)`
- **Return**: Boolean indicating exclusion status
- **Case Sensitivity**: Case-insensitive comparison

#### FR-4.3: Table Permission Lookup
- **Requirement**: Retrieve permissions for a specific table
- **Method**: `GetTablePermission(string tableName)`
- **Return**: `TablePermission` object or null if not found
- **Case Sensitivity**: Case-insensitive comparison

#### FR-4.4: Procedure Permission Lookup
- **Requirement**: Retrieve permissions for a specific procedure
- **Method**: `GetProcPermission(string procName)`
- **Return**: `ProcPermission` object or null if not found
- **Case Sensitivity**: Case-insensitive comparison

#### FR-4.5: Role Access Check (Tables)
- **Requirement**: Verify if a role has access to a table with specific HTTP verb
- **Method**: `HasTableAccess(string roleName, string verb)`
- **Return**: Boolean indicating access permission
- **Case Sensitivity**: Case-insensitive comparison

#### FR-4.6: Role Access Check (Procedures)
- **Requirement**: Verify if a role has access to a procedure with specific HTTP verb
- **Method**: `HasProcAccess(string roleName, string verb)`
- **Return**: Boolean indicating access permission
- **Case Sensitivity**: Case-insensitive comparison

#### FR-4.7: Column View Permission Check
- **Requirement**: Verify if a role can view a specific column
- **Method**: `CanViewColumn(string columnName)`
- **Return**: Boolean indicating view permission
- **Logic**:
  1. If column in `Deny_View` ? return false
  2. If `Allow_View` is empty ? return true (except denied)
  3. If column in `Allow_View` ? return true
  4. Otherwise ? return false

#### FR-4.8: Column Edit Permission Check
- **Requirement**: Verify if a role can edit a specific column
- **Method**: `CanEditColumn(string columnName)`
- **Return**: Boolean indicating edit permission
- **Logic**:
  1. If column in `Deny_Edit` ? return false
  2. If `Allow_Edit` is empty ? return true (except denied)
  3. If column in `Allow_Edit` ? return true
  4. Otherwise ? return false

#### FR-4.9: Multi-Role Support (OR Logic)
- **Requirement**: Combine permissions from multiple roles using OR logic (union)
- **Behavior**: If user has Role1 (GET) and Role2 (POST), they can perform both GET and POST
- **DENY Precedence**: If ANY role denies an action, access is denied
- **Methods**:
  - `HasTableAccessForMultipleRoles(IEnumerable<string> roleNames, string verb)`
  - `HasProcAccessForMultipleRoles(IEnumerable<string> roleNames, string verb)`
  - `CanViewColumnForMultipleRoles(IEnumerable<string> roleNames, string columnName)`
  - `CanEditColumnForMultipleRoles(IEnumerable<string> roleNames, string columnName)`

#### FR-4.10: Wildcard Role Support
- **Requirement**: Support wildcard (`*`) role name for universal rules
- **Behavior**: Wildcard roles are always evaluated alongside specific roles
- **Precedence**: DENY from wildcard takes precedence over ALLOW from specific role

#### FR-4.11: Wildcard Verb Support
- **Requirement**: Support wildcard (`*`) in verb lists
- **Behavior**: Matches all HTTP verbs (GET, POST, PUT, DELETE, PATCH)
- **Usage**: Can be used in both Allowed_VERBS and Denied_VERBS

#### FR-4.12: Wildcard Column Support
- **Requirement**: Support wildcard (`*`) in column lists
- **Behavior**: Matches all columns in the table
- **Usage**: Can be used in Allow_View, Allow_Edit, Deny_View, Deny_Edit

### 5. Performance Requirements

#### FR-5.1: Caching
- **Requirement**: Cache parsed policy configuration
- **Optimization**: Use ConcurrentDictionary for O(1) lookups
- **Thread Safety**: All cache operations must be thread-safe
- **Scope**: Cache at application level, parse once at startup

#### FR-5.2: Lookup Performance
- **Table/Procedure Lookup**: O(1) time complexity using hash-based lookups
- **Role Access Check**: O(1) time complexity using cached verb sets
- **Column Permission Check**: O(1) time complexity using cached column sets
- **Case Insensitivity**: Use case-insensitive comparers for all lookups

#### FR-5.3: Concurrent Access
- **Requirement**: Support concurrent read access from multiple threads
- **Implementation**: Use `ConcurrentDictionary` for all cached data structures
- **Guarantee**: No race conditions or deadlocks during policy queries

### 6. Error Handling Requirements

#### FR-6.1: Input Validation Errors
- **Empty JSON**: Throw `ArgumentException` with message "JSON content cannot be null or empty"
- **Null Input**: Throw `ArgumentNullException` for null policy objects
- **File Not Found**: Throw `FileNotFoundException` with file path in message

#### FR-6.2: JSON Format Errors
- **Invalid JSON**: Throw `InvalidOperationException` with inner `JsonException`
- **Deserialization Failure**: Throw `InvalidOperationException` with message "Failed to deserialize policy configuration"

#### FR-6.3: Validation Errors
- **Missing Version**: Throw `InvalidOperationException` with message "Policy version is required"
- **Missing Policy**: Throw `InvalidOperationException` with message "Policy section is required"
- **Empty Table Name**: Throw `InvalidOperationException` with table context
- **Empty Procedure Name**: Throw `InvalidOperationException` with procedure context
- **Empty Role Name**: Throw `InvalidOperationException` with context
- **Invalid HTTP Verb**: Throw `InvalidOperationException` listing valid verbs

### 7. Backward Compatibility Requirements

#### FR-7.1: Legacy Role Format
- **Requirement**: Support deprecated `Roles` dictionary format in table permissions
- **Priority**: New `RoleActions` format takes precedence if present
- **Migration**: Recommend migrating to new format but maintain support for old format

#### FR-7.2: Version Compatibility
- **Pattern**: Use semantic versioning (e.g., "1.0")
- **Validation**: Version string must match pattern `\d+\.\d+`

### 8. Integration Requirements

#### FR-8.1: Dependency Injection Support
- **Requirement**: Policy parser and configuration should be injectable
- **Registration**: Support singleton registration for parsed policy
- **Lifetime**: Parser can be singleton, policy configuration should be singleton

#### FR-8.2: Configuration File Location
- **Requirement**: Support configurable policy file path
- **Default**: "policy.json" in application directory
- **Override**: Allow configuration via application settings

#### FR-8.3: Extension Method Pattern
- **Requirement**: Provide fluent extension methods for common operations
- **Target Types**: Extend Policy, RbacConfiguration, TablePermission, ProcPermission, RoleTableAccess
- **Naming**: Use descriptive names (IsTableExcluded, HasTableAccess, CanViewColumn, etc.)

## Non-Functional Requirements

### NFR-1: Security
- **Default Secure**: Recommend `Allow_If_Not_Defined = false` for production
- **Deny Precedence**: DENY always takes precedence over ALLOW
- **Audit Support**: Enable logging of access decisions for security auditing

### NFR-2: Maintainability
- **Strongly Typed**: Use C# classes instead of raw JSON manipulation
- **XML Documentation**: All public APIs must have XML documentation comments
- **Extension Methods**: Provide helper methods for common queries

### NFR-3: Usability
- **Clear Error Messages**: All validation errors must include context
- **Code Examples**: Provide comprehensive usage examples
- **IntelliSense Support**: XML comments should provide helpful IntelliSense

### NFR-4: Reliability
- **Validation**: Validate policy at startup, fail fast for invalid configurations
- **Thread Safety**: All operations must be thread-safe
- **Immutability**: Parsed policy should be treated as immutable after loading

### NFR-5: Performance
- **Startup Time**: Policy parsing should complete quickly (< 100ms for typical policies)
- **Memory Efficiency**: Use efficient data structures (ConcurrentDictionary, HashSet)
- **Query Performance**: All permission checks should be O(1) time complexity

## Best Practices

### BP-1: Policy Management
1. Cache the parsed policy (parse once at startup)
2. Use extension methods for cleaner, more readable code
3. Handle deny lists carefully (deny always takes precedence)
4. Default to secure (`Allow_If_Not_Defined: false`)
5. Validate policy early (at application startup)
6. Use strongly-typed access (avoid raw JSON)
7. Log access decisions for audit and debugging

### BP-2: Testing
1. Test all permission combinations
2. Test wildcard scenarios (roles, verbs, columns)
3. Test DENY precedence over ALLOW
4. Test multi-role scenarios (OR logic)
5. Test edge cases (empty lists, null values, unknown roles)
6. Test concurrent access for thread safety
7. Test performance with realistic policy sizes

### BP-3: Production Deployment
1. Set `Allow_If_Not_Defined: false` for security
2. Use explicit permissions (avoid relying on defaults)
3. Version control policy files
4. Use separate policies for dev/staging/production
5. Monitor and log authorization decisions
6. Regular security reviews of policy rules
7. Test policy changes in non-production first

## Acceptance Criteria

### AC-1: Functional Completeness
- [ ] Can parse valid policy JSON to strongly-typed objects
- [ ] Can serialize policy objects to valid JSON
- [ ] Can validate policy configuration and report errors
- [ ] Can check table/procedure exclusions
- [ ] Can lookup permissions for tables and procedures
- [ ] Can verify role access with HTTP verbs
- [ ] Can check column-level view/edit permissions
- [ ] Supports multi-role permission evaluation (OR logic)
- [ ] Supports wildcard roles, verbs, and columns
- [ ] DENY precedence works correctly in all scenarios

### AC-2: Error Handling
- [ ] Throws appropriate exceptions for invalid input
- [ ] Provides clear error messages with context
- [ ] Validates all required fields
- [ ] Validates HTTP verb values
- [ ] Handles missing files gracefully

### AC-3: Performance
- [ ] All permission checks are O(1) time complexity
- [ ] Supports concurrent access without performance degradation
- [ ] Policy parsing completes in < 100ms for typical policies
- [ ] Memory usage is reasonable for large policies

### AC-4: Integration
- [ ] Works with dependency injection containers
- [ ] Supports configuration-based file paths
- [ ] Provides extension methods for common operations
- [ ] Has XML documentation for IntelliSense support

### AC-5: Testing
- [ ] Unit tests cover all permission evaluation logic
- [ ] Tests cover wildcard scenarios
- [ ] Tests cover multi-role scenarios
- [ ] Tests verify DENY precedence
- [ ] Tests verify thread safety
- [ ] Performance tests validate O(1) lookups
