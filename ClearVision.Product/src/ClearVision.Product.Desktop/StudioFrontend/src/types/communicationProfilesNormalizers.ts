import {
  defaultPortForPlcProtocol,
  TCP_OPERATIONS,
  type CommunicationProfilesPayload,
  type ExecutionPlcProtocol,
  type McAddressMode,
  type PlcByteOrder,
  type PlcDataType,
  type PlcExecutionResourceBinding,
  type PlcExecutionResourceProfile,
  type SerialExecutionResourceProfile,
  type SerialPortDiscoveryItem,
  type TcpCommunicationProfile,
  type TcpEncoding,
  type TcpFrameMode,
  type TcpLineEnding,
  type TcpOperation,
  type TcpProfileMode,
} from './communicationProfiles';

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

function normalizeMcAddressMode(raw: unknown): McAddressMode {
  const upper = String(raw ?? '').trim().toUpperCase();
  return upper === 'IQF_OCTAL' || upper === 'IQF-OCTAL' || upper === 'IQFOCTAL' || upper === 'OCTAL'
    ? 'IqF_Octal'
    : 'Default';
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
    case 'BIT': return 'Bit';
    case 'BOOL':
    case 'BOOLEAN': return 'Bool';
    case 'BYTE': return 'Byte';
    case 'INT16':
    case 'SHORT': return 'Int16';
    case 'DWORD':
    case 'UINT':
    case 'UINT32': return 'DWord';
    case 'INT32':
    case 'INT': return 'Int32';
    case 'FLOAT':
    case 'REAL':
    case 'SINGLE': return 'Float';
    case 'LWORD':
    case 'ULONG':
    case 'UINT64': return 'LWord';
    case 'INT64':
    case 'LONG': return 'Int64';
    case 'DOUBLE':
    case 'LREAL': return 'Double';
    case 'STRING': return 'String';
    default: return 'Word';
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
    mcAddressMode: 'Default',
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
    name: String(src.name ?? '').trim() || 'TCP 连接',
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
    name: `TCP 连接 ${existingCount + 1}`,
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
        mcAddressMode: normalizeMcAddressMode(item.mcAddressMode),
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

export function normalizeSerialPortDiscoveryList(rawPorts: unknown): SerialPortDiscoveryItem[] {
  if (!Array.isArray(rawPorts)) return [];
  return rawPorts
    .map((item): SerialPortDiscoveryItem | null => {
      if (typeof item === 'string') {
        const p = item.trim();
        return p ? { portName: p, displayName: p } : null;
      }
      if (item && typeof item === 'object') {
        const rec = item as Record<string, unknown>;
        const portName = String(rec.portName ?? rec.PortName ?? '').trim();
        if (!portName) return null;
        const displayName = String(rec.displayName ?? rec.DisplayName ?? portName).trim() || portName;
        return { portName, displayName, isRecommended: Boolean(rec.isRecommended ?? rec.IsRecommended) };
      }
      return null;
    })
    .filter((item): item is SerialPortDiscoveryItem => item !== null);
}
