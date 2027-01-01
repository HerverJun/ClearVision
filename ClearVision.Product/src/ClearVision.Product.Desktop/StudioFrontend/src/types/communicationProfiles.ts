export type ExecutionPlcProtocol = 'S7' | 'MC' | 'FINS' | 'MODBUS_TCP';
export type PlcByteOrder = 'Default' | 'ABCD' | 'BADC' | 'CDAB' | 'DCBA';
export type McAddressMode = 'Default' | 'IqF_Octal';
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

export const MC_ADDRESS_MODE_OPTIONS: ReadonlyArray<{ value: McAddressMode; label: string }> = [
  { value: 'Default', label: '标准 Q / iQ-R（X/Y 十六进制）' },
  { value: 'IqF_Octal', label: '三菱 iQ-F / FX 系列（X/Y 八进制）' },
];

export const TCP_FRAME_MODE_LABELS: Readonly<Record<TcpFrameMode, string>> = {
  Raw: '原始字节流（不分帧）',
  Line: '按行分隔',
  Delimiter: '自定义分隔符',
  FixedLength: '固定字节长度',
};

export const TCP_LINE_ENDING_LABELS: Readonly<Record<TcpLineEnding, string>> = {
  None: '无附加换行符',
  CR: '回车 (\\r)',
  LF: '换行 (\\n)',
  CRLF: '回车换行 (\\r\\n)',
};

export const SERIAL_STOP_BITS_LABELS: Readonly<Record<SerialStopBitsOption, string>> = {
  One: '1 位',
  OnePointFive: '1.5 位',
  Two: '2 位',
};

export const SERIAL_PARITY_LABELS: Readonly<Record<SerialParityOption, string>> = {
  None: '无校验',
  Odd: '奇校验',
  Even: '偶校验',
};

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
  mcAddressMode?: McAddressMode;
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
  verifiedProtocol?: boolean;
  warning?: string | null;
}

export interface SerialPortTestResult {
  success: boolean;
  profileId: string;
  portName: string;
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

export interface SerialPortDiscoveryItem {
  portName: string;
  displayName: string;
  isRecommended?: boolean;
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

export {
  createDefaultPlcBinding,
  createDefaultPlcProfile,
  normalizeTcpProfile,
  createDefaultTcpProfile,
  createDefaultSerialProfile,
  normalizeCommunicationProfiles,
  normalizeSerialPortDiscoveryList,
  cloneCommunicationProfiles,
} from './communicationProfilesNormalizers';
