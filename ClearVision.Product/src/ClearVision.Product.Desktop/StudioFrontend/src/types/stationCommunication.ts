export type StationCommunicationMode = 'Disabled' | 'LocalLoopback' | 'LanController';
export type StationIngressListenMode = 'Loopback' | 'Lan';
export type StationIngressAuthMode = 'TrustedLan' | 'SharedToken';
export type StationCommunicationTokenOperation = 'reveal' | 'regenerate';

export const STATION_AUTH_MODES: readonly StationIngressAuthMode[] = [
  'TrustedLan',
  'SharedToken',
] as const;

export const STATION_AUTH_MODE_META: Readonly<
  Record<StationIngressAuthMode, { id: StationIngressAuthMode; label: string; badge: string; description: string }>
> = {
  TrustedLan: {
    id: 'TrustedLan',
    label: '局域网免密直连',
    badge: '推荐内网',
    description: '内网工站免 Token 直接连接（支持自动扫描发现），远端浏览器和管理接口仍保持隔离。',
  },
  SharedToken: {
    id: 'SharedToken',
    label: '共享口令 / Token 校验',
    badge: '口令保护',
    description: '工站接入须提供与 Studio 一致的连接口令（支持自定义短口令或 32 位随机 Token）。',
  },
};

export const STATION_COMMUNICATION_MODES: readonly StationCommunicationMode[] = [
  'Disabled',
  'LocalLoopback',
  'LanController',
] as const;

export interface StationCommunicationModeMeta {
  id: StationCommunicationMode;
  label: string;
  badge: string;
  description: string;
}

export const STATION_COMMUNICATION_MODE_META: Readonly<
  Record<StationCommunicationMode, StationCommunicationModeMeta>
> = {
  Disabled: {
    id: 'Disabled',
    label: '关闭',
    badge: '已关闭',
    description: '不开放 Studio Station 入口，本机 Station 也不主动同步。',
  },
  LocalLoopback: {
    id: 'LocalLoopback',
    label: '本机通讯',
    badge: '本机',
    description: 'Studio 仅监听 127.0.0.1，仅供本机 Station 连接。',
  },
  LanController: {
    id: 'LanController',
    label: '局域网总控',
    badge: 'LAN',
    description: 'Studio 开放局域网工站接入，支持工站自动扫描发现与直连。',
  },
};

export interface StationCommunicationTokenView { hasToken: boolean; mask: string; last4: string; }
export interface StationCommunicationPathView { studio: string; localStation: string; }
export interface StationCommunicationRestartView { studio: boolean; localStation: boolean; }
export interface StationCommunicationValidationError { field: string; message: string; }
export interface StationCommunicationTokenRequest { operation: StationCommunicationTokenOperation; }

export interface StationCommunicationRunningView {
  studioEnabled: boolean;
  studioListenMode: StationIngressListenMode | string;
  studioAuthMode: StationIngressAuthMode | string;
  studioPort: number;
  studioToken: StationCommunicationTokenView;
}

export interface StationCommunicationSettingsView {
  success: boolean;
  message: string;
  generationId: string;
  mode: StationCommunicationMode;
  authMode: StationIngressAuthMode;
  port: number;
  lanHost: string;
  lanAddresses: string[];
  localStationSyncEnabled: boolean;
  token: StationCommunicationTokenView;
  paths: StationCommunicationPathView;
  currentRunning: StationCommunicationRunningView;
  requiresRestart: StationCommunicationRestartView;
  localStationBaseUrl: string;
  remoteStationBaseUrl: string;
  localStationHubUrl: string;
  remoteStationHubUrl: string;
  diagnostics: string[];
}

export interface StationCommunicationUpdateRequest {
  mode: StationCommunicationMode;
  authMode: StationIngressAuthMode;
  port: number;
  lanHost: string;
  localStationSyncEnabled: boolean;
  sharedToken?: string;
}

export interface StationCommunicationErrorPayload {
  success?: boolean;
  message?: string;
  publicMessage?: string;
  errors?: StationCommunicationValidationError[];
  errorCode?: string;
  stage?: string;
  retryable?: boolean;
}

export interface StationCommunicationTokenResponse extends StationCommunicationErrorPayload {
  success: boolean;
  operation: StationCommunicationTokenOperation | string;
  token: string;
  tokenInfo: StationCommunicationTokenView;
  settings: StationCommunicationSettingsView | null;
  message: string;
}

export function normalizeStationCommunicationMode(value: unknown): StationCommunicationMode {
  const raw = String(value ?? '').trim().toLowerCase();
  if (raw === 'lancontroller') return 'LanController';
  if (raw === 'localloopback') return 'LocalLoopback';
  return 'Disabled';
}

export function normalizeStationIngressAuthMode(value: unknown): StationIngressAuthMode {
  const raw = String(value ?? '').trim().toLowerCase();
  if (raw === 'trustedlan' || raw === '1') return 'TrustedLan';
  return 'SharedToken';
}

export function normalizeStationCommunicationToken(raw: unknown): StationCommunicationTokenView {
  const src = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  return {
    hasToken: Boolean(src.hasToken ?? src.HasToken ?? false),
    mask: String(src.mask ?? src.Mask ?? ''),
    last4: String(src.last4 ?? src.Last4 ?? ''),
  };
}

export function createDefaultStationCommunicationSettings(): StationCommunicationSettingsView {
  return {
    success: true, message: '', generationId: '', mode: 'Disabled', authMode: 'SharedToken', port: 5000, lanHost: '',
    lanAddresses: [], localStationSyncEnabled: false,
    token: { hasToken: false, mask: '', last4: '' },
    paths: { studio: '', localStation: '' },
    currentRunning: {
      studioEnabled: false, studioListenMode: 'Loopback', studioAuthMode: 'SharedToken', studioPort: 5000,
      studioToken: { hasToken: false, mask: '', last4: '' },
    },
    requiresRestart: { studio: false, localStation: false },
    localStationBaseUrl: '', remoteStationBaseUrl: '',
    localStationHubUrl: '', remoteStationHubUrl: '', diagnostics: [],
  };
}

const readPort = (value: unknown, fallback = 5000): number => {
  const parsed = Number.parseInt(String(value ?? ''), 10);
  return Number.isFinite(parsed) ? parsed : fallback;
};

const readStringList = (value: unknown): string[] =>
  Array.isArray(value) ? value.map((item) => String(item ?? '').trim()).filter(Boolean) : [];

export function normalizeStationCommunicationSettings(raw: unknown): StationCommunicationSettingsView {
  const defaults = createDefaultStationCommunicationSettings();
  const root = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  const src = (root.settings && typeof root.settings === 'object' ? root.settings : root) as Record<string, unknown>;
  const paths = (src.paths ?? src.Paths ?? {}) as Record<string, unknown>;
  const running = (src.currentRunning ?? src.CurrentRunning ?? {}) as Record<string, unknown>;
  const restart = (src.requiresRestart ?? src.RequiresRestart ?? {}) as Record<string, unknown>;

  return {
    success: src.success === undefined ? defaults.success : Boolean(src.success),
    message: String(src.message ?? src.Message ?? ''),
    generationId: String(src.generationId ?? src.GenerationId ?? ''),
    mode: normalizeStationCommunicationMode(src.mode ?? src.Mode),
    authMode: normalizeStationIngressAuthMode(src.authMode ?? src.AuthMode),
    port: readPort(src.port ?? src.Port, defaults.port),
    lanHost: String(src.lanHost ?? src.LanHost ?? '').trim(),
    lanAddresses: readStringList(src.lanAddresses ?? src.LanAddresses),
    localStationSyncEnabled: Boolean(src.localStationSyncEnabled ?? src.LocalStationSyncEnabled ?? false),
    token: normalizeStationCommunicationToken(src.token ?? src.Token ?? src.tokenInfo),
    paths: { studio: String(paths.studio ?? paths.Studio ?? ''), localStation: String(paths.localStation ?? paths.LocalStation ?? '') },
    currentRunning: {
      studioEnabled: Boolean(running.studioEnabled ?? running.StudioEnabled ?? false),
      studioListenMode: String(running.studioListenMode ?? running.StudioListenMode ?? 'Loopback'),
      studioAuthMode: String(running.studioAuthMode ?? running.StudioAuthMode ?? 'SharedToken'),
      studioPort: readPort(running.studioPort ?? running.StudioPort, defaults.port),
      studioToken: normalizeStationCommunicationToken(running.studioToken ?? running.StudioToken),
    },
    requiresRestart: {
      studio: Boolean(restart.studio ?? restart.Studio ?? false),
      localStation: Boolean(restart.localStation ?? restart.LocalStation ?? false),
    },
    localStationBaseUrl: String(src.localStationBaseUrl ?? src.LocalStationBaseUrl ?? ''),
    remoteStationBaseUrl: String(src.remoteStationBaseUrl ?? src.RemoteStationBaseUrl ?? ''),
    localStationHubUrl: String(src.localStationHubUrl ?? src.LocalStationHubUrl ?? ''),
    remoteStationHubUrl: String(src.remoteStationHubUrl ?? src.RemoteStationHubUrl ?? ''),
    diagnostics: readStringList(src.diagnostics ?? src.Diagnostics),
  };
}

export function normalizeStationCommunicationValidationErrors(raw: unknown): StationCommunicationValidationError[] {
  if (!Array.isArray(raw)) return [];
  return raw
    .map((entry): StationCommunicationValidationError | null => {
      if (!entry || typeof entry !== 'object') return null;
      const item = entry as Record<string, unknown>;
      const message = String(item.message ?? item.Message ?? '').trim();
      return message ? { field: String(item.field ?? item.Field ?? '').trim(), message } : null;
    })
    .filter((item): item is StationCommunicationValidationError => item !== null);
}

export function toStationCommunicationDraft(settings: StationCommunicationSettingsView): StationCommunicationUpdateRequest {
  return {
    mode: settings.mode,
    authMode: settings.authMode,
    port: settings.port,
    lanHost: settings.lanHost,
    localStationSyncEnabled: settings.mode === 'Disabled' ? false : settings.localStationSyncEnabled,
  };
}
