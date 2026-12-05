export type TcpProfileMode = 'Client' | 'Server';
export type TcpEncoding = 'UTF8' | 'ASCII' | 'GBK' | 'HEX';
export type TcpFrameMode = 'Raw' | 'Line' | 'FixedLength' | 'Hex';
export type TcpLineEnding = 'None' | 'CR' | 'LF' | 'CRLF';

export const TCP_PROFILE_MODES: readonly TcpProfileMode[] = ['Client', 'Server'];
export const TCP_ENCODINGS: readonly TcpEncoding[] = ['UTF8', 'ASCII', 'GBK', 'HEX'];
export const TCP_FRAME_MODES: readonly TcpFrameMode[] = ['Raw', 'Line', 'FixedLength', 'Hex'];
export const TCP_LINE_ENDINGS: readonly TcpLineEnding[] = ['None', 'CR', 'LF', 'CRLF'];

export interface TcpCommunicationProfile {
  id: string;
  name: string;
  enabled: boolean;
  mode: TcpProfileMode;
  remoteHost: string;
  remotePort: number;
  localHost: string;
  localPort: number;
  encoding: TcpEncoding;
  frameMode: TcpFrameMode;
  fixedLength: number;
  lineEnding: TcpLineEnding;
  timeoutMs: number;
  keepAlive: boolean;
  reconnect: boolean;
  connectOnStartup: boolean;
  description: string;
}

export interface TcpCommunicationValidationIssue {
  profileId?: string;
  section?: string;
  field?: string;
  index?: number | null;
  message: string;
}

export interface TcpProfileStatus {
  profileId: string;
  mode: string;
  isConnected: boolean;
  isListening: boolean;
  localEndpoint: string | null;
  remoteEndpoint: string | null;
  connectedClients: number;
  lastError: string;
  lastConnectedAtUtc: string | null;
  lastReceivedAtUtc: string | null;
  lastSentAtUtc: string | null;
}

export interface TcpFrameLogEntry {
  id: string;
  profileId: string;
  direction: string;
  timestampUtc: string;
  byteCount: number;
  text: string;
  hex: string;
  remoteEndpoint: string | null;
}

export interface TcpProfilesResponse {
  success: boolean;
  profiles: TcpCommunicationProfile[];
  revision: number;
}

export interface TcpProfilesSaveResponse {
  success: boolean;
  message?: string;
  profiles: TcpCommunicationProfile[];
  revision: number;
  noOp?: boolean;
  errors?: TcpCommunicationValidationIssue[];
}

export interface TcpOperationResponse {
  success: boolean;
  message?: string;
  status: TcpProfileStatus | null;
  errors?: TcpCommunicationValidationIssue[];
}

export interface TcpSendRequest {
  payload: string;
  isHex?: boolean;
  waitResponse?: boolean;
  responseTimeoutMs?: number | null;
}

export interface TcpSendResponse {
  success: boolean;
  message?: string;
  response: string;
  status: TcpProfileStatus | null;
  errors?: TcpCommunicationValidationIssue[];
}

export interface TcpStatusResponse {
  success: boolean;
  status: TcpProfileStatus | null;
}

export interface TcpFramesResponse {
  success: boolean;
  frames: TcpFrameLogEntry[];
}

export interface TcpClearFramesResponse {
  success: boolean;
  message?: string;
}

function normalizeMode(raw?: string): TcpProfileMode {
  return String(raw ?? '').trim().toLowerCase() === 'server' ? 'Server' : 'Client';
}

function normalizeEncoding(raw?: string): TcpEncoding {
  const value = String(raw ?? '').trim().replace(/-/g, '').toUpperCase();
  if (value === 'ASCII' || value === 'GBK' || value === 'HEX') return value;
  return 'UTF8';
}

function normalizeFrameMode(raw?: string): TcpFrameMode {
  const value = String(raw ?? '').trim().replace(/-/g, '').toUpperCase();
  if (value === 'LINE') return 'Line';
  if (value === 'FIXEDLENGTH') return 'FixedLength';
  if (value === 'HEX') return 'Hex';
  return 'Raw';
}

function normalizeLineEnding(raw?: string): TcpLineEnding {
  const value = String(raw ?? '').trim().toUpperCase();
  if (value === 'CR' || value === 'LF' || value === 'CRLF') return value;
  return 'None';
}

function normalizePort(raw: unknown): number {
  const n = Number.parseInt(String(raw ?? ''), 10);
  if (!Number.isFinite(n) || n < 0 || n > 65535) return 0;
  return n;
}

function normalizeTimeout(raw: unknown): number {
  const n = Number.parseInt(String(raw ?? ''), 10);
  if (!Number.isFinite(n) || n <= 0) return 5000;
  return Math.min(600000, Math.max(100, n));
}

export function normalizeTcpProfile(raw?: Partial<TcpCommunicationProfile> | null): TcpCommunicationProfile {
  const src = raw ?? {};
  const id = String(src.id ?? '').trim() || `tcp_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 6)}`;
  const fixedRaw = Number.parseInt(String(src.fixedLength ?? 0), 10);
  return {
    id,
    name: String(src.name ?? '').trim() || 'TCP Profile',
    enabled: Boolean(src.enabled),
    mode: normalizeMode(src.mode),
    remoteHost: String(src.remoteHost ?? '').trim() || '127.0.0.1',
    remotePort: normalizePort(src.remotePort),
    localHost: String(src.localHost ?? '').trim() || '127.0.0.1',
    localPort: normalizePort(src.localPort),
    encoding: normalizeEncoding(src.encoding),
    frameMode: normalizeFrameMode(src.frameMode),
    fixedLength: Number.isFinite(fixedRaw) && fixedRaw > 0 ? fixedRaw : 0,
    lineEnding: normalizeLineEnding(src.lineEnding),
    timeoutMs: normalizeTimeout(src.timeoutMs),
    keepAlive: Boolean(src.keepAlive),
    reconnect: src.reconnect !== false,
    connectOnStartup: Boolean(src.connectOnStartup),
    description: String(src.description ?? '').trim(),
  };
}

export function createDefaultTcpProfile(existingCount: number): TcpCommunicationProfile {
  const id = `tcp_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 6)}`;
  return normalizeTcpProfile({
    id,
    name: `TCP Profile ${existingCount + 1}`,
    enabled: true,
    mode: 'Client',
    remoteHost: '127.0.0.1',
    remotePort: 9000,
    localHost: '127.0.0.1',
    localPort: 9001,
    encoding: 'UTF8',
    frameMode: 'Raw',
    fixedLength: 0,
    lineEnding: 'None',
    timeoutMs: 5000,
    keepAlive: false,
    reconnect: true,
    connectOnStartup: false,
    description: '',
  });
}
