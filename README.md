# PostgresREST

Provide your data to AI agents in a generic and secure manner!

PostgreSQL schema-driven REST endpoints for .NET 10. implemented as ASP.NET Core middleware (like PostgREST but for .NET ecosystem).

## Architecture

```mermaid
flowchart LR
    Client["HTTP client"]
    OIDC["OpenID Connect issuer"]
    DB[("PostgreSQL")]

    subgraph Host["Standalone host or embedding ASP.NET Core application"]
        Auth["Optional authentication and authorization"]
        Routes["Generated REST endpoints"]
        Handlers["Request handlers"]
        Policy["Optional policy"]
        Validator["Optional access validator"]
        Explorer["Schema explorer"]
        Snapshot["Schema snapshot"]
        Swagger["Swagger / OpenAPI"]
        Pool["Npgsql data source / connection pool"]
    end

    Client --> Auth --> Routes --> Handlers
    Auth -. "Optional issuer discovery" .-> OIDC
    Policy -. "Exclusions" .-> Explorer
    Policy -. "Global denied verbs" .-> Handlers
    Validator -. "Access checks and modifications" .-> Handlers
    Explorer --> Snapshot
    Snapshot --> Routes
    Snapshot --> Swagger
    Explorer --> Pool
    Handlers --> Pool
    Pool --> DB
```

At startup, schema discovery uses the configured database connection role to
build the endpoint and OpenAPI snapshot. Request handlers use the same data
source, with optional per-request database role mapping.

## Run locally

Install the .NET 10 SDK and use a PostgreSQL database containing tables with
primary keys (and optionally views). Schema and data migration are not included.

```bash
export POSTGRES_REST_DB_CONNECTION='Host=localhost;Database=example;Username=example;Password=YOUR_PASSWORD'
export POSTGRES_REST_SCHEMA=public
dotnet run --project PostgresREST.Host
```

For an isolated local example, set `POSTGRES_PASSWORD` in your environment and
run `docker compose up --build`. The example binds the API to
`http://localhost:8080` on loopback only. Swagger UI is at `/swagger` and its
document at `/swagger/v1/swagger.json`.

| Variable | Meaning |
| --- | --- |
| `POSTGRES_REST_DB_CONNECTION` | Required Npgsql connection string |
| `POSTGRES_REST_SCHEMA` | One database schema, default `public` |
| `POSTGRES_REST_OPEN_ID_SERVER` | Optional HTTPS OpenID issuer; enables JWT authentication |
| `POSTGRES_REST_AUDIENCE` | Optional expected JWT audience; audience validation is enabled when supplied |
| `POSTGRES_REST_POLICY_FILE` | Optional policy JSON file; invalid files fail startup |
| `POSTGRES_REST_ROLE_MAPPING_FILE` | Optional JSON file mapping authenticated claims to PostgreSQL roles |
| `ASPNETCORE_URLS` | Standard ASP.NET Core listen addresses |

Use a least-privilege PostgreSQL role. Without an authentication configuration,
the API permits unauthenticated access. Do not expose an unauthenticated host
to an untrusted network. JWT validation uses issuer/signature verification and
HTTPS discovery; it does not retain the original service's relaxed validation.
Configure an audience for production. CORS allows all origins and exposes
`X-Total-Count`; this is not an authorization mechanism.

## Embed the NuGet hosting library

The planned package IDs are `PostgresREST` and `PostgresREST.Contracts`.
Packages are available only after a successful configured release.

```csharp
using PostgresREST;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddPostgresREST(options =>
{
    options.ConnectionString = builder.Configuration.GetConnectionString("Database")
        ?? throw new InvalidOperationException("Missing Database connection string");
    options.Schema = "public";
});
var app = builder.Build();
await app.MapPostgresRESTAsync();
app.Run();
```

Registration accepts options, not environment variables; only the executable
host reads the variables above. `MapPostgresRESTAsync` also installs the service's
CORS, Swagger, and optional authentication middleware. Call it before starting
the host. Applications that configure their own authentication may set
`RequireAuthentication = true` and register an ASP.NET Core authentication scheme.

## PostgreSQL roles and row-level security

Role mapping is opt-in. Configure a claim type, an explicit mapping from claim
values to PostgreSQL roles, and the claim types that policies may read:

```csharp
options.DatabaseRoleMapping = new DatabaseRoleMapping
{
    ClaimType = "db_role",
    Roles = new() { ["reader"] = "api_reader", ["writer"] = "api_writer" },
    DefaultRole = "api_reader",
    ExposedClaims = ["tenant"]
};
```

For the standalone host, set `POSTGRES_REST_ROLE_MAPPING_FILE` to a JSON file:

```json
{
  "claimType": "db_role",
  "roles": { "reader": "api_reader", "writer": "api_writer" },
  "defaultRole": "api_reader",
  "exposedClaims": ["tenant"]
}
```

The host also requires `POSTGRES_REST_OPEN_ID_SERVER`. Mapping enables
authentication automatically. Only claims from authenticated identities are
used. Claim types and values are case-sensitive .NET claim types and values;
JWT bearer authentication may map standard JWT claim names to .NET claim types.
Configure the actual claim types supplied by the authentication scheme. The host
application is responsible for making that scheme trustworthy and validating
issuer, signature, audience, and other relevant token constraints.

Exactly one distinct mapped database role must be selected. If no claim value
matches, the optional `DefaultRole` (`defaultRole` in JSON) is used; when it is
omitted, the request returns 403. This includes both missing and unmapped claim
values. Conflicting mapped roles always return 403; multiple values that map to
the same role are allowed. Unknown claim values never become database roles.
The default does not enable anonymous access: unauthenticated requests receive
an authentication challenge. Choose a least-privilege default, since it also
applies to authenticated users with unrecognized values. Unselected claims and
the bearer token are not forwarded.

```mermaid
flowchart TD
    Request["Authenticated request"] --> Claims["Authenticated claims"]
    Config["Configured role mapping and claim allowlist"] --> Select["Select mapped role and claims"]
    Claims --> Select
    Select --> Decision{"Distinct mapped roles"}
    Decision -- "More than one" --> Forbidden["403 Forbidden"]
    Decision -- "None" --> Default{"Default role configured?"}
    Default -- No --> Forbidden
    Default -- Yes --> Kind{"Request operation"}
    Decision -- "One" --> Kind
    Kind -- "Table or function" --> Local["Transaction-local role and claims"]
    Kind -- "Procedure" --> Session["Session role and claims"]
    Local --> Execute["Execute SQL"]
    Session --> Execute
    Execute --> Postgres[("PostgreSQL grants and RLS policies")]
    Postgres --> Cleanup{"Context cleanup"}
    Cleanup -- "Transaction" --> Finish["Commit or roll back"]
    Cleanup -- "Procedure" --> Reset["Reset role and claims before reuse"]
    Reset -- "Reset fails" --> Discard["Clear pool; do not reuse connection"]
```

The diagram applies only when role mapping is enabled. Authentication challenges
unauthenticated requests before mapping; without mapping, requests use the
connection role.

Selected claims are available through `current_setting('request.jwt.claims', true)`
as a JSON object whose properties are the exact claim types and whose values are
arrays of strings. Missing claims are omitted. For example:

```sql
ALTER TABLE public.orders ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_orders ON public.orders
  USING ((current_setting('request.jwt.claims', true)::jsonb->'tenant') ? tenant_id::text)
  WITH CHECK ((current_setting('request.jwt.claims', true)::jsonb->'tenant') ? tenant_id::text);
```

For mapped requests, table operations and functions use a transaction-local
role and claims; the GET count and rows share that context. Procedures use
session settings so they may commit or roll back internally; settings are reset
before the connection is reused. Procedure code is trusted and can change its
own session state; transaction-local changes inside a procedure end at transaction
boundaries. A procedure that commits before failing can leave committed changes.
Schema discovery uses the connection role, not a mapped role.

Grant the login role permission to `SET ROLE` to each mapped role, and grant
those roles and the default role only the schema, table, sequence, and routine
privileges they need. The login role must also be able to `SET ROLE` to the default.
Mapped and default roles must not be superusers, have `BYPASSRLS`, or own protected tables
(unless `FORCE ROW LEVEL SECURITY` is appropriate). Review role inheritance,
views, and `SECURITY DEFINER` routines: they can bypass the intended RLS
restrictions. Mapping does not replace PostgreSQL grants, policies, or existing
application-level access hooks.

## Table API

For each discovered table with a primary key:

| Endpoint | Behavior |
| --- | --- |
| `GET /{table}` | JSON row array and `X-Total-Count` matching the filters |
| `POST /{table}` | Insert a JSON object; return the actual row and generated/default values |
| `PUT /{table}/{id}` | Update supplied fields; return `{"affected": count}` |
| `DELETE /{table}/{id}` | Delete by primary key; return `{"affected": count}` |

Views (including materialized views) in the configured schema are exposed as
read-only resources: only `GET /{view}` is registered and documented. Views
have no primary key, so they have no synthesized `id` field or `/{id}` route;
`POST`, `PUT`, and `DELETE` are not available. Filtering, ordering, pagination,
and policy/RLS handling for GET work as for tables, and `Excluded_Tables`
also hides views.

GET supports direct typed column filters, JSON filters, `limit`, `offset`,
`order_by`, and `order_dir`. Limit defaults to 1000 and is capped at 1000.
Pagination must be nonnegative; malformed values, unknown columns, and invalid
sort directions/operators produce 400. Operators are `=`, `<>`, `>`, `<`, `>=`,
`<=`, and `LIKE`; LIKE wraps text with `%`. JSON null supports `=` and `<>`.

```text
/products?available=true&order_by=price&order_dir=DESC&limit=10
/products?filter=[{"field":"price","operator":">=","value":12.34}]
```

URL-encode JSON query strings. Query metadata names are reserved; columns with
those names can still be referenced inside JSON filters.

The response's virtual `id` is a string joining primary-key values in key order
with `:::`. Single keys are also strings. This convention is retained from the
source service; composite-key values themselves must not contain that delimiter.
GET `id` filters and PUT/DELETE path IDs use the same representation.
Physical `id` columns appear once in responses, as the virtual ID.

POST permits explicitly supplied UUID/composite primary keys and honors omitted
defaults/identity columns. `GENERATED ALWAYS` identities are read-only, while
`GENERATED BY DEFAULT` identities may be supplied. `{}` uses `DEFAULT VALUES`. A synthetic `id` field
is ignored only when no physical `id` column exists. Ordinary `timestamp`
columns are writable. Generated columns are rejected; updates also reject
primary-key changes. Unknown fields and empty updates are errors.

Supported types include integer, numeric/decimal, floating point, boolean, text,
UUID, date/time, timestamps, interval, bytea, JSON/JSONB and one-dimensional arrays
of supported types. Domains over supported scalar types use their base conversion.
JSONB is returned as JSON, not a quoted JSON string. Bytea uses Base64. Dates use
`yyyy-MM-dd`; timestamp-with-time-zone inputs require an offset and normalize to
UTC, while timezone-free timestamps reject offsets. Unsupported table types
cause an explicit startup error rather than silent string conversion.

## Functions and procedures

Unique functions use `POST /_fn/{name}`, procedures `POST /_sp/{name}`. The body is
a JSON object of argument names, matched case-insensitively. Missing required
inputs are errors; omitted defaulted inputs use PostgreSQL defaults; explicit
null remains null.

Function responses are row arrays. Scalar functions return `[{"result": value}]`;
set/table-returning functions return their PostgreSQL column names. Void functions
return an empty array. Procedures with OUT/INOUT arguments return
`{"outputParameters": {...}}`; procedures without output return a success message.

Overloaded names use `/{name}/{signatureId}` under the same `/_fn` or `/_sp` prefix.
The identifier is lowercase SHA-256 of `kind + ":" + pg_get_function_identity_arguments(oid)`,
where kind is `f` or `p`. Swagger advertises each route and `x-signature-id`.
Do not use catalog OIDs as durable identifiers.

Invocation uses schema-qualified SQL and typed arguments. PostgreSQL can still
report ambiguity for overloads with overlapping default argument sets; supply
all distinguishing arguments in that case. Unsupported argument/return types,
variadic routines, and refcursors are explicitly logged and not exposed.
Procedure responses are limited to named OUT/INOUT parameters or a success message.
There is no routine-body migration or automatic refcursor transaction handling.

## Policies and extension points

Register a `PostgresREST.Contracts.Policy.IPolicy` singleton (or a concrete
`Policy` singleton) to apply exclusions and global (`*`) denied verbs, or use
the host's policy-file setting. Existing
policy JSON models/parser are retained. `Excluded_Procs` covers both functions
and procedures, accepting a routine name or `name/signatureId`.

Register `IAccessValidator` for application-specific filtering/body changes and
authorization. Routine callbacks retain the original method name and receive the
routine name. Validators are trusted application code; raw SQL predicates must
not contain interpolated untrusted input. Hook implementations must be safe for
concurrent requests. No domain-specific RBAC, tenant helper, or test signing keys are
included. Merely loading role/column policy models does not implement that RBAC.

### Policy examples

The examples work with `examples/schema.sql`. Select one before starting the host:

```bash
export POSTGRES_REST_POLICY_FILE=examples/policy-read-only.json
dotnet run --project PostgresREST.Host
```

- [`policy-read-only.json`](examples/policy-read-only.json) denies POST, PUT, and
  DELETE on `products` for all callers; GET remains available.
- [`policy-exclude-routine.json`](examples/policy-exclude-routine.json) removes
  `product_count` from the API and OpenAPI documentation. Add table names to
  `Excluded_Tables` to hide tables in the same way.

These policies apply globally, not per user. Role-specific rules, column
permissions, `Allow_If_Not_Defined`, and multitenancy settings require application
logic in an `IAccessValidator`; they are not enforced by the host automatically.

## Tests, pipeline, and releases

```bash
dotnet test PostgresREST.sln -c Release --logger trx --results-directory TestResults
```

Docker is required: the full standalone integration suite provisions PostgreSQL
through Testcontainers. Missing Docker causes failure, not skips. See
`PostgresREST.Tests/COVERAGE.md` for the source-test migration inventory.

CI runs restore/build, the full suite, package inspection, and a clean NuGet
consumer test against another Testcontainers PostgreSQL database. Release tags
such as `v1.2.3` run the same validation at that exact commit before publishing
both packages. No package is released merely by pushing `main`.

Before a release, the owner must:

1. Confirm rights to redistribute the extracted source under MIT and confirm
   the package IDs `PostgresREST` and `PostgresREST.Contracts` are available or
   owned by the NuGet account.
2. On nuget.org, select **Trusted Publishing** from the account menu and add a
   policy owned by the intended package owner. Set repository owner
   `unclepaul84`, repository `PostgresREST-net`, workflow file `release.yml`,
   and environment `nuget`. Set scopes and package glob patterns to allow
   publishing both new packages and new versions of both package IDs. See
   [NuGet trusted publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing).
3. In GitHub repository **Settings > Environments**, create `nuget` and set
   appropriate deployment protection rules. In **Settings > Secrets and
   variables > Actions > Variables**, create `NUGET_USER` with the NuGet account
   username (not the email address); alternatively set it as an environment
   variable on `nuget`.
4. Merge the release configuration into `main`, choose an unused version, and
   push a tag pointing to that commit, for example:

   ```bash
   git checkout main
   git pull --ff-only
   git tag v0.1.0
   git push origin v0.1.0
   ```

5. In GitHub **Actions > Publish NuGet**, approve the `nuget` deployment if
   required and check that all jobs succeed. Confirm both packages appear on
   nuget.org. If one package is published and the other fails, published
   versions cannot be overwritten; resolve the failure and plan recovery
   without blindly rerunning the whole publish job.

Publishing uses `NuGet/login` and GitHub OIDC to obtain a short-lived key. No
long-lived NuGet API key is stored. Contracts publish first; a failure publishing
the hosting package remains a failed release, not a success. Published versions
are immutable; the workflow does not silently skip duplicates.

## License

Licensed under the [MIT License](LICENSE).
