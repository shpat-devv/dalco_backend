using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DalcoBackend.Services;

/// <summary>
/// Controllers check rows before writing, but another request can change them in between (e.g. a double
/// click on delete). Those lost races are the client's 404 or 409, not a 500.
/// </summary>
public class DbConflictFilter(ProblemDetailsFactory problems) : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        // No entity has a concurrency token, so DbUpdateConcurrencyException means the row is gone.
        (int Status, string Detail)? error = context.Exception switch
        {
            DbUpdateConcurrencyException => (StatusCodes.Status404NotFound, "It no longer exists."),
            DbUpdateException { InnerException: PostgresException e } => FromPostgres(e),
            PostgresException e => FromPostgres(e), // From ExecuteUpdate, ExecuteDelete and queries.
            // EF Core wraps errors that a retry might solve, such as a deadlock.
            InvalidOperationException { InnerException: PostgresException e } => FromPostgres(e),
            InvalidOperationException { InnerException: DbUpdateException { InnerException: PostgresException e } } =>
                FromPostgres(e),
            _ => null
        };
        if (error is not var (status, detail))
            return;

        context.Result = new ObjectResult(
            problems.CreateProblemDetails(context.HttpContext, status, detail: detail)) { StatusCode = status };
        context.ExceptionHandled = true;
    }

    private static (int, string)? FromPostgres(PostgresException e) => e.SqlState switch
    {
        PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation or
            PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure =>
            (StatusCodes.Status409Conflict, "The data was changed by another request. Reload and try again."),
        // PostgreSQL can't store the character U+0000, which JSON allows.
        PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter =>
            (StatusCodes.Status400BadRequest, "The text contains a character that can't be stored."),
        _ => null
    };
}
