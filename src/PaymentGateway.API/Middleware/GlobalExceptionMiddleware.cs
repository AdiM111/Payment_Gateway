using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Exceptions;

namespace PaymentGateway.API.Middleware;

/// <summary>
/// Translates unhandled exceptions into safe RFC 7807 ProblemDetails responses without leaking secrets.
/// </summary>
public sealed class GlobalExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionMiddleware> _logger;
    private readonly IHostEnvironment _environment;

    public GlobalExceptionMiddleware(
        RequestDelegate next,
        ILogger<GlobalExceptionMiddleware> logger,
        IHostEnvironment environment)
    {
        _next = next;
        _logger = logger;
        _environment = environment;
    }

    public async Task InvokeAsync(HttpContext context, ICorrelationContext correlationContext)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogInformation(
                "Request aborted by client. CorrelationId={CorrelationId}",
                correlationContext.CorrelationId);

            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex, correlationContext.CorrelationId);
        }
    }

    private async Task HandleExceptionAsync(
        HttpContext context,
        Exception exception,
        string correlationId)
    {
        if (context.Response.HasStarted)
        {
            _logger.LogError(
                exception,
                "Unhandled exception occurred after response started. CorrelationId={CorrelationId}",
                correlationId);
            return;
        }

        ProblemDetails problem = exception switch
        {
            ValidationException validationException => CreateValidationProblem(validationException, context, correlationId),
            NotFoundException notFoundException => CreateClientProblem(
                StatusCodes.Status404NotFound,
                "https://tools.ietf.org/html/rfc9110#section-15.5.5",
                "Resource not found.",
                notFoundException.Code,
                notFoundException.Message,
                context,
                correlationId),
            ConflictException conflictException => CreateClientProblem(
                StatusCodes.Status409Conflict,
                "https://tools.ietf.org/html/rfc9110#section-15.5.10",
                "Resource conflict.",
                conflictException.Code,
                conflictException.Message,
                context,
                correlationId),
            ForbiddenException forbiddenException => CreateClientProblem(
                StatusCodes.Status403Forbidden,
                "https://tools.ietf.org/html/rfc9110#section-15.5.4",
                "Access forbidden.",
                forbiddenException.Code,
                forbiddenException.Message,
                context,
                correlationId),
            UnauthorizedException unauthorizedException => CreateClientProblem(
                StatusCodes.Status401Unauthorized,
                "https://tools.ietf.org/html/rfc9110#section-15.5.2",
                "Unauthorized.",
                unauthorizedException.Code,
                unauthorizedException.Message,
                context,
                correlationId),
            DbUpdateConcurrencyException => CreateClientProblem(
                StatusCodes.Status409Conflict,
                "https://tools.ietf.org/html/rfc9110#section-15.5.10",
                "Concurrency conflict.",
                "concurrency_conflict",
                "The resource was modified concurrently. Retrieve the latest state and retry.",
                context,
                correlationId),
            DomainException domainException => CreateDomainProblem(domainException, context, correlationId),
            _ => CreateServerProblem(exception, context, correlationId)
        };

        context.Response.Clear();
        context.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/problem+json";

        await context.Response.WriteAsJsonAsync(problem);
    }

    private ValidationProblemDetails CreateValidationProblem(
        ValidationException exception,
        HttpContext context,
        string correlationId)
    {
        _logger.LogWarning(
            "Request validation failed with {ErrorCount} errors. CorrelationId={CorrelationId}",
            exception.Errors.Count(),
            correlationId);

        var errors = exception.Errors
            .GroupBy(e => e.PropertyName)
            .ToDictionary(
                g => string.IsNullOrWhiteSpace(g.Key) ? "request" : g.Key,
                g => g.Select(e => e.ErrorMessage).Distinct().ToArray());

        var problem = new ValidationProblemDetails(errors)
        {
            Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
            Title = "One or more validation errors occurred.",
            Status = StatusCodes.Status400BadRequest,
            Instance = context.Request.Path
        };

        problem.Extensions["correlationId"] = correlationId;
        return problem;
    }

    private ProblemDetails CreateDomainProblem(
        DomainException exception,
        HttpContext context,
        string correlationId)
    {
        _logger.LogWarning(
            "Domain rule violation ({ErrorCode}): {Message}. CorrelationId={CorrelationId}",
            exception.Code,
            exception.Message,
            correlationId);

        var problem = new ProblemDetails
        {
            Type = "https://tools.ietf.org/html/rfc9110#section-15.5.21",
            Title = "Domain rule violation.",
            Detail = exception.Message,
            Status = StatusCodes.Status422UnprocessableEntity,
            Instance = context.Request.Path
        };

        problem.Extensions["errorCode"] = exception.Code;
        problem.Extensions["correlationId"] = correlationId;
        return problem;
    }

    private ProblemDetails CreateClientProblem(
        int statusCode,
        string type,
        string title,
        string errorCode,
        string detail,
        HttpContext context,
        string correlationId)
    {
        _logger.LogWarning(
            "Request failed with {StatusCode} ({ErrorCode}): {Message}. CorrelationId={CorrelationId}",
            statusCode,
            errorCode,
            detail,
            correlationId);

        var problem = new ProblemDetails
        {
            Type = type,
            Title = title,
            Detail = detail,
            Status = statusCode,
            Instance = context.Request.Path
        };

        problem.Extensions["errorCode"] = errorCode;
        problem.Extensions["correlationId"] = correlationId;
        return problem;
    }

    private ProblemDetails CreateServerProblem(
        Exception exception,
        HttpContext context,
        string correlationId)
    {
        _logger.LogError(
            exception,
            "Unhandled server exception on {Method} {Path}. CorrelationId={CorrelationId}",
            context.Request.Method,
            context.Request.Path,
            correlationId);

        var problem = new ProblemDetails
        {
            Type = "https://tools.ietf.org/html/rfc9110#section-15.6.1",
            Title = "An unexpected error occurred.",
            Detail = _environment.IsDevelopment()
                ? exception.Message
                : "An internal server error occurred. Provide the correlationId when contacting support.",
            Status = StatusCodes.Status500InternalServerError,
            Instance = context.Request.Path
        };

        problem.Extensions["correlationId"] = correlationId;
        return problem;
    }
}
