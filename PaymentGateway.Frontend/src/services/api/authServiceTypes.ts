import type { AuthTokenResponseDto } from '../../types/auth';

export type {
  AdminResetUserMfaRequest,
  AdminRoleName,
  AdminUserSummaryDto,
  ChangePasswordRequest,
  ConfirmMfaEnrollmentRequest,
  CurrentAdminUserDto,
  ForgotPasswordRequest,
  LoginAdminAccountRequest,
  MfaChallengeVerifyRequest,
  MfaEnrollmentSetupDto,
  MfaReauthActionRequest,
  MfaRecoveryCodesResponseDto,
  MfaStatusDto,
  ResetPasswordRequest,
} from '../../types/auth';

export type AuthLoginResponseDtoLike = AuthTokenResponseDto;
