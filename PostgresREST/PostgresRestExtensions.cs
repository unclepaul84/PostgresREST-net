using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using PostgresREST.Contracts.Policy;
using PostgresREST.Filters;
using PostgresREST.Services;
using System.Text.Json;

namespace PostgresREST;

public static class PostgresRestExtensions
{
    public static IServiceCollection AddPostgresREST(this IServiceCollection services, Action<PostgresRestOptions> configure)
    {
        var options = new PostgresRestOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new ArgumentException("A PostgreSQL connection string is required.");
        if (string.IsNullOrWhiteSpace(options.Schema))
            throw new ArgumentException("A PostgreSQL schema is required.");
        if (options.DatabaseRoleMapping is { } mapping)
        {
            if (string.IsNullOrWhiteSpace(mapping.ClaimType) || mapping.Roles is null || mapping.Roles.Count == 0
                || mapping.Roles.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                || mapping.DefaultRole is not null && string.IsNullOrWhiteSpace(mapping.DefaultRole)
                || mapping.ExposedClaims is null || mapping.ExposedClaims.Any(string.IsNullOrWhiteSpace)
                || mapping.ExposedClaims.Distinct(StringComparer.Ordinal).Count() != mapping.ExposedClaims.Count)
                throw new ArgumentException("Invalid PostgreSQL database role mapping configuration.");
            // Copy to enforce exact claim-value matching regardless of the caller's dictionary comparer.
            mapping.Roles = new Dictionary<string, string>(mapping.Roles, StringComparer.Ordinal);
            options.RequireAuthentication = true;
        }
        options.RequireAuthentication |= !string.IsNullOrWhiteSpace(options.OpenIdAuthority);
        services.AddSingleton(options);
        services.TryAddSingleton<IPolicy>(provider => provider.GetService<Policy>() ?? new Policy());
        services.AddSingleton(_ => NpgsqlDataSource.Create(options.ConnectionString));
        services.AddSingleton<PostgresSchemaExplorer>();
        services.AddSingleton<RequestDatabaseContext>();
        services.AddSingleton<RestHandlers>();
        services.AddHttpContextAccessor();
        services.AddCors();
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", new() { Title = "PostgresREST", Version = "v1" });
            c.DocumentFilter<DynamicDocumentFilter>();
            if (options.RequireAuthentication)
            {
                c.AddSecurityDefinition("Bearer", new()
                {
                    Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
                    Scheme = "bearer", BearerFormat = "JWT"
                });
                c.AddSecurityRequirement(new()
                {
                    [new() { Reference = new() { Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme, Id = "Bearer" } }] = []
                });
            }
        });
        if (!string.IsNullOrWhiteSpace(options.OpenIdAuthority))
        {
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(jwt =>
            {
                jwt.Authority = options.OpenIdAuthority;
                jwt.Audience = options.Audience;
                jwt.TokenValidationParameters.ValidateAudience = !string.IsNullOrWhiteSpace(options.Audience);
            });
        }
        if (options.RequireAuthentication) services.AddAuthorization();
        return services;
    }

    public static async Task<WebApplication> MapPostgresRESTAsync(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<PostgresRestOptions>();
        var snapshot = await app.Services.GetRequiredService<PostgresSchemaExplorer>().GetSnapshotAsync();
        var handlers = app.Services.GetRequiredService<RestHandlers>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("PostgresREST");
        app.UseCors(c => c.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader().WithExposedHeaders("X-Total-Count"));
        if (options.RequireAuthentication)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }
        app.UseSwagger();
        app.UseSwaggerUI();
        RouteHandlerBuilder Defaults(RouteHandlerBuilder route)
        {
            if (options.RequireAuthentication) route.RequireAuthorization();
            route.AddEndpointFilter(async (context, next) =>
            {
                try { return await next(context); }
                catch (UnauthorizedAccessException ex) { return Results.Json(new { error = ex.Message }, statusCode: 403); }
                catch (Exception ex) when (ex is ArgumentException or JsonException or BadHttpRequestException)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
                catch (PostgresException ex)
                {
                    logger.LogWarning(ex, "PostgreSQL request failed with SQLSTATE {SqlState}.", ex.SqlState);
                    return Results.BadRequest(new { error = ex.MessageText, sqlState = ex.SqlState });
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Unexpected PostgresREST failure.");
                    return Results.Problem("An unexpected server error occurred.");
                }
            });
            return route;
        }
        foreach (var table in snapshot.Tables)
        {
            Defaults(app.MapGet("/" + table.Name, (Func<HttpContext, Task<IResult>>)(ctx => handlers.GetAsync(table, ctx))));
            if (table.IsView) continue;
            Defaults(app.MapPost("/" + table.Name, (Func<HttpContext, Task<IResult>>)(ctx => handlers.PostAsync(table, ctx))));
            Defaults(app.MapPut("/" + table.Name + "/{id}", (HttpContext ctx, string id) => handlers.PutAsync(table, id, ctx)));
            Defaults(app.MapDelete("/" + table.Name + "/{id}", (HttpContext ctx, string id) => handlers.DeleteAsync(table, id, ctx)));
        }
        foreach (var routine in snapshot.Routines)
            Defaults(app.MapPost(routine.Path, (Func<HttpContext, Task<IResult>>)(ctx => handlers.RoutineAsync(routine, ctx))));
        return app;
    }
}
