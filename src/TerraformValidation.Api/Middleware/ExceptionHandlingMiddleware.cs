using System.Text.Json;
using TerraformValidation.Domain.Exceptions;

namespace TerraformValidation.Api.Middleware;

public class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Client disconnected — not an error
            context.Response.StatusCode = 499; // Client Closed Request
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        var correlationId = context.Items["CorrelationId"]?.ToString() ?? "unknown";
        var (statusCode, errorCode, message) = MapException(exception);

        if (exception is RateLimitExceededException rle)
        {
            context.Response.Headers["Retry-After"] = rle.RetryAfterSeconds.ToString();
        }

        _logger.LogError(exception, "Unhandled exception. CorrelationId={CorrelationId}, Code={ErrorCode}",
            correlationId, errorCode);

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";

        var errorResponse = new
        {
            error = new
            {
                code = errorCode,
                message,
                correlationId
            }
        };

        await context.Response.WriteAsync(JsonSerializer.Serialize(errorResponse, JsonOptions));
    }

    private static (int StatusCode, string ErrorCode, string Message) MapException(Exception exception)
    {
        return exception switch
        {
            DomainValidationException dve => (400, dve.Code, dve.Message),
            AuthenticationException ae => (401, ae.Code, ae.Message),
            UnauthorizedAccessException => (403, "FORBIDDEN", "Access denied"),
            NotFoundException nfe => (404, nfe.Code, nfe.Message),
            ConflictException ce => (409, ce.Code, ce.Message),
            RateLimitExceededException rle => (429, rle.Code, rle.Message),
            PlatformException pe => (500, pe.Code, pe.Message),
            _ => (500, "INTERNAL_ERROR", "An unexpected error occurred")
        };
    }
}
