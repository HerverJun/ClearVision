export const DEFAULT_MISSING_MATERIAL_TIMEOUT_SECONDS = 120;
export const LEGACY_MISSING_MATERIAL_TIMEOUT_SECONDS = 30;
export const MAX_STOP_ON_CONSECUTIVE_NG = 100000;
export const MAX_MISSING_MATERIAL_TIMEOUT_SECONDS = 86400;

export interface RuntimeSettingsDto {
  autoRun: boolean;
  stopOnConsecutiveNg: number;
  missingMaterialTimeoutSeconds: number;
  applyProtectionRules: boolean;
}

export interface RuntimeValidationIssue {
  field: string;
  message: string;
  code?: string;
}

export interface RuntimeDegradedInfo {
  message: string;
  configStatus: string;
  hasLastGood: boolean;
}

export interface AppSettingsResponse {
  revision?: number;
  Revision?: number;
  safeSubset?: boolean;
  degraded?: boolean;
  configStatus?: string;
  hasLastGood?: boolean;
  message?: string;
  errorCode?: string;
  runtime?: Partial<RuntimeSettingsDto>;
  Runtime?: Partial<RuntimeSettingsDto>;
  lastGood?: Partial<AppSettingsResponse> | null;
}

export interface RuntimeSettingsUpdateRequest {
  saveScope: 'runtime';
  expectedRevision: number;
  runtime: RuntimeSettingsDto;
}

export interface RuntimeSettingsUpdateResponse {
  message?: string;
  Message?: string;
  config?: AppSettingsResponse;
  Config?: AppSettingsResponse;
  revision?: number;
  Revision?: number;
  noOp?: boolean;
  errors?: RuntimeValidationIssue[];
}

export interface RuntimeSettingsSaveResult {
  settings: RuntimeSettingsDto;
  revision: number | null;
  message: string;
  noOp: boolean;
}

export function createDefaultRuntimeSettings(): RuntimeSettingsDto {
  return {
    autoRun: false,
    stopOnConsecutiveNg: 0,
    missingMaterialTimeoutSeconds: DEFAULT_MISSING_MATERIAL_TIMEOUT_SECONDS,
    applyProtectionRules: true,
  };
}

export function cloneRuntimeSettings(source: RuntimeSettingsDto): RuntimeSettingsDto {
  return {
    autoRun: source.autoRun,
    stopOnConsecutiveNg: source.stopOnConsecutiveNg,
    missingMaterialTimeoutSeconds: source.missingMaterialTimeoutSeconds,
    applyProtectionRules: source.applyProtectionRules,
  };
}

function readNum(value: unknown, fallback: number): number {
  if (value === null || value === undefined || value === '') return fallback;
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

export function normalizeRuntimeSettings(raw: unknown): RuntimeSettingsDto {
  const src = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  const applyRaw = src.applyProtectionRules ?? src.ApplyProtectionRules;
  return {
    autoRun: Boolean(src.autoRun ?? src.AutoRun ?? false),
    stopOnConsecutiveNg: readNum(src.stopOnConsecutiveNg ?? src.StopOnConsecutiveNg, 0),
    missingMaterialTimeoutSeconds: readNum(
      src.missingMaterialTimeoutSeconds ?? src.MissingMaterialTimeoutSeconds,
      DEFAULT_MISSING_MATERIAL_TIMEOUT_SECONDS
    ),
    applyProtectionRules: applyRaw === undefined ? true : Boolean(applyRaw),
  };
}

export function normalizeRuntimeValidationIssues(raw: unknown): RuntimeValidationIssue[] {
  if (!Array.isArray(raw)) return [];
  return raw
    .map((entry): RuntimeValidationIssue | null => {
      if (!entry || typeof entry !== 'object') return null;
      const item = entry as Record<string, unknown>;
      const message = String(item.message ?? item.Message ?? '').trim();
      if (!message) return null;
      const code = String(item.code ?? item.Code ?? '').trim();
      return {
        field: String(item.field ?? item.Field ?? '').trim(),
        message,
        ...(code ? { code } : {}),
      };
    })
    .filter((item): item is RuntimeValidationIssue => item !== null);
}
