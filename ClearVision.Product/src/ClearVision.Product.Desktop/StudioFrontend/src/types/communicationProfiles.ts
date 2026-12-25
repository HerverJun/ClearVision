export type ExecutionPlcProtocol = 'S7' | 'MC' | 'FINS' | 'MODBUS_TCP';
export type PlcByteOrder = 'Default' | 'ABCD' | 'BADC' | 'CDAB' | 'DCBA';
export type PlcDataType =
  | 'Bit'
  | 'Bool'
  | 'Byte'
  | 'Word'
  | 'Int16'
  | 'DWord'
  | 'Int32'
  | 'Float'
  | 'LWord'
  | 'Int64'
  | 'Double'
  | 'String';

export type ModbusFunctionCode =
  | 'ReadCoils'
  | 'ReadDiscreteInputs'
  | 'ReadHolding'
  | 'ReadInputRegisters'
  | 'WriteSingle'
  | 'WriteMultiple';

export type TcpProfileMode = 'Client' | 'Server';
export type TcpEncoding = 'UTF8' | 'ASCII' | 'GBK' | 'HEX';
export type TcpFrameMode = 'Raw' | 'Line' | 'Delimiter' | 'FixedLength';
export type TcpLineEnding = 'None' | 'CR' | 'LF' | 'CRLF';
export type TcpOperation = 'SendAndReceive' | 'SendOnly' | 'ReceiveOnly';

export type SerialStopBitsOption = 'One' | 'OnePointFive' | 'Two';
export type SerialParityOption = 'None' | 'Odd' | 'Even';

export const PLC_PROTOCOLS: readonly ExecutionPlcProtocol[] = ['S7', 'MC', 'FINS', 'MODBUS_TCP'];
export const S7_CPU_TYPES: readonly string[] = ['S71200', 'S71500', 'S7300', 'S7400', 'S7200Smart', 'S7200'];
export const PLC_BYTE_ORDERS: readonly PlcByteOrder[] = ['Default', 'ABCD', 'BADC', 'CDAB', 'DCBA'];
export const PLC_DATA_TYPES: readonly PlcDataType[] = [
  'Bit',
  'Bool',
  'Byte',
  'Word',
  'Int16',
  'DWord',
  'Int32',
  'Float',
  'LWord',
  'Int64',
  'Double',
  'String',
];

export const MODBUS_FUNCTION_CODES: readonly ModbusFunctionCode[] = [
  'ReadCoils',
  'ReadDiscreteInputs',
  'ReadHolding',
  'ReadInputRegisters',
  'WriteSingle',
  'WriteMultiple',
];

export const TCP_ENCODINGS: readonly TcpEncoding[] = ['UTF8', 'ASCII', 'GBK', 'HEX'];
export const TCP_FRAME_MODES: readonly TcpFrameMode[] = ['Raw', 'Line', 'Delimiter', 'FixedLength'];
export const TCP_LINE_ENDINGS: readonly TcpLineEnding[] = ['None', 'CR', 'LF', 'CRLF'];
export const TCP_OPERATIONS: readonly TcpOperation[] = ['SendAndReceive', 'SendOnly', 'ReceiveOnly'];

export const SERIAL_STOP_BITS_OPTIONS: readonly SerialStopBitsOption[] = ['One', 'OnePointFive', 'Two'];
export const SERIAL_PARITY_OPTIONS: readonly SerialParityOption[] = ['None', 'Odd', 'Even'];
export const SERIAL_BAUD_RATES: readonly number[] = [9600, 19200, 38400, 57600, 115200];

export interface PlcExecutionResourceBinding {
  address: string;
  name: string;
  description: string;
  dataType: PlcDataType;
  canRead: boolean;
  canWrite: boolean;
  maxElementCount: number;
  allowedFunctionCodes: string[];
}

export interface PlcExecutionResourceProfile {
  id: string;
  name: string;
  enabled: boolean;
  protocol: ExecutionPlcProtocol;
  host: string;
  port: number;
  cpuType: string;
  rack: number;
  slot: number;
  unitId: number;
  byteOrder: PlcByteOrder;
  heartbeatAddress: string;
  heartbeatIntervalMs: number;
  description: string;
  allowSandboxLiveTest: boolean;
  bindings: PlcExecutionResourceBinding[];
}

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
  delimiter: string;
  stripDelimiter: boolean;
  fixedLength: number;
  lineEnding: TcpLineEnding;
  timeoutMs: number;
  keepAlive: boolean;
  reconnect: boolean;
  connectOnStartup: boolean;
  allowedOperations: TcpOperation[];
  sampleResponse: string;
  allowSandboxLiveTest: boolean;
  description: string;
}

export interface SerialExecutionResourceProfile {
  id: string;
  name: string;
  enabled: boolean;
  portName: string;
  baudRate: number;
  dataBits: number;
  stopBits: SerialStopBitsOption;
  parity: SerialParityOption;
}

export interface CommunicationProfilesPayload {
  plcProfiles: PlcExecutionResourceProfile[];
  tcpProfiles: TcpCommunicationProfile[];
  serialProfiles: SerialExecutionResourceProfile[];
}

export interface CommunicationValidationError {
  field?: string;
  path?: string;
  code?: string;
  message: string;
}

export interface CommunicationProfilesResponse {
  success?: boolean;
  noOp?: boolean;
  message?: string;
  revision?: number;
  plcProfiles?: PlcExecutionResourceProfile[];
  tcpProfiles?: TcpCommunicationProfile[];
  serialProfiles?: SerialExecutionResourceProfile[];
  errors?: CommunicationValidationError[];
}

export interface PlcBindingOption {
  address: string;
  name: string;
  description: string;
  dataType: string;
  canRead: boolean;
  canWrite: boolean;
  maxElementCount: number;
  allowedFunctionCodes: string[];
}

export interface CommunicationProfileOption {
  id: string;
  name: string;
  protocolOrMode: string;
  endpointSummary: string;
  enabled: boolean;
  description?: string;
  allowSandboxLiveTest?: boolean;
  allowedOperations?: string[];
  bindings?: PlcBindingOption[];
}

export interface CommunicationProfileOptionsSnapshot {
  plcProfiles: CommunicationProfileOption[];
  tcpProfiles: CommunicationProfileOption[];
  serialProfiles: CommunicationProfileOption[];
}

export interface PlcConnectionTestResult {
  success: boolean;
  profileId: string;
  protocol: string;
  message: string;
  durationMs: number;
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

export interface TcpOperationResponse {
  success: boolean;
  message?: string;
  status: TcpProfileStatus | null;
  errors?: CommunicationValidationError[];
}

export interface TcpSendRequest {
  payload: string;
  isHex?: boolean;
  waitResponse?: boolean;
}

export interface TcpSendResponse {
  success: boolean;
  message?: string;
  response: string;
  bytesReceived?: number;
  status: TcpProfileStatus | null;
  errors?: CommunicationValidationError[];
}

export interface TcpFramesResponse {
  frames: TcpFrameLogEntry[];
}

export interface TcpClearFramesResponse {
  success: boolean;
  message?: string;
}

export function defaultPortForPlcProtocol(protocol: ExecutionPlcProtocol): number {
  switch (protocol) {
    case 'S7':
      return 102;
    case 'MC':
      return 5002;
    case 'FINS':
      return 9600;
    default:
      return 502;
  }
}

export function isModbusWriteFunction(code: string): boolean {
  const upper = code.trim().toUpperCase();
  return upper === 'WRITESINGLE' || upper === 'WRITEMULTIPLE';
}

export function isLoopbackHost(host: string | null | undefined): boolean {
  let trimmed = String(host ?? '').trim().toLowerCase();
  if (!trimmed) return false;
  if (trimmed === 'localhost') return true;
  if (trimmed.startsWith('[') && trimmed.endsWith(']')) {
    trimmed = trimmed.slice(1, -1).trim();
  }
  if (trimmed === '::1' || trimmed === '0:0:0:0:0:0:0:1') return true;
  const v4 = trimmed.startsWith('::ffff:') ? trimmed.slice(7) : trimmed;
  const parts = v4.split('.');
  if (parts.length !== 4 || parts[0] !== '127') return false;
  return parts.every((seg) => /^\d{1,3}$/.test(seg) && Number(seg) <= 255);
}

function parseFiniteNumber(value: unknown, fallback: number): number {
  if (value === null || value === undefined || value === '') return fallback;
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

function normalizePlcProtocol(raw: unknown): ExecutionPlcProtocol {
  const upper = String(raw ?? '').trim().toUpperCase();
  if (upper === 'S7' || upper === 'SIEMENSS7') return 'S7';
  if (upper === 'MC' || upper === 'MITSUBISHIMC') return 'MC';
  if (upper === 'FINS' || upper === 'OMRONFINS') return 'FINS';
  return 'MODBUS_TCP';
}

function normalizeByteOrder(raw: unknown): PlcByteOrder {
  const upper = String(raw ?? '').trim().toUpperCase();
  if (upper === 'ABCD' || upper === 'BIGENDIAN') return 'ABCD';
  if (upper === 'BADC') return 'BADC';
  if (upper === 'CDAB') return 'CDAB';
  if (upper === 'DCBA' || upper === 'LITTLEENDIAN') return 'DCBA';
  return 'Default';
}

function normalizePlcDataType(raw: unknown): PlcDataType {
  const upper = String(raw ?? '').trim().toUpperCase();
  switch (upper) {
    case 'BIT':
      return 'Bit';
    case 'BOOL':
    case 'BOOLEAN':
      return 'Bool';
    case 'BYTE':
      return 'Byte';
    case 'INT16':
    case 'SHORT':
      return 'Int16';
    case 'DWORD':
    case 'UINT':
    case 'UINT32':
      return 'DWord';
    case 'INT32':
    case 'INT':
      return 'Int32';
    case 'FLOAT':
    case 'REAL':
    case 'SINGLE':
      return 'Float';
    case 'LWORD':
    case 'ULONG':
    case 'UINT64':
      return 'LWord';
    case 'INT64':
    case 'LONG':
      return 'Int64';
    case 'DOUBLE':
    case 'LREAL':
      return 'Double';
    case 'STRING':
      return 'String';
    default:
      return 'Word';
  }
}

function normalizeTcpMode(raw: unknown): TcpProfileMode {
  return String(raw ?? '').trim().toLowerCase() === 'server' ? 'Server' : 'Client';
}

function normalizeTcpEncoding(raw: unknown): TcpEncoding {
  const value = String(raw ?? '').trim().replace(/-/g, '').toUpperCase();
  if (value === 'ASCII' || value === 'GBK' || value === 'HEX') return value;
  return 'UTF8';
}

function normalizeTcpFrameMode(raw: unknown): TcpFrameMode {
  const value = String(raw ?? '').trim().replace(/-/g, '').toUpperCase();
  if (value === 'LINE') return 'Line';
  if (value === 'DELIMITER') return 'Delimiter';
  if (value === 'FIXEDLENGTH') return 'FixedLength';
  return 'Raw';
}

function normalizeTcpOperations(raw: unknown): TcpOperation[] {
  if (!Array.isArray(raw)) return [];
  const out: TcpOperation[] = [];
  for (const item of raw) {
    const candidate = String(item ?? '').trim().toLowerCase();
    const matched = TCP_OPERATIONS.find((op) => op.toLowerCase() === candidate);
    if (matched && !out.includes(matched)) out.push(matched);
  }
  return out;
}

function normalizeTcpLineEnding(raw: unknown): TcpLineEnding {
  const value = String(raw ?? '').trim().toUpperCase();
  if (value === 'CR' || value === 'LF' || value === 'CRLF') return value;
  return 'None';
}

function normalizePort(raw: unknown, fallback = 0): number {
  const n = parseFiniteNumber(raw, fallback);
  if (n < 0 || n > 65535) return fallback;
  return Math.trunc(n);
}

function normalizeTimeout(raw: unknown): number {
  const n = parseFiniteNumber(raw, 5000);
  if (n <= 0) return 5000;
  return Math.min(600000, Math.max(100, Math.trunc(n)));
}

export function createDefaultPlcBinding(protocol: ExecutionPlcProtocol): PlcExecutionResourceBinding {
  const isModbus = protocol === 'MODBUS_TCP';
  return {
    address: isModbus ? '0' : protocol === 'S7' ? 'DB1.DBW0' : protocol === 'MC' ? 'D100' : 'DM100',
    name: '',
    description: '',
    dataType: 'Word',
    canRead: true,
    canWrite: false,
    maxElementCount: isModbus ? 10 : 1,
    allowedFunctionCodes: isModbus ? ['ReadHolding'] : [],
  };
}

export function createDefaultPlcProfile(index: number): PlcExecutionResourceProfile {
  return {
    id: `plc-${index + 1}`,
    name: `PLC ${index + 1}`,
    enabled: true,
    protocol: 'MODBUS_TCP',
    host: '127.0.0.1',
    port: 502,
    cpuType: 'S71200',
    rack: 0,
    slot: 1,
    unitId: 1,
    byteOrder: 'Default',
    heartbeatAddress: '',
    heartbeatIntervalMs: 0,
    description: '',
    allowSandboxLiveTest: false,
    bindings: [createDefaultPlcBinding('MODBUS_TCP')],
  };
}

export function normalizeTcpProfile(raw?: Partial<TcpCommunicationProfile> | null): TcpCommunicationProfile {
  const src = raw ?? {};
  const id = String(src.id ?? '').trim() || `tcp_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 6)}`;
  const fixedRaw = parseFiniteNumber(src.fixedLength, 0);
  return {
    id,
    name: String(src.name ?? '').trim() || 'TCP Profile',
    enabled: src.enabled !== false,
    mode: normalizeTcpMode(src.mode),
    remoteHost: String(src.remoteHost ?? '').trim() || '127.0.0.1',
    remotePort: normalizePort(src.remotePort, 9000),
    localHost: String(src.localHost ?? '').trim() || '127.0.0.1',
    localPort: normalizePort(src.localPort, 9001),
    encoding: normalizeTcpEncoding(src.encoding),
    frameMode: normalizeTcpFrameMode(src.frameMode),
    delimiter: typeof src.delimiter === 'string' ? src.delimiter : '\\r\\n',
    stripDelimiter: src.stripDelimiter !== false,
    fixedLength: fixedRaw > 0 ? Math.trunc(fixedRaw) : 0,
    lineEnding: normalizeTcpLineEnding(src.lineEnding),
    timeoutMs: normalizeTimeout(src.timeoutMs),
    keepAlive: src.keepAlive !== false,
    reconnect: src.reconnect !== false,
    connectOnStartup: Boolean(src.connectOnStartup),
    allowedOperations: normalizeTcpOperations(src.allowedOperations),
    sampleResponse: String(src.sampleResponse ?? '').trim(),
    allowSandboxLiveTest: Boolean(src.allowSandboxLiveTest),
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
    delimiter: '\\r\\n',
    stripDelimiter: true,
    fixedLength: 0,
    lineEnding: 'None',
    timeoutMs: 5000,
    keepAlive: true,
    reconnect: true,
    connectOnStartup: false,
    allowedOperations: [],
    sampleResponse: '',
    allowSandboxLiveTest: false,
    description: '',
  });
}

export function createDefaultSerialProfile(index: number): SerialExecutionResourceProfile {
  return {
    id: `serial-${index + 1}`,
    name: `串口 ${index + 1}`,
    enabled: true,
    portName: 'COM1',
    baudRate: 9600,
    dataBits: 8,
    stopBits: 'One',
    parity: 'None',
  };
}

export function normalizeCommunicationProfiles(raw: unknown): CommunicationProfilesPayload {
  const source = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  const rawPlc = Array.isArray(source.plcProfiles) ? source.plcProfiles : [];
  const rawTcp = Array.isArray(source.tcpProfiles) ? source.tcpProfiles : [];
  const rawSerial = Array.isArray(source.serialProfiles) ? source.serialProfiles : [];

  const plcProfiles: PlcExecutionResourceProfile[] = rawPlc
    .filter((item): item is Record<string, unknown> => Boolean(item && typeof item === 'object'))
    .map((item) => {
      const protocol = normalizePlcProtocol(item.protocol);
      const id = String(item.id ?? '').trim();
      const rawBindings = Array.isArray(item.bindings) ? item.bindings : [];
      return {
        id,
        name: String(item.name ?? '').trim() || id,
        enabled: item.enabled !== false,
        protocol,
        host: String(item.host ?? '').trim(),
        port: parseFiniteNumber(item.port, defaultPortForPlcProtocol(protocol)),
        cpuType: String(item.cpuType ?? 'S71200').trim() || 'S71200',
        rack: parseFiniteNumber(item.rack, 0),
        slot: parseFiniteNumber(item.slot, 1),
        unitId: parseFiniteNumber(item.unitId, 1),
        byteOrder: normalizeByteOrder(item.byteOrder),
        heartbeatAddress: String(item.heartbeatAddress ?? '').trim(),
        heartbeatIntervalMs: Math.max(0, Math.trunc(parseFiniteNumber(item.heartbeatIntervalMs, 0))),
        description: String(item.description ?? '').trim(),
        allowSandboxLiveTest: Boolean(item.allowSandboxLiveTest),
        bindings: rawBindings
          .filter((b): b is Record<string, unknown> => Boolean(b && typeof b === 'object'))
          .map((b) => ({
            address: String(b.address ?? '').trim(),
            name: String(b.name ?? '').trim(),
            description: String(b.description ?? '').trim(),
            dataType: normalizePlcDataType(b.dataType),
            canRead: b.canRead !== false,
            canWrite: Boolean(b.canWrite),
            maxElementCount: parseFiniteNumber(b.maxElementCount, 1),
            allowedFunctionCodes: Array.isArray(b.allowedFunctionCodes)
              ? b.allowedFunctionCodes.map((fc) => String(fc).trim()).filter(Boolean)
              : [],
          })),
      };
    });

  const tcpProfiles: TcpCommunicationProfile[] = rawTcp
    .filter((item): item is Partial<TcpCommunicationProfile> => Boolean(item && typeof item === 'object'))
    .map((item) => normalizeTcpProfile(item));

  const serialProfiles: SerialExecutionResourceProfile[] = rawSerial
    .filter((item): item is Record<string, unknown> => Boolean(item && typeof item === 'object'))
    .map((item) => {
      const id = String(item.id ?? '').trim();
      const stopBitsRaw = String(item.stopBits ?? 'One').trim();
      const parityRaw = String(item.parity ?? 'None').trim();
      return {
        id,
        name: String(item.name ?? '').trim() || id,
        enabled: item.enabled !== false,
        portName: String(item.portName ?? '').trim(),
        baudRate: parseFiniteNumber(item.baudRate, 9600),
        dataBits: parseFiniteNumber(item.dataBits, 8),
        stopBits: stopBitsRaw === 'OnePointFive' || stopBitsRaw === 'Two' ? stopBitsRaw : 'One',
        parity: parityRaw === 'Odd' || parityRaw === 'Even' ? parityRaw : 'None',
      };
    });

  return { plcProfiles, tcpProfiles, serialProfiles };
}

export function cloneCommunicationProfiles(payload: CommunicationProfilesPayload): CommunicationProfilesPayload {
  return JSON.parse(JSON.stringify(payload)) as CommunicationProfilesPayload;
}
