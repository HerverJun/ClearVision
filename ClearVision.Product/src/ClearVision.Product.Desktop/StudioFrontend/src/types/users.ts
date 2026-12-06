export type UserRoleName = 'Admin' | 'Engineer' | 'Operator';

export const USER_ROLES: readonly UserRoleName[] = Object.freeze([
  'Admin',
  'Engineer',
  'Operator',
]);

export const USER_ROLE_LABELS: Readonly<Record<UserRoleName, string>> = Object.freeze({
  Admin: '管理员',
  Engineer: '工程师',
  Operator: '操作员',
});

export const MIN_USERNAME_LENGTH = 3;
export const MIN_PASSWORD_LENGTH = 6;
export const MAX_PASSWORD_LENGTH = 128;
export const MIN_LOGIN_FAILURE_LOCKOUT_COUNT = 1;
export const MAX_LOGIN_FAILURE_LOCKOUT_COUNT = 100;
export const LOGIN_LOCKOUT_DURATION_MINUTES = 15;

export interface UserItemDto {
  id: string;
  username: string;
  displayName: string;
  role: UserRoleName;
  isActive: boolean;
  lastLoginAt: string | null;
}

export interface CreateUserPayload {
  username: string;
  password: string;
  displayName?: string;
  role: UserRoleName;
}

export interface UpdateUserPayload {
  displayName?: string;
  role?: UserRoleName;
  isActive?: boolean;
}

export interface SecurityPolicyConfig {
  passwordMinLength: number;
  loginFailureLockoutCount: number;
  sessionTimeoutMinutes: number;
}

export interface SecurityPolicyDraft {
  passwordMinLength: number;
  loginFailureLockoutCount: number;
}

export interface SecurityValidationIssue {
  field: string;
  message: string;
  code?: string;
}

export interface SecurityPolicySaveResult {
  security: SecurityPolicyConfig;
  revision: number | null;
  message: string;
  noOp: boolean;
}

export const DEFAULT_SECURITY_POLICY: Readonly<SecurityPolicyConfig> = Object.freeze({
  passwordMinLength: 6,
  loginFailureLockoutCount: 5,
  sessionTimeoutMinutes: 30,
});

export function createDefaultSecurityPolicy(): SecurityPolicyConfig {
  return { ...DEFAULT_SECURITY_POLICY };
}

export function normalizeUserRole(raw: unknown): UserRoleName {
  const normalized = String(raw ?? '').trim().toLowerCase();
  if (normalized === 'admin') return 'Admin';
  if (normalized === 'engineer') return 'Engineer';
  if (normalized === 'operator') return 'Operator';
  return 'Operator';
}

export function getUserRoleLabel(role: unknown): string {
  return USER_ROLE_LABELS[normalizeUserRole(role)];
}

export function normalizeUserItem(raw: unknown): UserItemDto {
  const src = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  const username = String(src.username ?? '').trim();
  const displayName = String(src.displayName ?? '').trim() || username;
  const rawLastLogin = src.lastLoginAt;
  const lastLoginAt =
    typeof rawLastLogin === 'string' && rawLastLogin.trim() ? rawLastLogin.trim() : null;

  return {
    id: String(src.id ?? '').trim(),
    username,
    displayName,
    role: normalizeUserRole(src.role),
    isActive: src.isActive === undefined ? true : Boolean(src.isActive),
    lastLoginAt,
  };
}

function readInt(value: unknown, fallback: number): number {
  if (value === null || value === undefined || value === '') return fallback;
  const parsed = Number(value);
  return Number.isFinite(parsed) ? Math.trunc(parsed) : fallback;
}

export function normalizeSecurityPolicy(
  raw: unknown,
  fallback: SecurityPolicyConfig = DEFAULT_SECURITY_POLICY
): SecurityPolicyConfig {
  const src = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  return {
    passwordMinLength: readInt(src.passwordMinLength, fallback.passwordMinLength),
    loginFailureLockoutCount: readInt(
      src.loginFailureLockoutCount,
      fallback.loginFailureLockoutCount
    ),
    sessionTimeoutMinutes: readInt(src.sessionTimeoutMinutes, fallback.sessionTimeoutMinutes),
  };
}

export function normalizeSecurityValidationIssues(raw: unknown): SecurityValidationIssue[] {
  if (!Array.isArray(raw)) return [];
  return raw
    .map((entry): SecurityValidationIssue | null => {
      if (!entry || typeof entry !== 'object') return null;
      const item = entry as Record<string, unknown>;
      const message = String(item.message ?? '').trim();
      if (!message) return null;
      const code = String(item.code ?? '').trim();
      return {
        field: String(item.field ?? '').trim(),
        message,
        ...(code ? { code } : {}),
      };
    })
    .filter((item): item is SecurityValidationIssue => item !== null);
}

export function isCurrentAuthUser(
  target: Pick<UserItemDto, 'id' | 'username'> | null | undefined,
  current: { id?: string; userId?: string; username?: string } | null | undefined
): boolean {
  if (!target || !current) return false;
  const targetId = target.id.trim().toLowerCase();
  const currentId = String(current.userId ?? current.id ?? '').trim().toLowerCase();
  if (targetId && currentId && targetId === currentId) {
    return true;
  }
  const targetUsername = target.username.trim().toLowerCase();
  const currentUsername = String(current.username ?? '').trim().toLowerCase();
  return Boolean(targetUsername && currentUsername && targetUsername === currentUsername);
}
