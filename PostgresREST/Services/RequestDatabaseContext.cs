using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Npgsql;
using PostgresREST.Helpers;

namespace PostgresREST.Services;

internal sealed class RequestDatabaseContext(NpgsqlDataSource source, PostgresRestOptions options)
{
    public async Task<T> ExecuteAsync<T>(HttpContext context, bool procedure, Func<NpgsqlConnection, Task<T>> execute)
    {
        var mapping = options.DatabaseRoleMapping;
        if (mapping is null)
        {
            await using var connection = await source.OpenConnectionAsync(context.RequestAborted);
            return await execute(connection);
        }

        var identities = context.User.Identities.Where(identity => identity.IsAuthenticated).ToArray();
        if (identities.Length == 0)
            throw new UnauthorizedAccessException("An authenticated identity is required for database role mapping.");
        var claims = identities
            .SelectMany(identity => identity.Claims).ToArray();
        var roles = claims.Where(claim => claim.Type == mapping.ClaimType)
            .Select(claim => mapping.Roles.TryGetValue(claim.Value, out var role) ? role : null)
            .Where(role => role is not null).Distinct(StringComparer.Ordinal).ToArray();
        if (roles.Length > 1 || roles.Length == 0 && mapping.DefaultRole is null)
            throw new UnauthorizedAccessException("No unique database role is mapped for this request.");
        var role = roles.Length == 1 ? roles[0]! : mapping.DefaultRole!;

        var selectedClaims = mapping.ExposedClaims
            .Select(type => new { Type = type, Values = claims.Where(claim => claim.Type == type).Select(claim => claim.Value).ToArray() })
            .Where(claim => claim.Values.Length != 0)
            .ToDictionary(claim => claim.Type, claim => claim.Values, StringComparer.Ordinal);
        var json = JsonSerializer.Serialize(selectedClaims);

        await using var conn = await source.OpenConnectionAsync(context.RequestAborted);
        if (!procedure)
        {
            await using var transaction = await conn.BeginTransactionAsync(context.RequestAborted);
            await SetContextAsync(conn, role, json, true, context.RequestAborted);
            var result = await execute(conn);
            await transaction.CommitAsync(context.RequestAborted);
            return result;
        }

        try
        {
            await SetContextAsync(conn, role, json, false, context.RequestAborted);
            return await execute(conn);
        }
        finally
        {
            try
            {
                await using var reset = new NpgsqlCommand("RESET ROLE; RESET request.jwt.claims", conn);
                await reset.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                NpgsqlConnection.ClearPool(conn);
                throw;
            }
        }
    }

    private static async Task SetContextAsync(NpgsqlConnection connection, string role, string claims,
        bool local, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            (local ? "SET LOCAL ROLE " : "SET ROLE ") + Sql.Quote(role)
            + "; SELECT current_user::text, set_config('request.jwt.claims', @claims, @local)", connection);
        command.Parameters.AddWithValue("claims", claims);
        command.Parameters.AddWithValue("local", local);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) || reader.GetString(0) != role)
            throw new InvalidOperationException("The selected PostgreSQL role does not match the configured role.");
    }
}
