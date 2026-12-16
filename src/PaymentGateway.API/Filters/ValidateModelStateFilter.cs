using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Filters;

/// <summary>
/// Ensures model-binding errors return consistent ProblemDetails with a correlation identifier.
/// </summary>
public sealed class ValidateModelStateFilter : IActionFilter
{
    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.ModelState.IsValid)
        {
            return;
        }

        var correlationContext = context.HttpContext.RequestServices.GetService<ICorrelationContext>();
        var problem = new ValidationProblemDetails(context.ModelState)
        {
            Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
            Title = "Invalid request payload.",
            Status = StatusCodes.Status400BadRequest,
            Instance = context.HttpContext.Request.Path
        };

        if (correlationContext is not null)
        {
            problem.Extensions["correlationId"] = correlationContext.CorrelationId;
        }

        context.Result = new BadRequestObjectResult(problem)
        {
            ContentTypes = { "application/problem+json" }
        };
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
    }
}
