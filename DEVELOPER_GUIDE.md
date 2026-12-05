# Developer guide

The solution contains a reusable hosting library, independent contracts and an
executable host. Only the two libraries are packable. Database discovery uses
Dapper over Npgsql; request SQL uses typed Npgsql parameters so PostgreSQL nulls,
JSON, arrays, and timestamps bind explicitly.

`PostgresSchemaExplorer` lazily loads one metadata snapshot per service instance.
Routing and OpenAPI use that same snapshot. Restart after schema changes; do not
expect dynamic endpoint changes during a process's lifetime.

`RestHandlers` validates identifiers against exact-case metadata and qualifies
every table/routine with the configured schema. Primary-key order comes from
the PostgreSQL primary index, not physical column order. Values are parameters;
directions/operators are allowlisted. Trusted access-validator predicates remain
an extension boundary and must be constructed securely by the application.

Expected malformed requests and database errors return 400 with structured
messages and SQLSTATE where applicable. Access-validator denials return 403;
unexpected failures are logged and return 500 without exception detail. Startup
discovery/configuration failures propagate rather than exposing a partial table API.
Unsupported routines are logged and absent from both runtime routes and Swagger.

Run the complete suite with `dotnet test PostgresREST.sln -c Release`. Tests must
use isolated Testcontainers resources and assert actual database state and API
responses. Do not add Docker-dependent skip conditions.

The reusable validation workflow is shared by CI and tagged releases. It checks
TRX counters to ensure tests actually executed without skips, packs both libraries,
inspects dependencies/contents, and restores a separate consumer from the local
package feed before exercising an embedded API against PostgreSQL.

Follow the release prerequisites in README before tagging. Keep package identity
and versions consistent across contracts/hosting; package-consumer tests must not
reference the source projects.
