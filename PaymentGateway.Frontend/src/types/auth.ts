export type AdminRoleName = 'SuperAdmin' | 'Admin' | 'Support' | 'ReadOnly';

export interface CurrentAdminUserDto {
  id: string;
  fullName: string;
  email: string;
  role: AdminRoleName | string;
  permissions: string[];
  mustChangePassword: boolean;
  isActive: boolean;
  lastLoginAtUtc: string | null;
  mfaEnabled?: boolean;
  mfaRequired?: boolean;
}

export interface AuthTokenResponseDto {
  accessToken: string | null;
  expiresAtUtc: string | null;
  csrfToken?: string | null;
  user: CurrentAdminUserDto;
  requiresMfa?: boolean;
  mfaChallengeToken?: string | null;
  challengeExpiresAtUtc?: string | null;
  mfaEnrollmentRequired?: boolean;
}

export interface MfaChallengeVerifyRequest {
  challengeToken: string;
  code: string;
  isRecoveryCode?: boolean;
}

export interface MfaStatusDto {
  mfaEnabled: boolean;
  mfaRequiredForRole: boolean;
  hasPendingEnrollment: boolean;
  pendingEnrollmentExpiresAtUtc: string | null;
  remainingRecoveryCodesCount: number;
  mfaEnabledAtUtc: string | null;
}

export interface MfaEnrollmentSetupDto {
  manualEntryKey: string;
  provisioningUri: string;
  issuer: string;
  accountEmail: string;
  expiresAtUtc: string;
}

export interface ConfirmMfaEnrollmentRequest {
  code: string;
}

export interface MfaRecoveryCodesResponseDto {
  mfaEnabled: boolean;
  recoveryCodes: string[];
}

export interface MfaReauthActionRequest {
  currentPassword: string;
  code: string;
  isRecoveryCode?: boolean;
}

export interface AdminResetUserMfaRequest {
  currentPassword: string;
  totpCode?: string;
  reason?: string;
}

export interface LoginAdminAccountRequest {
  email: string;
  password: string;
}

export interface ChangePasswordRequest {
  currentPassword: string;
  newPassword: string;
}

export interface ForgotPasswordRequest {
  email: string;
}

export interface ResetPasswordRequest {
  token: string;
  newPassword: string;
}

export interface CreateAdminUserRequest {
  fullName: string;
  email: string;
  password: string;
  role: AdminRoleName;
  mustChangePassword?: boolean;
}

export interface AdminUserSummaryDto {
  id: string;
  fullName: string;
  email: string;
  role: AdminRoleName | string;
  isActive: boolean;
  mustChangePassword: boolean;
  createdAtUtc: string;
  updatedAtUtc: string | null;
  lastLoginAtUtc: string | null;
  mfaEnabled?: boolean;
}
