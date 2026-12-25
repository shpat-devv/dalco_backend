using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DalcoBackend.Services;

/// <summary>Turns AiException into its problem details response (502 or 503).</summary>
public class AiExceptionFilter(ProblemDetailsFactory problems) : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not AiException e)
            return;

        context.Result = new ObjectResult(
            problems.CreateProblemDetails(context.HttpContext, e.Status, detail: e.Message)) { StatusCode = e.Status };
        context.ExceptionHandled = true;
    }
}
