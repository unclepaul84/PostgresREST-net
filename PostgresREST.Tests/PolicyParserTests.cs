using PostgresREST.Contracts.Policy;

namespace PostgresREST.Tests;

public sealed class PolicyParserTests
{
    private readonly PolicyParser _parser = new();
    private const string FullPolicy = """
        {
          "Version":"1.0",
          "Policy":{
            "Excluded_Tables":["Hidden"],"Excluded_Procs":["HiddenRoutine"],
            "Multitenancy":{"Tenant_Id_Column_or_Parameter":"tenant_id"},
            "RBAC":{
              "Allow_If_Not_Defined":true,
              "Tables":[{"Name":"Items","RoleActions":[
                {"Name":"Reader","Allowed_VERBS":["GET"],"Denied_VERBS":["DELETE"],
                 "Columns":{"Allow_View":["name"],"Allow_Edit":["note"],"Deny_View":["secret"],"Deny_Edit":["id"]}}
              ]}],
              "Procs":[{"Name":"Calculate","RoleActions":[{"Name":"Reader","Allowed_VERBS":["POST"]}]}]
            }
          }
        }
        """;

    [Fact]
    public void ParseAndSerializePreserveExclusionsMultitenancyAndPermissions()
    {
        var parsed = _parser.Parse(FullPolicy);
        var roundTrip = _parser.Parse(_parser.Serialize(parsed));
        Assert.True(roundTrip.Policy.IsTableExcluded("HIDDEN"));
        Assert.False(roundTrip.Policy.IsTableExcluded("Items"));
        Assert.True(roundTrip.Policy.IsProcExcluded("hiddenroutine"));
        Assert.False(roundTrip.Policy.IsProcExcluded("Calculate"));
        Assert.Equal("tenant_id", roundTrip.Policy.Multitenancy!.TenantIdColumnOrParameter);
        Assert.True(roundTrip.Policy.Rbac!.AllowIfNotDefined);
        var table = roundTrip.Policy.Rbac.GetTablePermission("ITEMS")!;
        Assert.True(table.HasTableAccess("reader", "get"));
        Assert.False(table.HasTableAccess("reader", "DELETE"));
        var role = table.GetRoleAccess("READER")!;
        Assert.True(role.CanViewColumn("NAME"));
        Assert.False(role.CanViewColumn("secret"));
        Assert.True(role.CanEditColumn("NOTE"));
        Assert.False(role.CanEditColumn("ID"));
        Assert.True(roundTrip.Policy.Rbac.GetProcPermission("calculate")!.HasProcAccess("reader", "post"));
        Assert.Null(roundTrip.Policy.Rbac.GetTablePermission("missing"));
        Assert.Null(roundTrip.Policy.Rbac.GetProcPermission("missing"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void EmptyJsonIsRejected(string json) =>
        Assert.Throws<ArgumentException>(() => _parser.Parse(json));

    [Theory]
    [InlineData("{ invalid json }")]
    [InlineData("""{"Policy":{"RBAC":{"Tables":[{"Name":"","RoleActions":[]}]}}}""")]
    [InlineData("""{"Policy":{"RBAC":{"Tables":[{"Name":"items","RoleActions":[{"Name":"","Allowed_VERBS":["GET"]}]}]}}}""")]
    [InlineData("""{"Policy":{"RBAC":{"Tables":[{"Name":"items","RoleActions":[{"Name":"reader","Allowed_VERBS":["INVALID"]}]}]}}}""")]
    [InlineData("""{"Policy":{"RBAC":{"Procs":[{"Name":"fn","RoleActions":[{"Name":"reader","Denied_VERBS":["INVALID"]}]}]}}}""")]
    public void InvalidJsonOrPermissionConfigurationIsRejected(string json) =>
        Assert.Throws<InvalidOperationException>(() => _parser.Parse(json));

    [Fact]
    public async Task SavingAndLoadingPolicyPreservesBehaviorAndMissingFilesFail()
    {
        var file = Path.GetRelativePath(Environment.CurrentDirectory,
            Path.Combine(AppContext.BaseDirectory, "policy-" + Guid.NewGuid().ToString("N") + ".json"));
        try
        {
            await _parser.SaveToFileAsync(_parser.Parse(FullPolicy), file);
            var loaded = await _parser.ParseFromFileAsync(file);
            Assert.True(loaded.Policy.IsTableExcluded("Hidden"));
            Assert.True(loaded.Policy.Rbac!.GetTablePermission("Items")!.HasTableAccess("Reader", "GET"));
        }
        finally
        {
            File.Delete(file);
        }
        await Assert.ThrowsAsync<FileNotFoundException>(() => _parser.ParseFromFileAsync(file));
    }

    [Theory]
    [InlineData("Reader", "GET", true)]
    [InlineData("Reader", "DELETE", false)]
    [InlineData("Writer", "POST", true)]
    [InlineData("Unknown", "GET", true)]
    [InlineData("Unknown", "PUT", false)]
    public void SpecificAndWildcardRolesAndDeniedVerbsCompose(string role, string verb, bool expected)
    {
        var table = new TablePermission
        {
            Name = "items",
            RoleActions =
            [
                new RoleTableAccess { Name = "*", AllowedVerbs = ["GET"], DeniedVerbs = ["DELETE"] },
                new RoleTableAccess { Name = "Reader", AllowedVerbs = ["GET", "DELETE"] },
                new RoleTableAccess { Name = "Writer", AllowedVerbs = ["*"] }
            ]
        };
        var procedure = new ProcPermission
        {
            Name = "calculate",
            RoleActions = table.RoleActions.Select(access => new RoleProcAccess
            {
                Name = access.Name, AllowedVerbs = access.AllowedVerbs, DeniedVerbs = access.DeniedVerbs
            }).ToList()
        };
        Assert.Equal(expected, table.HasTableAccess(role, verb));
        Assert.Equal(expected, procedure.HasProcAccess(role, verb));
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public void WildcardDeniedVerbDeniesEveryVerbEvenWhenSpecificallyAllowed(string verb)
    {
        var table = new TablePermission
        {
            Name = "items",
            RoleActions = [new RoleTableAccess { Name = "reader", AllowedVerbs = ["*"], DeniedVerbs = ["*"] }]
        };
        var proc = new ProcPermission
        {
            Name = "fn",
            RoleActions = [new RoleProcAccess { Name = "reader", AllowedVerbs = ["*"], DeniedVerbs = ["*"] }]
        };
        Assert.False(table.HasTableAccess("reader", verb));
        Assert.False(proc.HasProcAccess("reader", verb));
    }

    [Theory]
    [InlineData("reader,writer", "GET", true)]
    [InlineData("reader,writer", "PUT", true)]
    [InlineData("reader,blocked", "GET", false)]
    [InlineData("writer,blocked", "PUT", true)]
    [InlineData("unknown", "GET", false)]
    [InlineData("", "GET", false)]
    public void MultipleRolesUnionAllowsButAnyExplicitDenyWins(string roleNames, string verb, bool expected)
    {
        var roles = roleNames.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var table = new TablePermission
        {
            Name = "items",
            RoleActions =
            [
                new RoleTableAccess { Name = "reader", AllowedVerbs = ["GET"] },
                new RoleTableAccess { Name = "writer", AllowedVerbs = ["PUT"] },
                new RoleTableAccess { Name = "blocked", DeniedVerbs = ["GET"] }
            ]
        };
        var proc = new ProcPermission
        {
            Name = "fn",
            RoleActions = table.RoleActions.Select(role => new RoleProcAccess
            {
                Name = role.Name, AllowedVerbs = role.AllowedVerbs, DeniedVerbs = role.DeniedVerbs
            }).ToList()
        };
        Assert.Equal(expected, table.HasTableAccessForMultipleRoles(roles, verb));
        Assert.Equal(expected, proc.HasProcAccessForMultipleRoles(roles, verb));
        Assert.False(table.HasTableAccessForMultipleRoles(null, verb));
    }

    [Fact]
    public void WildcardRoleDenialOverridesAllSpecificRolesForTablesAndRoutines()
    {
        var table = new TablePermission
        {
            Name = "items",
            RoleActions =
            [
                new RoleTableAccess { Name = "*", DeniedVerbs = ["DELETE"] },
                new RoleTableAccess { Name = "admin", AllowedVerbs = ["*"] },
                new RoleTableAccess { Name = "writer", AllowedVerbs = ["DELETE"] }
            ]
        };
        var proc = new ProcPermission
        {
            Name = "fn",
            RoleActions =
            [
                new RoleProcAccess { Name = "*", DeniedVerbs = ["POST"] },
                new RoleProcAccess { Name = "admin", AllowedVerbs = ["POST"] }
            ]
        };
        Assert.False(table.HasTableAccessForMultipleRoles(["admin", "writer"], "DELETE"));
        Assert.False(proc.HasProcAccessForMultipleRoles(["admin", "writer"], "POST"));
    }

    [Fact]
    public void ColumnRestrictionsSupportEmptyWildcardListsAndDenyPrecedence()
    {
        var unrestricted = new RoleTableAccess();
        Assert.True(unrestricted.CanViewColumn("anything"));
        Assert.True(unrestricted.CanEditColumn("anything"));
        var emptyAllows = new RoleTableAccess
        {
            Columns = new ColumnPermissions { DenyView = ["secret"], DenyEdit = ["id"] }
        };
        Assert.True(emptyAllows.CanViewColumn("name"));
        Assert.False(emptyAllows.CanViewColumn("SECRET"));
        Assert.True(emptyAllows.CanEditColumn("name"));
        Assert.False(emptyAllows.CanEditColumn("ID"));
        var wildcards = new RoleTableAccess
        {
            Columns = new ColumnPermissions
            {
                AllowView = ["*"], AllowEdit = ["*"], DenyView = ["secret"], DenyEdit = ["id"]
            }
        };
        Assert.True(wildcards.CanViewColumn("name"));
        Assert.False(wildcards.CanViewColumn("secret"));
        Assert.True(wildcards.CanEditColumn("name"));
        Assert.False(wildcards.CanEditColumn("id"));
        var denyEverything = new RoleTableAccess
        {
            Columns = new ColumnPermissions { AllowView = ["*"], AllowEdit = ["*"], DenyView = ["*"], DenyEdit = ["*"] }
        };
        Assert.False(denyEverything.CanViewColumn("name"));
        Assert.False(denyEverything.CanEditColumn("name"));
    }

    [Theory]
    [InlineData("reader,writer", "name", true, true)]
    [InlineData("reader,writer", "note", true, true)]
    [InlineData("reader,blocked", "name", false, false)]
    [InlineData("unknown", "name", false, false)]
    [InlineData("", "name", false, false)]
    public void MultipleRoleColumnPermissionsUnionExceptExplicitDenies(
        string roleNames, string column, bool view, bool edit)
    {
        var table = new TablePermission
        {
            Name = "items",
            RoleActions =
            [
                new RoleTableAccess
                {
                    Name = "reader", Columns = new ColumnPermissions { AllowView = ["name"], AllowEdit = ["note"] }
                },
                new RoleTableAccess
                {
                    Name = "writer", Columns = new ColumnPermissions { AllowView = ["note"], AllowEdit = ["name"] }
                },
                new RoleTableAccess
                {
                    Name = "blocked", Columns = new ColumnPermissions { DenyView = ["name"], DenyEdit = ["name"] }
                }
            ]
        };
        var roles = roleNames.Split(',', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(view, table.CanViewColumnForMultipleRoles(roles, column));
        Assert.Equal(edit, table.CanEditColumnForMultipleRoles(roles, column));
    }

    [Fact]
    public void WildcardColumnDenialAppliesAcrossMultipleRoles()
    {
        var table = new TablePermission
        {
            Name = "items",
            RoleActions =
            [
                new RoleTableAccess { Name = "admin" },
                new RoleTableAccess { Name = "*", Columns = new ColumnPermissions { DenyView = ["secret"], DenyEdit = ["id"] } }
            ]
        };
        Assert.False(table.CanViewColumnForMultipleRoles(["admin"], "secret"));
        Assert.False(table.CanEditColumnForMultipleRoles(["admin"], "id"));
        Assert.True(table.CanViewColumnForMultipleRoles(["admin"], "name"));
    }

    [Theory]
    [InlineData("RoleActions", """[{"Name":"reader","Allowed_VERBS":["POST"],"Denied_VERBS":["DELETE"]}]""")]
    [InlineData("Roles", """[{"reader":{"Allowed_VERBS":["POST"],"Denied_VERBS":["DELETE"]}}]""")]
    public void NewAndLegacyPermissionFormatsHaveEquivalentBehavior(string property, string roles)
    {
        var json = """
            {"Policy":{"RBAC":{
              "Tables":[{"Name":"items","ROLE_PROPERTY":ROLE_JSON}],
              "Procs":[{"Name":"fn","ROLE_PROPERTY":ROLE_JSON}]
            }}}
            """.Replace("ROLE_PROPERTY", property).Replace("ROLE_JSON", roles);
        var policy = _parser.Parse(json).Policy.Rbac!;
        Assert.True(policy.GetTablePermission("items")!.HasTableAccess("reader", "POST"));
        Assert.False(policy.GetTablePermission("items")!.HasTableAccess("reader", "DELETE"));
        Assert.True(policy.GetProcPermission("fn")!.HasProcAccess("reader", "POST"));
        Assert.False(policy.GetProcPermission("fn")!.HasProcAccess("reader", "DELETE"));
    }

    [Fact]
    public async Task ConcurrentFirstLookupsPreserveExclusionsAndPermissions()
    {
        var policy = _parser.Parse(FullPolicy).Policy;
        var rbac = Assert.IsType<RbacConfiguration>(policy.Rbac);
        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            Assert.True(policy.IsTableExcluded("hidden"));
            Assert.True(policy.IsProcExcluded("HIDDENROUTINE"));
            Assert.True(rbac.GetTablePermission("ITEMS")!.HasTableAccess("Reader", "GET"));
            Assert.False(rbac.GetTablePermission("Items")!.GetRoleAccess("reader")!.CanViewColumn("secret"));
            Assert.True(rbac.GetProcPermission("CALCULATE")!.HasProcAccess("Reader", "POST"));
        })));
    }
}
