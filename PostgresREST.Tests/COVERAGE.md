# PostgreSQL integration coverage

## Running and isolation

From the repository root:

```sh
dotnet test PostgresREST.Tests/PostgresREST.Tests.csproj
```

The independent .NET 10 xUnit project references only PostgresREST and its contracts.
It uses Npgsql 10 and Testcontainers.PostgreSql with the pinned
`postgres:17.6-alpine` image. Docker and the .NET 10 runtime are required.
There are no skip attributes, external database fallbacks, conditional assertions,
project-specific references, mock databases, or permission-error fallbacks.

One container is shared by the collection; every integration case gets a new
database, full SQL fixture, and real WebApplication/TestServer host. Disposal
stops the host and drops the database. Read/write isolation therefore does not
depend on test ordering or manually resetting rows. Assertions use seeded,
nonempty data and verify database persistence or absence of unauthorized writes.
Policy/comment tests intentionally need no database because they exercise the
preserved standalone contracts.

The full suite requires an available Docker daemon and a .NET 10 runtime.

## Source inventory and migration mapping

Inventory was read from the legacy test source, the source `policy.json`, and the preserved policy,
metadata, and access-validator contracts. Mapping below groups duplicate
tenant/account/resource-group cases by actual reusable service behavior rather
than copying project-specific schemas or authentication fixtures.

### Legacy REST tests

| Source cases | Destination behavior |
| --- | --- |
| `GetAccounts_ShouldReturnSuccess`, `GetTenants_ShouldReturnSuccess` | `CrudTests` / `SchemaAndOpenApiTests`: real seeded row arrays and routable table discovery. |
| `GetAccounts_WithLimit`, `WithOffset`, `WithOrderBy`, `WithDescendingOrder`, `WithTotalCountHeader` | `QueryTests`: exact ordering, pagination, pre-pagination matching count, offset beyond results, default/max 1000, zero limit. |
| `GetAccounts_WithFilter`, `WithLikeFilter`, `WithDateTimeFilter` | `QueryTests` / `TypeTests`: every JSON operator, direct typed filters, combined AND filters, timestamp filters, empty matches. |
| `PostTenant`, `PostAccount`, `PostResourceGroup`, `PostWithCompositeKey` | `CrudTests`: inserted object, identity/explicit/UUID/composite keys, string virtual IDs, defaults and persistence. |
| Invalid POST data and database errors | `CrudTests`: malformed bodies, unknown/case-mismatched fields, conversion errors, missing/null required values, duplicate keys and generated fields return explicit 400 without writes; unsupported types fail explicitly at startup. |
| `PutTenant`, `PutAccount`, `PutWithCompositeKey`, `PutWithInvalidId` | `CrudTests`: affected counts, exact target, update persistence, bad typed/composite IDs, PK/generated-field rejection, missing rows. |
| `DeleteTenant`, `DeleteResourceGroup`, `DeleteWithCompositeKey`, `DeleteWithInvalidCompositeKey` | `CrudTests`: actual removal, affected counts, composite PK order, malformed IDs and zero affected. |
| All `PostAccount_With*DateTime`, `PutAccount_WithValidDateTime`, `PostTenant_WithNullDateTime`, `PostWorkingOrder_WithMultipleDateTimeFields` | `TypeTests`: ISO and SQL-style unspecified timestamps, writable timestamptz UTC normalization, timezone mismatch rejection, date validation, multiple timestamp fields and explicit null. |
| Explorer table names/columns/composite PK/table comments/column comments/full metadata | `SchemaAndOpenApiTests`: `GetSnapshotAsync`, ordered keys, identity/default/generated flags, actual table and column comment metadata. |
| All `CommentMetadata_Parse_*` and `CommentMetadata_ParseEnumValues_*` | `CommentMetadataTests`: complete/partial/plain/invalid/empty/null/BOM/whitespace metadata, boolean/string flags, valid and malformed enum pairs, case-insensitive lookup, empty pairs, integer boundaries, first duplicate and whitespace normalization. |

### Legacy access tests

| Source cases | Destination behavior |
| --- | --- |
| Successful/partial GET and partial-column responses; own-tenant GET, policies plus limit/order/filter, broker-2 row isolation | `AccessTests.StandaloneHooksConstrainRowsRedactFieldsModifyBodiesAndProtectDeletes`: standalone WHERE hook, filtered count, AND composition, response redaction; no concrete tenant/role lookup. |
| Allowed POST/PUT/DELETE; wrong-tenant POST, forbidden balance/role-ID edits, multiple-column write rejection | `AccessTests`: callbacks modify POST/PUT bodies and DELETE predicate; operation denials and forbidden-column atomicity return 403 without writes. Concrete domain tenant/column rules are replaced by a fake implementing the original interface. |
| Disabled user, no-access routine, role-specific forbidden verbs | `AccessTests`: callback 403 for GET/response filter/POST/PUT/DELETE/functions/procedures; host authentication 401 and authenticated CRUD/routine success. |
| Wildcard allow/deny table verbs, excluded table/procedure, admin DELETE denial | `AccessTests.WildcardPolicyDeniedVerbsOverrideWildcardAllowsWithoutDomainRbac` and `SchemaAndOpenApiTests.SingletonPolicyExclusionsHideTablesAndBothRoutineKindsFromRuntimeAndSwagger`. |
| `ExecuteStoredProcedure_GetAllAccountCount`, `GetAccountsByTenant`, no result-set success, `CalculateAccountStats_WithOUTParams` | `RoutineTests`: scalar/SETOF/table/record functions, named OUT/INOUT procedure results, no-output procedure success and actual side effects. |
| `ExecuteUndefinedProc`, GET undefined table with `Allow_If_Not_Defined` | Discovered unlisted `items`/routines work without a domain-specific validator; global-denial policy sets `AllowIfNotDefined=true`. Parser round trip preserves the flag. No fabricated routes for absent database objects. |
| Missing required POST fields, invalid query parameters | `CrudTests`, `QueryTests`: 400 and unchanged data. Unknown fields are deliberately rejected, not silently ignored. |
| Limit zero, non-existent GET ID, zero/negative balances, special external IDs, empty/single resource group | `QueryTests` / `CrudTests`: zero/negative/exact-one/empty results, quoted text, `limit=0` empty array, missing row via `GET /items?id=...`. |
| Routine null parameter, empty results, many parameters | `RoutineTests`: null distinct from omitted defaults, no rows as `[]`, seven typed arguments including UUID/date/decimal/jsonb/array. |

### `PolicyParserTests.cs`

| Source cases | Destination tests |
| --- | --- |
| Valid/invalid/empty JSON, serialization, parse/save file, exclusions, table/procedure lookup, case-insensitive hashmap | `ParseAndSerializePreserveExclusionsMultitenancyAndPermissions`, `EmptyJsonIsRejected`, `InvalidJsonOrPermissionConfigurationIsRejected`, `SavingAndLoadingPolicyPreservesBehaviorAndMissingFilesFail`. |
| Single-role access, denied-verb precedence, wildcard role/verb, wildcard denied verbs | `SpecificAndWildcardRolesAndDeniedVerbsCompose`, `WildcardDeniedVerbDeniesEveryVerbEvenWhenSpecificallyAllowed`. Both table and routine contracts are checked. |
| Allowed/no-restriction/empty-list/wildcard/wildcard-denied columns | `ColumnRestrictionsSupportEmptyWildcardListsAndDenyPrecedence`. |
| Multiple roles OR logic, explicit deny, wildcard deny, no matching/empty roles, complex wildcard/deny scenarios | `MultipleRolesUnionAllowsButAnyExplicitDenyWins`, `WildcardRoleDenialOverridesAllSpecificRolesForTablesAndRoutines`. |
| Multiple-role column union and deny precedence | `MultipleRoleColumnPermissionsUnionExceptExplicitDenies`, `WildcardColumnDenialAppliesAcrossMultipleRoles`. |
| Procedure single/wildcard/multiple roles/new format/denied verbs/legacy compatibility | The table/routine paired theories above and `NewAndLegacyPermissionFormatsHaveEquivalentBehavior`. |
| Concurrent policy cache correctness | `ConcurrentFirstLookupsPreserveExclusionsAndPermissions`: concurrent first use, no timing threshold or repeated throughput loop. |

## PostgreSQL-specific additions

- Identity and UUID defaults, explicit PK inserts, generated-column rejection,
  timestamp writes, defaults-only `{}` inserts and a physical numeric `id` column.
- Reverse-ordered composite keys prove catalog PK order rather than column order.
- Decimal precision, booleans, UUIDs, dates, jsonb, arrays, empty versus null values,
  UTC versus unspecified timestamps and provider-side persisted values.
- Schema selection with colliding table names and case-sensitive quoted identifiers.
- SQL injection in typed/structural input is rejected; malicious text remains
  parameterized data, never expands matches or executes SQL.
- CORS preflight and actual-response headers.
- Unique functions and procedures plus overload paths selected from live Swagger
  request schemas, not guessed signature hashes.
- Void function empty-array success, scalar/array jsonb preservation, direct
  jsonb/array filters, SQL-null filters and signature-specific routine exclusions.
- Omitted **earlier** default with a supplied later argument for both function and
  procedure; explicit null must not reactivate that default.
- OpenAPI collection/item/routine routes, no-PK/excluded-object omission,
  snapshot path alignment and required/default/OUT argument schemas.
- Custom host authentication without an external OpenID server.
- Opt-in claim-to-database-role mapping with validated JWTs, PostgreSQL RLS
  for CRUD and routines, selected claims, transaction-controlling procedures,
  and pooled connection cleanup after failures and cancellation.

## Deliberate omissions and contract changes

- No concrete domain-specific RBAC, tenant membership, disabled-user store, JWT fixtures,
  account/broker/order entities, business policies or domain-specific role matrix.
  Generic access-hook integration and original policy-model/parser behavior remain.
- No original `Performance_ManyLookups_ShouldBefast`, stopwatch thresholds,
  cache-identity/repeated-call microbenchmarks or throughput loops. Concurrent
  semantic correctness is retained.
- Explorer connection-string accessor and individual legacy explorer entry points
  are not tested: the new public discovery API is the schema snapshot. Absent
  names are represented by absent snapshot entries / 404 routes, not a legacy
  `GetTableWithMetadataAsync(...)=null` method.
- PostgreSQL table/SETOF functions and named procedure OUT/INOUT results replace
  legacy multiple-result-set and session-variable calling conventions.
- No `GET /table/{id}` route; missing-row reads use `GET /table?id=...`.
  `limit=0` returns no rows rather than the source's unbounded result.
  Malformed/negative pagination returns 400; large limits clamp to 1000.
- Test discovery expects PostgreSQL native argument mode codes `i`, `o`, `b`
  in the preserved `RoutineArgument.Mode`; unique hook names remain the original
  routine name. Signatures are discovered through snapshot/Swagger paths.

## Authoring-time API coupling to review

The tests use only `AddPostgresREST`, `MapPostgresRESTAsync`,
`PostgresSchemaExplorer.GetSnapshotAsync`, `IPolicy` and `IAccessValidator`.
They deliberately require SETOF composite-record functions to be exposed, exact
routine argument names, original unique-routine hook names, earlier-default
omission, wildcard `Denied_VERBS:["*"]` runtime/documentation alignment, and explicit
unsupported-write failures. These are behavior expectations,
not adaptations to incomplete implementations. No live compilation or execution
was performed.
