# PostgresREST requirements

- PostgreSQL only; .NET 10 minimal APIs with Npgsql. No project-specific dependency.
- One configured schema, default `public`; discover only tables with primary keys.
- Preserve table CRUD paths, typed direct/JSON filters, allowlisted operators and
  sorting, `:::` virtual IDs, and matching `X-Total-Count` headers.
- Default/max list size 1000; malformed/negative pagination is rejected.
- Use escaped schema-qualified identifiers and parameterized values.
- Use `INSERT RETURNING`, column defaults and metadata-based write protection,
  including explicitly supplied UUID/composite keys.
- Preserve boolean/decimal/UUID/JSON/temporal semantics rather than MySQL coercions.
- Support functions/procedures with documented overload routes, input defaults,
  OUT/INOUT, scalar/set/table responses, and explicit unsupported-case reporting.
- Use one metadata snapshot for endpoint registration and OpenAPI.
- Optional OpenID/JWT authentication and trusted policy/access-validator hooks;
  domain-specific RBAC is excluded.
- Full standalone Testcontainers tests must execute in CI and releases without
  database skips. Package-consumer tests must exercise packed libraries, not
  project references.
- Version-tag releases publish hosting and contracts packages only after validation
  using NuGet trusted publishing/OIDC, subject to publisher ownership/bootstrap.
- Leave legacy projects unchanged; create a private independent repository with clean
  initial history. Schema/data migration is not included.
