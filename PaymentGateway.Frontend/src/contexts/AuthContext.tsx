import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from 'react';
import {
  authService,
  type AuthenticatedUser,
  type BackendRole,
} from '../services/api/authService';
import { configureApiAuth, readCookieValue } from '../services/api/axiosInstance';
import type { AuthTokenResponseDto, CurrentAdminUserDto } from '../types/auth';
import type { AuthenticatedMerchantProfileDto } from '../types/gateway';

export interface PendingMfaChallengeState {
  challengeToken: string;
  expiresAtUtc: string | null;
  email: string;
}

interface AuthContextValue {
  user: AuthenticatedUser | null;
  adminUser: CurrentAdminUserDto | null;
  isAuthenticated: boolean;
  isLoading: boolean;
  isAdmin: boolean;
  isMerchant: boolean;
  merchantProfile: AuthenticatedMerchantProfileDto | null;
  authNotice: string | null;
  pendingMfaChallenge: PendingMfaChallengeState | null;
  mfaEnrollmentRequired: boolean;
  hasRole: (role: BackendRole) => boolean;
  hasPermission: (permission: string) => boolean;
  hasScope: (scope: string) => boolean;
  loginWithPassword: (email: string, password: string) => Promise<CurrentAdminUserDto>;
  submitAdminPasswordLogin: (email: string, password: string) => Promise<AuthTokenResponseDto>;
  verifyMfaChallenge: (challengeToken: string, code: string, isRecoveryCode?: boolean) => Promise<CurrentAdminUserDto>;
  clearPendingMfaChallenge: () => void;
  loginAdmin: (adminKey: string) => Promise<void>;
  loginMerchant: (merchantApiKey: string) => Promise<void>;
  restoreSession: () => Promise<void>;
  logout: () => Promise<void>;
  clearNotice: () => void;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  // All access tokens, CSRF tokens, provisioning keys, and merchant keys stay strictly in React memory.
  const [adminJwt, setAdminJwt] = useState<string | null>(null);
  const [csrfToken, setCsrfToken] = useState<string | null>(null);
  const [adminUser, setAdminUser] = useState<CurrentAdminUserDto | null>(null);
  const [adminKey, setAdminKey] = useState<string | null>(null);
  const [merchantKey, setMerchantKey] = useState<string | null>(null);
  const [merchantProfile, setMerchantProfile] = useState<AuthenticatedMerchantProfileDto | null>(null);
  const [isLoading, setIsLoading] = useState(() => Boolean(readCookieValue('pg_csrf_token')));
  const [authNotice, setAuthNotice] = useState<string | null>(null);
  const [pendingMfaChallenge, setPendingMfaChallenge] = useState<PendingMfaChallengeState | null>(null);
  const [mfaEnrollmentRequired, setMfaEnrollmentRequired] = useState(false);

  const adminJwtRef = useRef<string | null>(null);
  const csrfTokenRef = useRef<string | null>(null);
  const adminKeyRef = useRef<string | null>(null);
  const merchantKeyRef = useRef<string | null>(null);
  const refreshInFlightRef = useRef<Promise<string | null> | null>(null);

  adminJwtRef.current = adminJwt;
  csrfTokenRef.current = csrfToken;
  adminKeyRef.current = adminKey;
  merchantKeyRef.current = merchantKey;

  const clearAdminSession = useCallback(() => {
    adminJwtRef.current = null;
    csrfTokenRef.current = null;
    adminKeyRef.current = null;
    setAdminJwt(null);
    setCsrfToken(null);
    setAdminUser(null);
    setAdminKey(null);
  }, []);

  const refreshAdminJwt = useCallback(async (): Promise<string | null> => {
    if (refreshInFlightRef.current) {
      return refreshInFlightRef.current;
    }

    const promise = (async () => {
      try {
        const res = await authService.refreshSession(csrfTokenRef.current);
        adminJwtRef.current = res.accessToken;
        csrfTokenRef.current = res.csrfToken ?? null;
        setAdminJwt(res.accessToken);
        setCsrfToken(res.csrfToken ?? null);
        setAdminUser(res.user);
        return res.accessToken;
      } catch {
        clearAdminSession();
        return null;
      } finally {
        refreshInFlightRef.current = null;
      }
    })();

    refreshInFlightRef.current = promise;
    return promise;
  }, [clearAdminSession]);

  const handleUnauthorized = useCallback(
    (_status: number, url?: string) => {
      if (url?.includes('/api/v1/admin') || url?.includes('/api/v1/auth')) {
        clearAdminSession();
        setAuthNotice('Admin session expired or rejected (401). Please sign in again.');
      } else if (url && !url.startsWith('/health') && !url.includes('/api/v1/system')) {
        merchantKeyRef.current = null;
        setMerchantKey(null);
        setMerchantProfile(null);
        setAuthNotice('Merchant API credential was rejected, expired, or revoked (401).');
      }
    },
    [clearAdminSession],
  );

  const handleForbidden = useCallback((_status: number, _url?: string, detail?: string) => {
    setAuthNotice(
      detail || 'Permission denied (403). Your authenticated role lacks required backend permissions.',
    );
  }, []);

  useEffect(() => {
    configureApiAuth({
      getAdminJwt: () => adminJwtRef.current,
      getCsrfToken: () => csrfTokenRef.current,
      getAdminKey: () => adminKeyRef.current,
      getMerchantKey: () => merchantKeyRef.current,
      refreshAdminJwt,
      onUnauthorized: handleUnauthorized,
      onForbidden: handleForbidden,
    });
  }, [refreshAdminJwt, handleUnauthorized, handleForbidden]);

  const restoreSession = useCallback(async () => {
    if (!adminKeyRef.current && !merchantKeyRef.current && !readCookieValue('pg_csrf_token')) {
      setIsLoading(false);
      return;
    }

    setIsLoading(true);
    try {
      const restored = await authService.checkSessionRestorationSupported(
        adminKeyRef.current,
        merchantKeyRef.current,
      );
      if (restored.restoredAdminJwt) {
        adminJwtRef.current = restored.restoredAdminJwt.accessToken;
        csrfTokenRef.current = restored.restoredAdminJwt.csrfToken ?? null;
        setAdminJwt(restored.restoredAdminJwt.accessToken);
        setCsrfToken(restored.restoredAdminJwt.csrfToken ?? null);
        setAdminUser(restored.restoredAdminJwt.user);
      }
      if (restored.restoredMerchant) {
        setMerchantProfile(restored.restoredMerchant);
      }
    } catch {
      clearAdminSession();
      merchantKeyRef.current = null;
      setMerchantKey(null);
      setMerchantProfile(null);
    } finally {
      setIsLoading(false);
    }
  }, [clearAdminSession]);

  useEffect(() => {
    void restoreSession();
  }, [restoreSession]);

  const submitAdminPasswordLogin = useCallback(async (email: string, password: string): Promise<AuthTokenResponseDto> => {
    setIsLoading(true);
    try {
      const res = await authService.loginWithPassword({ email, password });

      if (res.requiresMfa && res.mfaChallengeToken) {
        adminJwtRef.current = null;
        csrfTokenRef.current = null;
        adminKeyRef.current = null;
        setAdminKey(null);
        setAdminJwt(null);
        setCsrfToken(null);
        setAdminUser(null);
        setMfaEnrollmentRequired(false);
        setPendingMfaChallenge({
          challengeToken: res.mfaChallengeToken,
          expiresAtUtc: res.challengeExpiresAtUtc ?? null,
          email: res.user.email,
        });
        setAuthNotice(null);
        return res;
      }

      adminKeyRef.current = null;
      setAdminKey(null);
      adminJwtRef.current = res.accessToken;
      csrfTokenRef.current = res.csrfToken ?? null;
      setAdminJwt(res.accessToken);
      setCsrfToken(res.csrfToken ?? null);
      setAdminUser(res.user);
      setPendingMfaChallenge(null);
      setMfaEnrollmentRequired(Boolean(res.mfaEnrollmentRequired));
      setAuthNotice(null);
      return res;
    } finally {
      setIsLoading(false);
    }
  }, []);

  const loginWithPassword = useCallback(async (email: string, password: string) => {
    const res = await submitAdminPasswordLogin(email, password);
    return res.user;
  }, [submitAdminPasswordLogin]);

  const verifyMfaChallenge = useCallback(
    async (challengeToken: string, code: string, isRecoveryCode = false) => {
      setIsLoading(true);
      try {
        const res = await authService.verifyMfaChallenge({ challengeToken, code, isRecoveryCode });
        adminKeyRef.current = null;
        setAdminKey(null);
        adminJwtRef.current = res.accessToken;
        csrfTokenRef.current = res.csrfToken ?? null;
        setAdminJwt(res.accessToken);
        setCsrfToken(res.csrfToken ?? null);
        setAdminUser(res.user);
        setPendingMfaChallenge(null);
        setMfaEnrollmentRequired(false);
        setAuthNotice(null);
        return res.user;
      } finally {
        setIsLoading(false);
      }
    },
    [],
  );

  const clearPendingMfaChallenge = useCallback(() => {
    setPendingMfaChallenge(null);
  }, []);

  const loginAdmin = useCallback(async (rawAdminKey: string) => {
    setIsLoading(true);
    try {
      await authService.verifyAdminProvisioningKey(rawAdminKey);
      const trimmed = rawAdminKey.trim();
      adminJwtRef.current = null;
      csrfTokenRef.current = null;
      setAdminJwt(null);
      setCsrfToken(null);
      setAdminUser(null);
      adminKeyRef.current = trimmed;
      setAdminKey(trimmed);
      setAuthNotice(null);
    } finally {
      setIsLoading(false);
    }
  }, []);

  const loginMerchant = useCallback(async (rawMerchantKey: string) => {
    setIsLoading(true);
    try {
      const profile = await authService.verifyMerchantApiKey(rawMerchantKey);
      const trimmed = rawMerchantKey.trim();
      merchantKeyRef.current = trimmed;
      setMerchantKey(trimmed);
      setMerchantProfile(profile);
      setAuthNotice(null);
    } finally {
      setIsLoading(false);
    }
  }, []);

  const logout = useCallback(async () => {
    const activeCsrf = csrfTokenRef.current;
    const hadJwtSession = Boolean(adminJwtRef.current || adminUser);
    try {
      if (hadJwtSession) {
        await authService.logoutSession(activeCsrf);
      }
    } finally {
      clearAdminSession();
      setPendingMfaChallenge(null);
      setMfaEnrollmentRequired(false);
      merchantKeyRef.current = null;
      setMerchantKey(null);
      setMerchantProfile(null);
      setAuthNotice(null);
    }
  }, [adminUser, clearAdminSession]);

  const clearNotice = useCallback(() => setAuthNotice(null), []);

  const hasRole = useCallback(
    (role: BackendRole) => {
      if (role === 'Merchant') return Boolean(merchantProfile);
      if (adminUser) return adminUser.role === role;
      if (adminKey && role === 'Admin') return true;
      return false;
    },
    [adminKey, adminUser, merchantProfile],
  );

  const hasPermission = useCallback(
    (permission: string) => {
      if (adminUser) return adminUser.permissions.includes(permission);
      if (adminKey) return true;
      return false;
    },
    [adminKey, adminUser],
  );

  const hasScope = useCallback(
    (scope: string) => {
      if (!merchantProfile) return false;
      return merchantProfile.scopes.includes(scope);
    },
    [merchantProfile],
  );

  const user = useMemo<AuthenticatedUser | null>(() => {
    if (!adminKey && !adminUser && !merchantProfile) return null;

    const roles: BackendRole[] = [];
    if (adminUser) {
      roles.push(adminUser.role as BackendRole);
    } else if (adminKey) {
      roles.push('Admin');
    }
    if (merchantProfile) roles.push('Merchant');

    return {
      actorId: adminUser?.id ?? merchantProfile?.merchantPublicId ?? 'admin:provisioning',
      displayName: adminUser
        ? `${adminUser.fullName} (${adminUser.role})`
        : adminKey
          ? merchantProfile
            ? `Admin + ${merchantProfile.name}`
            : 'admin:provisioning'
          : (merchantProfile?.name ?? 'Merchant'),
      email: adminUser?.email,
      roles,
      permissions: adminUser?.permissions ?? [],
      scopes: merchantProfile?.scopes ?? [],
      mustChangePassword: adminUser?.mustChangePassword,
      merchantProfile,
    };
  }, [adminKey, adminUser, merchantProfile]);

  const value = useMemo<AuthContextValue>(
    () => ({
      user,
      adminUser,
      isAuthenticated: Boolean(adminKey || adminUser || merchantProfile),
      isLoading,
      isAdmin: Boolean(adminKey || adminUser),
      isMerchant: Boolean(merchantProfile),
      merchantProfile,
      authNotice,
      pendingMfaChallenge,
      mfaEnrollmentRequired,
      hasRole,
      hasPermission,
      hasScope,
      loginWithPassword,
      submitAdminPasswordLogin,
      verifyMfaChallenge,
      clearPendingMfaChallenge,
      loginAdmin,
      loginMerchant,
      restoreSession,
      logout,
      clearNotice,
    }),
    [
      user,
      adminUser,
      adminKey,
      merchantProfile,
      isLoading,
      authNotice,
      pendingMfaChallenge,
      mfaEnrollmentRequired,
      hasRole,
      hasPermission,
      hasScope,
      loginWithPassword,
      submitAdminPasswordLogin,
      verifyMfaChallenge,
      clearPendingMfaChallenge,
      loginAdmin,
      loginMerchant,
      restoreSession,
      logout,
      clearNotice,
    ],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) {
    throw new Error('useAuth must be used within an AuthProvider.');
  }
  return ctx;
}
