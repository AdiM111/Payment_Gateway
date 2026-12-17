using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PaymentGateway.API.Configurations;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Inbound provider webhook receiver. Authenticates requests strictly via provider signature verification.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/webhooks")]
public sealed class WebhooksController : ControllerBase
{
    public const int MaxWebhookBodyBytes = 262_144; // 256 KiB

    private readonly IInboundWebhookService _inboundWebhookService;

    public WebhooksController(IInboundWebhookService inboundWebhookService)
    {
        _inboundWebhookService = inboundWebhookService;
    }

    /// <summary>
    /// Receives signed provider webhook events, verifies raw-body signatures, and reconciles payment/refund state.
    /// </summary>
    [HttpPost("{provider}")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.WebhookInbound)]
    [RequestTimeout("webhook-inbound")]
    [RequestSizeLimit(MaxWebhookBodyBytes)]
    [ProducesResponseType(typeof(InboundWebhookAckDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    public async Task<ActionResult<InboundWebhookAckDto>> ReceiveProviderWebhook(
        string provider,
        CancellationToken cancellationToken)
    {
        using var memoryStream = new MemoryStream();
        var buffer = new byte[8192];
        var totalRead = 0;

        while (true)
        {
            var bytesRead = await Request.Body.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
            if (bytesRead == 0)
            {
                break;
            }

            totalRead += bytesRead;
            if (totalRead > MaxWebhookBodyBytes)
            {
                return StatusCode(StatusCodes.Status413PayloadTooLarge, new ProblemDetails
                {
                    Type = "https://tools.ietf.org/html/rfc9110#section-15.5.14",
                    Title = "Webhook payload too large.",
                    Detail = $"Inbound webhook payload exceeds the maximum allowed size of {MaxWebhookBodyBytes} bytes.",
                    Status = StatusCodes.Status413PayloadTooLarge,
                    Instance = Request.Path
                });
            }

            memoryStream.Write(buffer, 0, bytesRead);
        }

        var headers = Request.Headers.ToDictionary(
            h => h.Key,
            h => h.Value.ToString(),
            StringComparer.OrdinalIgnoreCase);

        var ack = await _inboundWebhookService.ProcessAsync(
            provider,
            memoryStream.ToArray(),
            headers,
            cancellationToken);

        return Ok(ack);
    }
}
