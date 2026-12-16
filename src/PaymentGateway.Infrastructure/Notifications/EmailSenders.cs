using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Notifications;

/// <summary>
/// Safe development/testing email sender. Records delivery metadata without exposing reset links, tokens, or secrets in logs.
/// </summary>
public sealed class DevelopmentEmailSender : IEmailSender
{
    private readonly ILogger<DevelopmentEmailSender> _logger;

    public DevelopmentEmailSender(ILogger<DevelopmentEmailSender> logger)
    {
        _logger = logger;
    }

    public string ProviderName => "DevelopmentLog";

    public Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        var devId = $"dev_email_{Guid.NewGuid():N}";
        _logger.LogInformation(
            "Development transactional email simulated: Template={TemplateName}, Recipient={RecipientEmail}, MessageId={ProviderMessageId}. Body suppressed from logs.",
            message.TemplateName,
            message.ToEmail,
            devId);

        return Task.FromResult(new EmailSendResult(
            Succeeded: true,
            Provider: ProviderName,
            ProviderMessageId: devId,
            IsTransientFailure: false,
            ErrorSummary: null));
    }
}

/// <summary>
/// SendGrid v3 Mail Send REST API adapter configured via Email:SendGrid:ApiKey and IHttpClientFactory.
/// </summary>
public sealed class SendGridEmailSender : IEmailSender
{
    public const string HttpClientName = "SendGridEmailClient";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptionsMonitor<EmailOptions> _options;
    private readonly ILogger<SendGridEmailSender> _logger;

    public SendGridEmailSender(
        IHttpClientFactory httpClientFactory,
        IOptionsMonitor<EmailOptions> options,
        ILogger<SendGridEmailSender> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _logger = logger;
    }

    public string ProviderName => "SendGrid";

    public async Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        var opts = _options.CurrentValue;
        if (string.IsNullOrWhiteSpace(opts.SendGrid.ApiKey) || string.IsNullOrWhiteSpace(opts.SenderEmail))
        {
            return new EmailSendResult(
                Succeeded: false,
                Provider: ProviderName,
                ProviderMessageId: null,
                IsTransientFailure: false,
                ErrorSummary: "SendGrid sender email or API key is not configured.");
        }

        var baseUri = new Uri(opts.SendGrid.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        var payload = new
        {
            personalizations = new[]
            {
                new
                {
                    to = new[] { new { email = message.ToEmail, name = message.ToName } },
                    subject = message.Subject
                }
            },
            from = new { email = opts.SenderEmail.Trim(), name = opts.SenderName.Trim() },
            content = new[]
            {
                new { type = "text/plain", value = message.TextBody },
                new { type = "text/html", value = message.HtmlBody }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "mail/send"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", opts.SendGrid.ApiKey);
        req.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(opts.TimeoutSeconds, 1, 60)));

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var resp = await client.SendAsync(req, timeoutCts.Token);

            if (resp.IsSuccessStatusCode)
            {
                var msgId = resp.Headers.TryGetValues("X-Message-Id", out var ids)
                    ? ids.FirstOrDefault()
                    : null;

                return new EmailSendResult(true, ProviderName, msgId, IsTransientFailure: false, null);
            }

            var transient = resp.StatusCode == HttpStatusCode.TooManyRequests || (int)resp.StatusCode >= 500;
            return new EmailSendResult(
                false,
                ProviderName,
                null,
                transient,
                $"SendGrid returned HTTP {(int)resp.StatusCode}.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new EmailSendResult(false, ProviderName, null, IsTransientFailure: true, "SendGrid request timed out.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Network error while sending email template {TemplateName} via SendGrid.", message.TemplateName);
            return new EmailSendResult(false, ProviderName, null, IsTransientFailure: true, "SendGrid network communication failure.");
        }
    }
}
