using System.Net;
using System.Net.Sockets;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Webhooks;

/// <summary>
/// Validates outbound webhook URLs and resolved IP addresses against SSRF vectors.
/// </summary>
public sealed class WebhookUrlValidator : IWebhookUrlValidator
{
    private static readonly string[] BlockedHosts =
    [
        "localhost",
        "ip6-localhost",
        "ip6-loopback",
        "metadata.google.internal"
    ];

    public bool TryValidateUrl(string url, bool requireHttps, out string? failureReason)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            failureReason = "Webhook URL is required.";
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            failureReason = "Webhook URL must be a valid absolute URI.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(uri.UserInfo))
        {
            failureReason = "Webhook URL must not contain embedded credentials.";
            return false;
        }

        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var isHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);

        if (requireHttps && !isHttps)
        {
            failureReason = "Webhook URL must use HTTPS.";
            return false;
        }

        if (!isHttps && !isHttp)
        {
            failureReason = "Webhook URL scheme must be HTTPS (or HTTP only when explicitly enabled in development).";
            return false;
        }

        var port = uri.Port;
        if (isHttps && port != 443 && port != 8443)
        {
            failureReason = "HTTPS webhook URL port must be 443 or 8443.";
            return false;
        }

        if (isHttp && port != 80 && port != 8080)
        {
            failureReason = "HTTP webhook URL port must be 80 or 8080.";
            return false;
        }

        var host = uri.DnsSafeHost.Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(host))
        {
            failureReason = "Webhook URL host is invalid.";
            return false;
        }

        if (BlockedHosts.Contains(host, StringComparer.Ordinal) ||
            host.EndsWith(".localhost", StringComparison.Ordinal) ||
            host.EndsWith(".local", StringComparison.Ordinal) ||
            host.EndsWith(".internal", StringComparison.Ordinal))
        {
            failureReason = $"Webhook host '{host}' is blocked by SSRF policy.";
            return false;
        }

        if (IPAddress.TryParse(host, out var ip) && IsBlockedIpAddress(ip))
        {
            failureReason = $"Webhook IP address '{ip}' is in a blocked private, loopback, link-local, or reserved range.";
            return false;
        }

        failureReason = null;
        return true;
    }

    public bool IsBlockedIpAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            var b0 = bytes[0];
            var b1 = bytes[1];
            var b2 = bytes[2];

            // 0.0.0.0/8 ("this network")
            if (b0 == 0) return true;
            // 10.0.0.0/8 (private)
            if (b0 == 10) return true;
            // 100.64.0.0/10 (CGNAT / shared address space)
            if (b0 == 100 && b1 >= 64 && b1 <= 127) return true;
            // 127.0.0.0/8 (loopback)
            if (b0 == 127) return true;
            // 169.254.0.0/16 (link-local / cloud metadata)
            if (b0 == 169 && b1 == 254) return true;
            // 172.16.0.0/12 (private)
            if (b0 == 172 && b1 >= 16 && b1 <= 31) return true;
            // 192.0.0.0/24 & 192.0.2.0/24 (IETF / TEST-NET-1)
            if (b0 == 192 && b1 == 0 && (b2 == 0 || b2 == 2)) return true;
            // 192.168.0.0/16 (private)
            if (b0 == 192 && b1 == 168) return true;
            // 198.18.0.0/15 (benchmark)
            if (b0 == 198 && (b1 == 18 || b1 == 19)) return true;
            // 198.51.100.0/24 (TEST-NET-2)
            if (b0 == 198 && b1 == 51 && b2 == 100) return true;
            // 203.0.113.0/24 (TEST-NET-3)
            if (b0 == 203 && b1 == 0 && b2 == 113) return true;
            // 224.0.0.0/4 (multicast) & 240.0.0.0/4 (reserved / broadcast)
            if (b0 >= 224) return true;

            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6None) || address.Equals(IPAddress.IPv6Any))
            {
                return true;
            }

            if (address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal)
            {
                return true;
            }

            var bytes = address.GetAddressBytes();
            // fc00::/7 (Unique Local Address)
            if ((bytes[0] & 0xFE) == 0xFC)
            {
                return true;
            }

            // 2001:db8::/32 (Documentation) & 2001:0000::/32 (Teredo tunneling)
            if (bytes[0] == 0x20 && bytes[1] == 0x01 &&
                ((bytes[2] == 0x0D && bytes[3] == 0xB8) || (bytes[2] == 0x00 && bytes[3] == 0x00)))
            {
                return true;
            }

            // 2002::/16 (6to4 tunneling; validate embedded IPv4 bytes [2..5] and block all 6to4 private targets)
            if (bytes[0] == 0x20 && bytes[1] == 0x02)
            {
                var embeddedIpv4 = new IPAddress(bytes.AsSpan(2, 4));
                if (IsBlockedIpAddress(embeddedIpv4))
                {
                    return true;
                }
            }

            // 64:ff9b::/96 & 64:ff9b:1::/48 (NAT64 / IPv4-IPv6 translation)
            if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xFF && bytes[3] == 0x9B)
            {
                return true;
            }

            return false;
        }

        return true;
    }
}
