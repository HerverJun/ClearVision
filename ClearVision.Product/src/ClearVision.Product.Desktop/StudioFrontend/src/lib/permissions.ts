/**
 * 与后端 ClearVisionCapabilities / ClearVisionAuthorizationPolicies 保持一致的权威能力常量。
 * 所有权限判定遵循 fail-closed 原则：仅当后端 /api/auth/me 下发的 capabilities 明确包含该能力时才放行。
 */
export const Capabilities = Object.freeze({
  PROJECT_EDIT: 'project.edit',
  INSPECTION_RESULTS_READ: 'inspection.results.read',

  STATION_SENSITIVE_READ: 'station.sensitive.read',
  STATION_COMMANDS_CREATE: 'station.commands.create',
  STATION_PACKAGES_READ: 'station.packages.read',
  STATION_PACKAGES_DEPLOY: 'station.packages.deploy',
  STATION_TEST_PACKAGES_CREATE: 'station.test-packages.create',

  SETTINGS_UPDATE: 'settings.update',
  SETTINGS_RESET: 'settings.reset',
  PLC_SETTINGS_UPDATE: 'plc.settings.update',
  PLC_MAPPINGS_UPDATE: 'plc.mappings.update',
  PLC_CONNECTION_TEST: 'plc.connection.test',
  TCP_PROFILES_UPDATE: 'tcp.profiles.update',
  TCP_CONNECTIONS_OPERATE: 'tcp.connections.operate',
  STATION_COMMUNICATION_UPDATE: 'station.communication.update',
  STATION_COMMUNICATION_TOKEN_MANAGE: 'station.communication-token.manage',
  CAMERA_BINDINGS_UPDATE: 'cameras.bindings.update',
  CAMERA_CAPTURE: 'cameras.capture',
  CAMERA_PREVIEW_OPERATE: 'cameras.preview.operate',
  TRIGGER_INPUT_OPERATE: 'trigger-input.operate',

  AI_MODELS_CREATE: 'ai.models.create',
  AI_MODELS_UPDATE: 'ai.models.update',
  AI_MODELS_DELETE: 'ai.models.delete',
  AI_MODELS_ACTIVATE: 'ai.models.activate',
  AI_MODELS_SET_DEFAULT: 'ai.models.set-default',
  AI_MODELS_TEST: 'ai.models.test',

  DATABASE_STATUS_READ: 'database.status.read',
  DATABASE_BACKUP: 'database.backup',
  DATABASE_REPAIR: 'database.repair',
  DATABASE_RESTORE: 'database.restore',
  DATABASE_CLEANUP: 'database.cleanup',

  USERS_READ: 'users.read',
  USERS_CREATE: 'users.create',
  USERS_UPDATE: 'users.update',
  USERS_DELETE: 'users.delete',
  USERS_RESET_PASSWORD: 'users.reset-password',
} as const);

export type CapabilityName = (typeof Capabilities)[keyof typeof Capabilities];

const ROLE_LABELS: Readonly<Record<string, string>> = Object.freeze({
  admin: '管理员',
  engineer: '工程师',
  operator: '操作员',
});

export function getRoleDisplayName(role?: string | null): string {
  const normalized = String(role ?? '').trim().toLowerCase();
  return ROLE_LABELS[normalized] ?? (role ? String(role) : '未知角色');
}

const PERMISSION_ERROR_MESSAGES: Readonly<Record<string, string>> = Object.freeze({
  ProjectEditPermissionRequired: '当前账号没有编辑工程的权限（需要工程师或管理员权限）',
  AdminRequired: '该操作需要管理员权限',
  EngineerOrAdminRequired: '该操作需要工程师或管理员权限',
  StationAdminRequired: '该操作需要管理员权限（工位管理）',
  HardwareOperationPermissionRequired: '当前账号没有硬件设备操作权限（需要工程师或管理员权限）',
  SensitiveConfigPermissionRequired: '读取敏感配置需要管理员权限',
  InspectionResultReadPermissionRequired: '当前账号没有查看检测结果的权限',
  AuthenticatedSessionRequired: '当前操作需要有效登录会话，请先登录',
  PermissionRequired: '当前账号缺少执行该操作的权限',
});

export function translatePermissionErrorCode(code?: string | null, fallback?: string): string {
  const normalized = String(code ?? '').trim();
  if (normalized && PERMISSION_ERROR_MESSAGES[normalized]) {
    return PERMISSION_ERROR_MESSAGES[normalized];
  }
  return fallback && fallback.trim() ? fallback.trim() : '当前账号没有执行该操作的权限';
}
