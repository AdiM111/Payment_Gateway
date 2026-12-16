using FluentValidation;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Domain.Enums;

namespace PaymentGateway.Application.Validators;

internal static class PasswordPolicyRules
{
    public static IRuleBuilderOptions<T, string> ApplyStrongPasswordPolicy<T>(
        this IRuleBuilder<T, string> ruleBuilder) =>
        ruleBuilder
            .NotEmpty().WithMessage("Password is required.")
            .MinimumLength(12).WithMessage("Password must be at least 12 characters long.")
            .MaximumLength(128).WithMessage("Password must not exceed 128 characters.")
            .Must(p => !string.IsNullOrEmpty(p) && p.Any(char.IsUpper))
                .WithMessage("Password must include at least one uppercase letter.")
            .Must(p => !string.IsNullOrEmpty(p) && p.Any(char.IsLower))
                .WithMessage("Password must include at least one lowercase letter.")
            .Must(p => !string.IsNullOrEmpty(p) && p.Any(char.IsDigit))
                .WithMessage("Password must include at least one digit.")
            .Must(p => !string.IsNullOrEmpty(p) && p.Any(ch => !char.IsLetterOrDigit(ch)))
                .WithMessage("Password must include at least one special character.");
}

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email is required.")
            .EmailAddress().WithMessage("A valid email address is required.")
            .MaximumLength(256);

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("Password is required.")
            .MaximumLength(128);
    }
}

public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(x => x.CurrentPassword)
            .NotEmpty().WithMessage("Current password is required.")
            .MaximumLength(128);

        RuleFor(x => x.NewPassword)
            .ApplyStrongPasswordPolicy();

        RuleFor(x => x)
            .Must(x => !string.Equals(x.CurrentPassword, x.NewPassword, StringComparison.Ordinal))
            .WithMessage("New password must differ from the current password.");
    }
}

public sealed class ForgotPasswordRequestValidator : AbstractValidator<ForgotPasswordRequest>
{
    public ForgotPasswordRequestValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email is required.")
            .EmailAddress().WithMessage("A valid email address is required.")
            .MaximumLength(256);
    }
}

public sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    public ResetPasswordRequestValidator()
    {
        RuleFor(x => x.Token)
            .NotEmpty().WithMessage("Reset token is required.")
            .MaximumLength(256);

        RuleFor(x => x.NewPassword)
            .ApplyStrongPasswordPolicy();
    }
}

public sealed class CreateAdminUserRequestValidator : AbstractValidator<CreateAdminUserRequest>
{
    public CreateAdminUserRequestValidator()
    {
        RuleFor(x => x.FullName)
            .NotEmpty().WithMessage("Full name is required.")
            .MaximumLength(150);

        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email is required.")
            .EmailAddress().WithMessage("A valid email address is required.")
            .MaximumLength(256);

        RuleFor(x => x.Password)
            .ApplyStrongPasswordPolicy();

        RuleFor(x => x.Role)
            .Must(r => !string.IsNullOrWhiteSpace(r) && Enum.TryParse<AdminRole>(r.Trim(), ignoreCase: true, out _))
            .WithMessage("Role must be SuperAdmin, Admin, Support, or ReadOnly.");
    }
}

public sealed class MfaChallengeVerifyRequestValidator : AbstractValidator<MfaChallengeVerifyRequest>
{
    public MfaChallengeVerifyRequestValidator()
    {
        RuleFor(x => x.ChallengeToken)
            .NotEmpty().WithMessage("MFA challenge token is required.")
            .MaximumLength(256);

        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("Verification code is required.")
            .MaximumLength(32);
    }
}

public sealed class ConfirmMfaEnrollmentRequestValidator : AbstractValidator<ConfirmMfaEnrollmentRequest>
{
    public ConfirmMfaEnrollmentRequestValidator()
    {
        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("6-digit authenticator code is required.")
            .Matches(@"^\d{6}$")
            .WithMessage("Authenticator code must be 6 digits.");
    }
}

public sealed class MfaReauthActionRequestValidator : AbstractValidator<MfaReauthActionRequest>
{
    public MfaReauthActionRequestValidator()
    {
        RuleFor(x => x.CurrentPassword)
            .NotEmpty().WithMessage("Current password is required.")
            .MaximumLength(128);

        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("MFA verification code is required.")
            .MaximumLength(32);
    }
}

public sealed class AdminResetUserMfaRequestValidator : AbstractValidator<AdminResetUserMfaRequest>
{
    public AdminResetUserMfaRequestValidator()
    {
        RuleFor(x => x.CurrentPassword)
            .NotEmpty().WithMessage("Administrator reauthentication password is required.")
            .MaximumLength(128);

        RuleFor(x => x.TotpCode)
            .MaximumLength(32)
            .When(x => x.TotpCode is not null);

        RuleFor(x => x.Reason)
            .MaximumLength(500)
            .When(x => x.Reason is not null);
    }
}

public sealed class UpdateAdminUserRoleRequestValidator : AbstractValidator<UpdateAdminUserRoleRequest>
{
    public UpdateAdminUserRoleRequestValidator()
    {
        RuleFor(x => x.Role)
            .Must(r => !string.IsNullOrWhiteSpace(r) && Enum.TryParse<AdminRole>(r.Trim(), ignoreCase: true, out _))
            .WithMessage("Role must be SuperAdmin, Admin, Support, or ReadOnly.");
    }
}
