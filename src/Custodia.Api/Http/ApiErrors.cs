using Custodia.Domain.Common;
using Custodia.Infrastructure.Storage;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Npgsql;

namespace Custodia.Api.Http;

/// <summary>An expected failure with a stable code that clients can match on.</summary>
public sealed class ApiException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;

    public static ApiException NotFound(string what) => new(404, "not_found", $"{what} was not found.");
    public static ApiException Forbidden() => new(403, "forbidden", "You do not have permission to do this.");
    public static ApiException Conflict() => new(409, "conflict",
        "Someone else changed this record. Refresh it and try again.");
}

public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception error, CancellationToken ct)
    {
        var (status, code, message, field) = error switch
        {
            ApiException e => (e.Status, e.Code, e.Message, null),
            DomainException e => (422, "invalid", e.Message, e.Field),
            DbUpdateConcurrencyException => (409, "conflict", ApiException.Conflict().Message, null),
            DbUpdateException { InnerException: { } inner } when IsUnique(inner) =>
                (409, "duplicate", "Another record already uses this value.", null),
            DbUpdateException { InnerException: { } inner } when IsForeignKey(inner) =>
                (409, "in_use", "A linked record does not exist, or this record is still in use.", null),
            _ when IsRace(error) => (409, "conflict", ApiException.Conflict().Message, null),
            IntegrationException e => (422, "integration_failed", e.Message, null),
            StorageException e => (503, "storage_unavailable", e.Message, null),
            BadHttpRequestException e => (e.StatusCode, "bad_request", "The request could not be read.", (string?)null),
            _ => (500, "server_error", "Something went wrong on the server.", null),
        };
        // Details stay in the server log; clients never see exception text for unexpected errors.
        if (status == 500) log.LogError(error, "Unhandled error");
        if (error is StorageException or IntegrationException) log.LogError(error, "A service that Custodia depends on failed");

        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(Problem(status, code, message, field), options: null,
            contentType: "application/problem+json", cancellationToken: ct);
        return true;
    }

    public static ProblemDetails Problem(int status, string code, string message, string? field = null)
    {
        var problem = new ProblemDetails { Status = status, Title = message };
        problem.Extensions["code"] = code;
        if (field is not null) problem.Extensions["field"] = field;
        return problem;
    }

    private static bool IsUnique(Exception e) => e is PostgresException { SqlState: "23505" } or SqlException { Number: 2601 or 2627 }
        or MySqlException { ErrorCode: MySqlErrorCode.DuplicateKeyEntry };
    /// <summary>The database stopped one of two transactions that got in each other's way. Entity Framework may wrap the error more than once.</summary>
    private static bool IsRace(Exception? e) => e is not null && (e is PostgresException { SqlState: "40001" or "40P01" } or SqlException { Number: 1205 }
        // 1020 is MariaDB's "record has changed since last read".
        or MySqlException { Number: 1020 or (int)MySqlErrorCode.LockDeadlock or (int)MySqlErrorCode.LockWaitTimeout } || IsRace(e.InnerException));
    private static bool IsForeignKey(Exception e) => e is PostgresException { SqlState: "23503" or "23001" } or SqlException { Number: 547 }
        or MySqlException { ErrorCode: MySqlErrorCode.RowIsReferenced2 or MySqlErrorCode.NoReferencedRow2 };
}
