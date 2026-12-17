using Serilog.Core;
using Serilog.Events;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Redacts sensitive credential and payment-related fields before structured log serialization.
/// </summary>
public sealed class SensitiveDataDestructuringPolicy : IDestructuringPolicy
{
    public const string RedactedValue = "[REDACTED]";

    private static readonly HashSet<string> SensitiveFieldNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "password",
        "passwd",
        "currentpassword",
        "newpassword",
        "passwordhash",
        "passwordsalt",
        "secret",
        "clientsecret",
        "keysecret",
        "razorpaykeysecret",
        "webhooksecret",
        "razorpay_signature",
        "providersignature",
        "x-razorpay-signature",
        "apikey",
        "api_key",
        "plaintextapikey",
        "plaintextkey",
        "plaintextsecret",
        "keyhash",
        "adminkey",
        "adminpassword",
        "provisioningkey",
        "merchantcredentialpepper",
        "signingsecret",
        "signingkey",
        "newsigningsecret",
        "webhooksigningsecret",
        "encryptedcurrentsecret",
        "encryptedprevioussecret",
        "token",
        "accesstoken",
        "refreshtoken",
        "csrftoken",
        "resettoken",
        "challengetoken",
        "mfachallengetoken",
        "tokenhash",
        "codehash",
        "encryptedmfasecret",
        "pendingencryptedmfasecret",
        "mfaencryptionkey",
        "manualentrykey",
        "provisioninguri",
        "recoverycode",
        "recoverycodes",
        "totpcode",
        "sendgridapikey",
        "authorization",
        "connectionstring",
        "cvv",
        "cvc",
        "pan",
        "cardnumber",
        "accountnumber",
        "encryptionkey",
        "keyid",
        "razorpaykeyid",
        "smtppassword",
        "dbpassword",
        "jwt",
        "jwtsecret",
        "bearer",
        "otpauth",
        "mfasecret",
        "securitycode",
        "cardcvv",
        "pin",
        "privatekey"
    };

    public static bool IsSensitiveKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && SensitiveFieldNames.Contains(key.Trim());

    public static string RedactConnectionStringSecrets(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var parts = input.Split(';', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var idx = parts[i].IndexOf('=', StringComparison.Ordinal);
            if (idx <= 0)
            {
                continue;
            }

            var key = parts[i][..idx].Trim();
            if (key.Equals("Password", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Pwd", StringComparison.OrdinalIgnoreCase))
            {
                parts[i] = $"{key}={RedactedValue}";
            }
        }

        return string.Join(';', parts);
    }

    public bool TryDestructure(object value, ILogEventPropertyValueFactory propertyValueFactory, out LogEventPropertyValue result)
    {
        var type = value.GetType();
        if (type.IsPrimitive || value is string || value is Guid || value is DateTime || value is DateTimeOffset)
        {
            result = null!;
            return false;
        }

        var properties = type.GetProperties()
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
            .ToArray();

        if (!properties.Any(p => IsSensitiveKey(p.Name)))
        {
            result = null!;
            return false;
        }

        var logProperties = new List<LogEventProperty>(properties.Length);
        foreach (var prop in properties)
        {
            if (IsSensitiveKey(prop.Name))
            {
                logProperties.Add(new LogEventProperty(prop.Name, new ScalarValue(RedactedValue)));
            }
            else
            {
                var propValue = prop.GetValue(value);
                logProperties.Add(new LogEventProperty(
                    prop.Name,
                    propertyValueFactory.CreatePropertyValue(propValue, destructureObjects: true)));
            }
        }

        result = new StructureValue(logProperties, type.Name);
        return true;
    }
}
