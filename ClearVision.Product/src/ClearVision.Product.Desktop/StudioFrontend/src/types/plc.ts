export type PlcProtocol = 'S7' | 'MC' | 'FINS';

export const PLC_PROTOCOLS: readonly PlcProtocol[] = ['S7', 'MC', 'FINS'] as const;

export const PLC_DEFAULT_PORTS: Readonly<Record<PlcProtocol, number>> = {
  S7: 102,
  MC: 5002,
  FINS: 9600,
};

export const S7_CPU_TYPES = [
  'S7-1200',
  'S7-1500',
  'S7-300',
  'S7-400',
  'S7-200',
  'S7-200 Smart',
] as const;

export type S7CpuType = (typeof S7_CPU_TYPES)[number];

export const PLC_DATA_TYPES = [
  'Bool',
  'Byte',
  'Int16',
  'Int32',
  'Float',
  'Double',
  'String',
  'Word',
  'DWord',
] as const;

export type PlcMappingDataType = (typeof PLC_DATA_TYPES)[number];

export type PlcProfileKey = 's7' | 'mc' | 'fins';

export interface PlcProtocolMeta {
  id: PlcProtocol;
  label: string;
  shortLabel: string;
  description: string;
  addressExample: string;
  defaultPort: number;
}

export const PLC_PROTOCOL_META: Readonly<Record<PlcProtocol, PlcProtocolMeta>> = {
  S7: {
    id: 'S7',
    label: '西门子 S7 (Siemens S7)',
    shortLabel: 'Siemens S7',
    description: '适用于 S7-1200 / S7-1500 / S7-300 / S7-400 / S7-200 Smart 系列 PLC。',
    addressExample: '如 DB1.DBX0.0 / MW100 / DB1.DBD4',
    defaultPort: PLC_DEFAULT_PORTS.S7,
  },
  MC: {
    id: 'MC',
    label: '三菱 MC (Mitsubishi MC)',
    shortLabel: 'Mitsubishi MC',
    description: '适用于三菱 FX / Q / iQ-R 系列 PLC（MC 协议 TCP）。',
    addressExample: '如 D100 / X10 / M200',
    defaultPort: PLC_DEFAULT_PORTS.MC,
  },
  FINS: {
    id: 'FINS',
    label: '欧姆龙 FINS (Omron FINS)',
    shortLabel: 'Omron FINS',
    description: '适用于欧姆龙 CP / CJ / NJ / NX 系列 PLC（FINS/TCP）。',
    addressExample: '如 DM100 / CIO10.3 / W0.0',
    defaultPort: PLC_DEFAULT_PORTS.FINS,
  },
};

export interface PlcAddressMapping {
  name: string;
  address: string;
  dataType: PlcMappingDataType | string;
  description: string;
  canWrite: boolean;
}

export interface PlcCommunicationProfile {
  ipAddress: string;
  port: number;
  mappings: PlcAddressMapping[];
}

export interface S7CommunicationProfile extends PlcCommunicationProfile {
  cpuType: string;
  rack: number;
  slot: number;
}

export interface PlcCommunicationConfig {
  activeProtocol: PlcProtocol;
  heartbeatIntervalMs: number;
  s7: S7CommunicationProfile;
  mc: PlcCommunicationProfile;
  fins: PlcCommunicationProfile;
}

export interface PlcValidationIssue {
  protocol: PlcProtocol;
  section: 'connection' | 'mapping' | string;
  field: string;
  index: number | null;
  message: string;
}

export interface PlcSettingsResponse {
  success?: boolean;
  message?: string;
  settings?: Partial<PlcCommunicationConfig>;
  revision?: number;
  noOp?: boolean;
  errors?: PlcValidationIssue[];
}

export interface PlcSettingsUpdateRequest extends PlcCommunicationConfig {
  expectedRevision: number;
}

export interface PlcTestConnectionRequest {
  profileId: string;
}

export interface PlcTestConnectionResponse {
  success: boolean;
  message: string;
  protocol: PlcProtocol | string;
}

export type PlcConnectionStatus = 'idle' | 'testing' | 'connected' | 'failed';

export interface PlcConnectionTestResult {
  profileId: string;
  protocol: PlcProtocol;
  success: boolean;
  message: string;
  durationMs: number;
  testedAt: string;
}

export function normalizePlcProtocol(value?: string | null): PlcProtocol {
  const raw = String(value ?? '').trim().toUpperCase();
  if (raw === 'MC' || raw === 'MITSUBISHIMC') return 'MC';
  if (raw === 'FINS' || raw === 'OMRONFINS') return 'FINS';
  return 'S7';
}

export function getPlcProfileKey(protocol: PlcProtocol): PlcProfileKey {
  if (protocol === 'MC') return 'mc';
  if (protocol === 'FINS') return 'fins';
  return 's7';
}

export function createEmptyPlcMapping(): PlcAddressMapping {
  return {
    name: '',
    address: '',
    dataType: 'Bool',
    description: '',
    canWrite: false,
  };
}

export function createDefaultPlcConfig(): PlcCommunicationConfig {
  return {
    activeProtocol: 'S7',
    heartbeatIntervalMs: 1000,
    s7: {
      ipAddress: '',
      port: PLC_DEFAULT_PORTS.S7,
      cpuType: 'S7-1200',
      rack: 0,
      slot: 1,
      mappings: [],
    },
    mc: {
      ipAddress: '',
      port: PLC_DEFAULT_PORTS.MC,
      mappings: [],
    },
    fins: {
      ipAddress: '',
      port: PLC_DEFAULT_PORTS.FINS,
      mappings: [],
    },
  };
}

function readNum(value: unknown, fallback: number): number {
  if (value === null || value === undefined || value === '') return fallback;
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

function normalizeMapping(raw: unknown): PlcAddressMapping {
  const item = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  return {
    name: String(item.name ?? item.Name ?? ''),
    address: String(item.address ?? item.Address ?? ''),
    dataType: String(item.dataType ?? item.DataType ?? 'Bool').trim() || 'Bool',
    description: String(item.description ?? item.Description ?? ''),
    canWrite: Boolean(item.canWrite ?? item.CanWrite ?? false),
  };
}

function normalizeProfile(raw: unknown, defaultPort: number): PlcCommunicationProfile {
  const src = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  const rawPort = readNum(src.port ?? src.Port, defaultPort);
  const rawMappings = src.mappings ?? src.Mappings;
  return {
    ipAddress: String(src.ipAddress ?? src.IpAddress ?? '').trim(),
    port: rawPort === 0 ? defaultPort : rawPort,
    mappings: Array.isArray(rawMappings) ? rawMappings.map(normalizeMapping) : [],
  };
}

export function normalizePlcConfig(raw: unknown): PlcCommunicationConfig {
  const src = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  const heartbeat = readNum(src.heartbeatIntervalMs ?? src.HeartbeatIntervalMs, 1000);
  const s7Src = ((src.s7 ?? src.S7) && typeof (src.s7 ?? src.S7) === 'object'
    ? (src.s7 ?? src.S7)
    : {}) as Record<string, unknown>;
  const baseS7 = normalizeProfile(s7Src, PLC_DEFAULT_PORTS.S7);
  return {
    activeProtocol: normalizePlcProtocol(
      String(src.activeProtocol ?? src.ActiveProtocol ?? src.protocol ?? src.Protocol ?? 'S7')
    ),
    heartbeatIntervalMs: heartbeat > 0 ? heartbeat : 1000,
    s7: {
      ...baseS7,
      cpuType: String(s7Src.cpuType ?? s7Src.CpuType ?? 'S7-1200').trim() || 'S7-1200',
      rack: readNum(s7Src.rack ?? s7Src.Rack, 0),
      slot: readNum(s7Src.slot ?? s7Src.Slot, 1),
    },
    mc: normalizeProfile(src.mc ?? src.Mc ?? src.MC, PLC_DEFAULT_PORTS.MC),
    fins: normalizeProfile(src.fins ?? src.Fins ?? src.FINS, PLC_DEFAULT_PORTS.FINS),
  };
}

export function clonePlcConfig(source: PlcCommunicationConfig): PlcCommunicationConfig {
  return {
    activeProtocol: source.activeProtocol,
    heartbeatIntervalMs: source.heartbeatIntervalMs,
    s7: { ...source.s7, mappings: source.s7.mappings.map((item) => ({ ...item })) },
    mc: { ...source.mc, mappings: source.mc.mappings.map((item) => ({ ...item })) },
    fins: { ...source.fins, mappings: source.fins.mappings.map((item) => ({ ...item })) },
  };
}

export function sanitizePlcMappingsForSave(mappings: PlcAddressMapping[]): PlcAddressMapping[] {
  return mappings
    .map((item) => ({
      name: item.name.trim(),
      address: item.address.trim(),
      dataType: item.dataType.trim() || 'Bool',
      description: item.description.trim(),
      canWrite: Boolean(item.canWrite),
    }))
    .filter((item) => item.name.length > 0 || item.address.length > 0 || item.description.length > 0);
}

export function normalizePlcValidationIssues(
  raw: unknown,
  fallbackProtocol: PlcProtocol
): PlcValidationIssue[] {
  if (!Array.isArray(raw)) return [];
  return raw
    .map((entry): PlcValidationIssue | null => {
      if (!entry || typeof entry !== 'object') return null;
      const item = entry as Record<string, unknown>;
      const rawIndex = item.index ?? item.Index;
      const parsedIndex =
        rawIndex === null || rawIndex === undefined || rawIndex === '' ? null : Number(rawIndex);
      const message = String(item.message ?? item.Message ?? '').trim();
      if (!message) return null;
      return {
        protocol: normalizePlcProtocol(String(item.protocol ?? item.Protocol ?? fallbackProtocol)),
        section: String(item.section ?? item.Section ?? ''),
        field: String(item.field ?? item.Field ?? ''),
        index: parsedIndex !== null && Number.isInteger(parsedIndex) ? parsedIndex : null,
        message,
      };
    })
    .filter((item): item is PlcValidationIssue => item !== null);
}

export function deriveSavedPlcProfileIds(cfg: PlcCommunicationConfig): PlcProtocol[] {
  return PLC_PROTOCOLS.filter((protocol) => {
    const profile = cfg[getPlcProfileKey(protocol)];
    const validIp = profile.ipAddress.trim().length > 0;
    const validPort = Number.isInteger(profile.port) && profile.port >= 1 && profile.port <= 65535;
    if (!validIp || !validPort) return false;
    if (protocol === 'S7') {
      const { cpuType, rack, slot } = cfg.s7;
      return (
        cpuType.trim().length > 0 &&
        Number.isInteger(rack) &&
        rack >= 0 &&
        rack <= 15 &&
        Number.isInteger(slot) &&
        slot >= 0 &&
        slot <= 15
      );
    }
    return true;
  });
}
