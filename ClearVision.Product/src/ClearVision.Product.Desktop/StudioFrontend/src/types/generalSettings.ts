import type { StudioTheme } from '@/lib/theme';

export const DEFAULT_SOFTWARE_TITLE = 'ClearVision 检测站';
export const DEFAULT_GENERAL_THEME: StudioTheme = 'dark';
export const MAX_SOFTWARE_TITLE_LENGTH = 80;

export interface GeneralSettingsConfig {
  softwareTitle: string;
  theme: StudioTheme;
  autoStart: boolean;
}

export interface GeneralSettingsDraft {
  softwareTitle: string;
  theme: StudioTheme;
}

export interface GeneralSettingsResponse {
  revision?: number;
  safeSubset?: boolean;
  general?: Partial<GeneralSettingsConfig>;
  security?: { passwordMinLength?: number };
}

export interface SaveGeneralSettingsPayload {
  expectedRevision: number;
  saveScope: 'general';
  general: GeneralSettingsDraft;
}

export interface SaveGeneralSettingsResponse {
  message?: string;
  config?: GeneralSettingsResponse;
  revision?: number;
  noOp?: boolean;
}

export interface SaveGeneralSettingsResult {
  config: GeneralSettingsConfig;
  revision: number | null;
  message: string;
  noOp: boolean;
}

export interface ResetSettingsPayload {
  expectedRevision: number;
}

export interface ResetSettingsResponse {
  message?: string;
  config?: GeneralSettingsResponse;
  revision?: number;
  resetScope?: string[];
}

export interface ResetSettingsResult {
  config: GeneralSettingsConfig;
  revision: number | null;
  message: string;
  resetScope: string[];
}

export function normalizeGeneralTheme(
  raw: unknown,
  fallback: StudioTheme = DEFAULT_GENERAL_THEME
): StudioTheme {
  const normalized = String(raw ?? '').trim().toLowerCase();
  if (normalized === 'light') return 'light';
  if (normalized === 'dark') return 'dark';
  return fallback;
}

export function createDefaultGeneralSettings(): GeneralSettingsConfig {
  return {
    softwareTitle: DEFAULT_SOFTWARE_TITLE,
    theme: DEFAULT_GENERAL_THEME,
    autoStart: false,
  };
}

export function extractGeneralSettingsDraft(
  config: Pick<GeneralSettingsConfig, 'softwareTitle' | 'theme'>
): GeneralSettingsDraft {
  return {
    softwareTitle: config.softwareTitle,
    theme: config.theme,
  };
}

export function normalizeGeneralSettings(
  raw: unknown,
  fallback?: Partial<GeneralSettingsConfig>
): GeneralSettingsConfig {
  const src = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  const titleText = typeof src.softwareTitle === 'string' ? src.softwareTitle : '';
  const fallbackTitle = fallback?.softwareTitle ?? DEFAULT_SOFTWARE_TITLE;
  const fallbackTheme = fallback?.theme ?? DEFAULT_GENERAL_THEME;

  return {
    softwareTitle: titleText.trim() ? titleText : fallbackTitle,
    theme: normalizeGeneralTheme(src.theme, fallbackTheme),
    autoStart:
      src.autoStart !== undefined ? Boolean(src.autoStart) : Boolean(fallback?.autoStart ?? false),
  };
}

export function readSettingsRevision(source: unknown): number | null {
  if (!source || typeof source !== 'object') return null;
  const record = source as Record<string, unknown>;
  const raw = record.actualRevision ?? record.revision;
  if (raw === null || raw === undefined || raw === '') return null;
  const parsed = Number(raw);
  return Number.isFinite(parsed) ? parsed : null;
}
