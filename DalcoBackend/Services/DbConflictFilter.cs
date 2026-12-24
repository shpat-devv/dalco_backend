using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DalcoBackend.Services;

/// <summary>
/// Controllers check rows before writing, but another request can change them in between (e.g. a double
/// click on delete). Those lost races are the client's 404 or 409, not a 500.
/// </summary>
public class DbConflictFilter(ProblemDetailsFactory problems) : IExceptionFilter
{
    private const int SqliteConstraint = 19; // Unique or foreign key violation.

    public void OnException(ExceptionContext context)
    {
        // No entity has a concurrency token, so DbUpdateConcurrencyException means the row is gone.
        (int Status, string Detail)? error = context.Exception switch
        {
            DbUpdateConcurrencyException => (StatusCodes.Status404NotFound, "It no longer exists."),
            DbUpdateException { InnerException: SqliteException { SqliteErrorCode: SqliteConstraint } } =>
                (StatusCodes.Status409Conflict, "The data was changed by another request. Reload and try again."),
            _ => null
        };
        if (error is not var (status, detail))
            return;

        context.Result = new ObjectResult(
            problems.CreateProblemDetails(context.HttpContext, status, detail: detail)) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}
