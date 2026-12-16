using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Webhooks;

public sealed class WebhookDeliveryOptions
{
    public const string SectionName = "Webhooks:Outbound";

    public int ConnectTimeoutSeconds { get; set; } = 5;

    public int RequestTimeoutSeconds { get; set; } = 10;

    public int MaxAttempts { get; set; } = 8;

    public int BaseRetryDelaySeconds { get; set; } = 10;

    public int MaxRetryDelaySeconds { get; set; } = 3600;

    public int EndpointPauseFailureThreshold { get; set; } = 10;

    public int MaxResponseSnippetChars { get; set; } = 512;

    public bool RequireHttps { get; set; } = true;
}

/// <summary>
/// Sends outbound webhook HTTP POST requests with connection-time DNS validation,
/// no automatic redirects, bounded timeouts, and capped response capture.
/// </summary>
public sealed class SsrfSafeWebhookHttpSender : IWebhookHttpSender
{
    public const string HttpClientName = "WebhookDelivery";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IWebhookUrlValidator _urlValidator;
    private readonly IOptionsMonitor<WebhookDeliveryOptions> _options;

    public SsrfSafeWebhookHttpSender(
        IHttpClientFactory httpClientFactory,
        IWebhookUrlValidator urlValidator,
        IOptionsMonitor<WebhookDeliveryOptions> options)
    {
        _httpClientFactory = httpClientFactory;
        _urlValidator = urlValidator;
        _options = options;
    }

    public static SocketsHttpHandler CreateSsrfSafeHandler(
        IWebhookUrlValidator urlValidator,
        TimeSpan connectTimeout)
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = connectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var host = context.DnsEndPoint.Host;
                IPAddress[] addresses;

                if (IPAddress.TryParse(host, out var literalIp))
                {
                    addresses = [literalIp];
                }
                else
                {
                    addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
                }

                if (addresses.Length == 0)
                {
                    throw new HttpRequestException($"DNS resolution returned no addresses for '{host}'.");
                }

                foreach (var ip in addresses)
                {
                    if (urlValidator.IsBlockedIpAddress(ip))
                    {
                        throw new HttpRequestException(
                            $"SSRF defense blocked outbound connection to '{ip}' resolved from '{host}'.");
                    }
                }

                var selectedIp = addresses[0];
                var socket = new Socket(selectedIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };

                try
                {
                    await socket.ConnectAsync(selectedIp, context.DnsEndPoint.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
    }

    public async Task<WebhookSendResult> SendAsync(
        string destinationUrl,
        byte[] bodyBytes,
        WebhookSignatureHeaders signatureHeaders,
        CancellationToken cancellationToken = default)
    {
        var opts = _options.CurrentValue;
        if (!_urlValidator.TryValidateUrl(destinationUrl, opts.RequireHttps, out var failureReason))
        {
            return new WebhookSendResult(false, IsTransientFailure: false, null, failureReason);
        }

        using var client = _httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, destinationUrl);
        request.Content = new ByteArrayContent(bodyBytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        request.Headers.TryAddWithoutValidation(WebhookSigner.IdHeader, signatureHeaders.EventId);
        request.Headers.TryAddWithoutValidation(WebhookSigner.TimestampHeader, signatureHeaders.TimestampUnix.ToString());
        request.Headers.TryAddWithoutValidation(WebhookSigner.SignatureHeader, signatureHeaders.SignatureHeader);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(opts.RequestTimeoutSeconds, 1, 60)));

        try
        {
            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);

            var statusCode = (int)response.StatusCode;
            if (statusCode is >= 200 and < 300)
            {
                return new WebhookSendResult(true, IsTransientFailure: false, statusCode, null);
            }

            var snippet = await ReadCappedSnippetAsync(response, opts.MaxResponseSnippetChars, timeoutCts.Token);

            // Redirects (3xx) are never followed and treated as non-retryable misconfiguration.
            if (statusCode is >= 300 and < 400)
            {
                return new WebhookSendResult(
                    false,
                    IsTransientFailure: false,
                    statusCode,
                    $"Redirect responses ({statusCode}) are blocked for webhook deliveries.");
            }

            var isTransient = statusCode == 408 || statusCode == 429 || statusCode >= 500;
            var errorText = string.IsNullOrWhiteSpace(snippet)
                ? $"HTTP {statusCode}"
                : $"HTTP {statusCode}: {snippet}";

            return new WebhookSendResult(false, isTransient, statusCode, errorText);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            if (ex.ToString().Contains("SSRF defense blocked", StringComparison.OrdinalIgnoreCase))
            {
                return new WebhookSendResult(
                    false,
                    IsTransientFailure: false,
                    null,
                    "SSRF defense blocked outbound connection.");
            }

            return new WebhookSendResult(false, IsTransientFailure: true, null, "Webhook delivery request timed out.");
        }
        catch (HttpRequestException ex)
        {
            // SSRF rejections must not retry; network/DNS transport failures are transient.
            var isSsrfBlock = ex.Message.Contains("SSRF defense blocked", StringComparison.OrdinalIgnoreCase);
            return new WebhookSendResult(false, IsTransientFailure: !isSsrfBlock, null, ex.Message);
        }
    }

    private static async Task<string> ReadCappedSnippetAsync(
        HttpResponseMessage response,
        int maxChars,
        CancellationToken cancellationToken)
    {
        if (maxChars <= 0)
        {
            return string.Empty;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        var buffer = new char[maxChars];
        var read = await reader.ReadAsync(buffer, cancellationToken);
        return read > 0 ? new string(buffer, 0, read) : string.Empty;
    }
}
