using System.Text;
using FluentValidation;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Application.Validators;

internal sealed class MerchantWriteRequestValidator : AbstractValidator<IMerchantWriteRequest>
{
    public MerchantWriteRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Merchant name is required.")
            .MaximumLength(200).WithMessage("Merchant name must not exceed 200 characters.");

        RuleFor(x => x.AllowedCurrencies)
            .NotEmpty().WithMessage("At least one ISO 4217 currency is required.");

        RuleForEach(x => x.AllowedCurrencies)
            .Must(Currency.IsSupported)
            .WithMessage("'{PropertyValue}' is not a supported ISO 4217 currency code.");

        RuleFor(x => x.DefaultProvider)
            .MaximumLength(64)
            .When(x => x.DefaultProvider is not null);

        RuleFor(x => x.MaxPaymentAmountMinorUnits)
            .GreaterThan(0)
            .When(x => x.MaxPaymentAmountMinorUnits.HasValue)
            .WithMessage("Merchant maximum payment amount must be positive when configured.");

        RuleFor(x => x.ContactPerson)
            .MaximumLength(150)
            .When(x => !string.IsNullOrWhiteSpace(x.ContactPerson))
            .WithMessage("Contact person must not exceed 150 characters.");

        RuleFor(x => x.Email)
            .MaximumLength(254)
            .EmailAddress()
            .When(x => !string.IsNullOrWhiteSpace(x.Email))
            .WithMessage("Email must be a valid email address.");

        RuleFor(x => x.Phone)
            .MaximumLength(32)
            .Matches(@"^\+?[0-9\s\-\(\)]{6,32}$")
            .When(x => !string.IsNullOrWhiteSpace(x.Phone))
            .WithMessage("Phone number must be 6-32 characters containing digits, spaces, hyphens, parentheses, or an optional leading '+'.");

        RuleFor(x => x.BusinessAddress)
            .MaximumLength(500)
            .When(x => !string.IsNullOrWhiteSpace(x.BusinessAddress))
            .WithMessage("Business address must not exceed 500 characters.");

        RuleFor(x => x.BusinessType)
            .MaximumLength(100)
            .When(x => !string.IsNullOrWhiteSpace(x.BusinessType))
            .WithMessage("Business type must not exceed 100 characters.");
    }
}

public sealed class CreateMerchantRequestValidator : AbstractValidator<CreateMerchantRequest>
{
    public CreateMerchantRequestValidator()
    {
        Include(new MerchantWriteRequestValidator());
    }
}

public sealed class UpdateMerchantRequestValidator : AbstractValidator<UpdateMerchantRequest>
{
    public UpdateMerchantRequestValidator()
    {
        Include(new MerchantWriteRequestValidator());
    }
}

public sealed class AdminListMerchantsQueryValidator : AbstractValidator<AdminListMerchantsQuery>
{
    private static readonly HashSet<string> AllowedSortFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "name",
        "status",
        "createdAtUtc",
        "updatedAtUtc"
    };

    private static readonly HashSet<string> AllowedDirections = new(StringComparer.OrdinalIgnoreCase)
    {
        "asc",
        "desc"
    };

    public AdminListMerchantsQueryValidator()
    {
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, PageRequestValidator.MaxPageSize)
            .WithMessage($"PageSize must be between 1 and {PageRequestValidator.MaxPageSize}.");

        RuleFor(x => x.Cursor)
            .MaximumLength(256)
            .Must(IsValidOffsetCursor)
            .When(x => !string.IsNullOrWhiteSpace(x.Cursor))
            .WithMessage("Cursor is invalid.");

        RuleFor(x => x.Search)
            .MaximumLength(128)
            .When(x => x.Search is not null);

        RuleFor(x => x.Status)
            .Must(s => Enum.TryParse<MerchantStatus>(s!.Trim(), ignoreCase: true, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Status))
            .WithMessage("Invalid merchant status filter. Allowed values: Pending, Active, Suspended, Closed.");

        RuleFor(x => x.ToUtc)
            .GreaterThanOrEqualTo(x => x.FromUtc!.Value)
            .When(x => x.FromUtc.HasValue && x.ToUtc.HasValue)
            .WithMessage("ToUtc must be greater than or equal to FromUtc.");

        RuleFor(x => x.SortBy)
            .Must(s => AllowedSortFields.Contains(s!.Trim()))
            .When(x => !string.IsNullOrWhiteSpace(x.SortBy))
            .WithMessage("SortBy must be Name, Status, CreatedAtUtc, or UpdatedAtUtc.");

        RuleFor(x => x.SortDirection)
            .Must(s => AllowedDirections.Contains(s!.Trim()))
            .When(x => !string.IsNullOrWhiteSpace(x.SortDirection))
            .WithMessage("SortDirection must be asc or desc.");
    }

    private static bool IsValidOffsetCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return true;
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var parts = decoded.Split('|');
            return parts.Length == 2 &&
                   parts[0] == "off" &&
                   int.TryParse(parts[1], out var offset) &&
                   offset >= 0;
        }
        catch
        {
            return false;
        }
    }
}

public sealed class AdminMerchantPaymentSummaryQueryValidator : AbstractValidator<AdminMerchantPaymentSummaryQuery>
{
    public AdminMerchantPaymentSummaryQueryValidator()
    {
        RuleFor(x => x.MerchantPublicId)
            .NotEmpty().WithMessage("Merchant ID is required.")
            .MaximumLength(40);

        RuleFor(x => x.ToUtc)
            .GreaterThanOrEqualTo(x => x.FromUtc!.Value)
            .When(x => x.FromUtc.HasValue && x.ToUtc.HasValue)
            .WithMessage("ToUtc must be greater than or equal to FromUtc.");
    }
}

public sealed class CreateApiCredentialRequestValidator : AbstractValidator<CreateApiCredentialRequest>
{
    public CreateApiCredentialRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Credential name is required.")
            .MaximumLength(150).WithMessage("Credential name must not exceed 150 characters.");

        RuleFor(x => x.Scopes)
            .NotEmpty().WithMessage("At least one authorization scope is required.");

        RuleForEach(x => x.Scopes)
            .Must(GatewayScopes.IsValid)
            .WithMessage("'{PropertyValue}' is not a valid gateway scope.");

        RuleFor(x => x.ExpiresAtUtc)
            .GreaterThan(_ => DateTimeOffset.UtcNow)
            .When(x => x.ExpiresAtUtc.HasValue)
            .WithMessage("Credential expiry must be in the future.");

        RuleFor(x => x.Environment)
            .Must(e => !string.IsNullOrWhiteSpace(e) &&
                (e.Trim().Equals("test", StringComparison.OrdinalIgnoreCase) ||
                 e.Trim().Equals("live", StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.Environment))
            .WithMessage("Environment must be 'Test' or 'Live'.");
    }
}

public sealed class RotateApiCredentialRequestValidator : AbstractValidator<RotateApiCredentialRequest>
{
    public RotateApiCredentialRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(150)
            .When(x => x.Name is not null);

        RuleFor(x => x.Scopes)
            .NotEmpty()
            .When(x => x.Scopes is not null);

        RuleForEach(x => x.Scopes!)
            .Must(GatewayScopes.IsValid)
            .When(x => x.Scopes is not null)
            .WithMessage("'{PropertyValue}' is not a valid gateway scope.");

        RuleFor(x => x.ExpiresAtUtc)
            .GreaterThan(_ => DateTimeOffset.UtcNow)
            .When(x => x.ExpiresAtUtc.HasValue)
            .WithMessage("Credential expiry must be in the future.");

        RuleFor(x => x.Environment)
            .Must(e => !string.IsNullOrWhiteSpace(e) &&
                (e.Trim().Equals("test", StringComparison.OrdinalIgnoreCase) ||
                 e.Trim().Equals("live", StringComparison.OrdinalIgnoreCase)))
            .When(x => !string.IsNullOrWhiteSpace(x.Environment))
            .WithMessage("Environment must be 'Test' or 'Live'.");
    }
}
