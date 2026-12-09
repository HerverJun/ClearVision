export type ExecutionPlcProtocol = 'MODBUS_TCP' | 'S7' | 'MC' | 'FINS';

export type ModbusFunctionCode = 'ReadCoils' | 'ReadHolding' | 'WriteSingle' | 'WriteMultiple';

export type SerialStopBitsOption = 'One' | 'OnePointFive' | 'Two';
export type SerialParityOption = 'None' | 'Odd' | 'Even';

export const EXECUTION_PLC_PROTOCOLS: readonly ExecutionPlcProtocol[] = [
  'MODBUS_TCP',
  'S7',
  'MC',
  'FINS',
];

export const S7_CPU_TYPES: readonly string[] = [
  'S71200',
  'S71500',
  'S7300',
  'S7400',
  'S7200Smart',
  'S7200',
];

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

export const MODBUS_FUNCTION_CODES: readonly ModbusFunctionCode[] = [
  'ReadCoils',
  'ReadHolding',
  'WriteSingle',
  'WriteMultiple',
];

export const SERIAL_STOP_BITS_OPTIONS: readonly SerialStopBitsOption[] = [
  'One',
  'OnePointFive',
  'Two',
];

export const SERIAL_PARITY_OPTIONS: readonly SerialParityOption[] = ['None', 'Odd', 'Even'];

export const SERIAL_BAUD_RATES: readonly number[] = [9600, 19200, 38400, 57600, 115200];

export interface PlcExecutionResourceBinding {
  address: string;
  dataType: string;
  canRead: boolean;
  canWrite: boolean;
  maxElementCount: number;
  allowedFunctionCodes: string[];
}

export interface PlcExecutionResourceProfile {
  id: string;
  enabled: boolean;
  protocol: ExecutionPlcProtocol;
  host: string;
  port: number;
  cpuType: string;
  rack: number;
  slot: number;
  unitId: number;
  bindings: PlcExecutionResourceBinding[];
}

export interface SerialExecutionResourceProfile {
  id: string;
  enabled: boolean;
  portName: string;
  baudRate: number;
  dataBits: number;
  stopBits: SerialStopBitsOption;
  parity: SerialParityOption;
}

export interface ExecutionResourcesPayload {
  plcProfiles: PlcExecutionResourceProfile[];
  serialProfiles: SerialExecutionResourceProfile[];
}

export interface ExecutionResourcesResponse {
  success?: boolean;
  message?: string;
  revision?: number;
  noOp?: boolean;
  executionResources?: ExecutionResourcesPayload;
}

export function createDefaultPlcBinding(protocol: ExecutionPlcProtocol): PlcExecutionResourceBinding {
  const isModbus = protocol === 'MODBUS_TCP';
  return {
    address: isModbus ? '0' : protocol === 'S7' ? 'DB1.DBW0' : protocol === 'MC' ? 'D100' : 'DM100',
    dataType: 'Word',
    canRead: true,
    canWrite: false,
    maxElementCount: isModbus ? 10 : 1,
    allowedFunctionCodes: isModbus ? ['ReadHolding'] : [],
  };
}

export function createDefaultPlcProfile(index: number): PlcExecutionResourceProfile {
  return {
    id: `modbus-${index + 1}`,
    enabled: true,
    protocol: 'MODBUS_TCP',
    host: '127.0.0.1',
    port: 502,
    cpuType: 'S71200',
    rack: 0,
    slot: 1,
    unitId: 1,
    bindings: [createDefaultPlcBinding('MODBUS_TCP')],
  };
}

export function createDefaultSerialProfile(index: number): SerialExecutionResourceProfile {
  return {
    id: `serial-${index + 1}`,
    enabled: true,
    portName: 'COM1',
    baudRate: 9600,
    dataBits: 8,
    stopBits: 'One',
    parity: 'None',
  };
}

function parseFiniteNumber(value: unknown, fallback: number): number {
  if (value === null || value === undefined || value === '') return fallback;
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

export function normalizeExecutionResources(raw: unknown): ExecutionResourcesPayload {
  const source = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  const rawPlc = Array.isArray(source.plcProfiles) ? source.plcProfiles : [];
  const rawSerial = Array.isArray(source.serialProfiles) ? source.serialProfiles : [];

  const plcProfiles: PlcExecutionResourceProfile[] = rawPlc
    .filter((item): item is Record<string, unknown> => Boolean(item && typeof item === 'object'))
    .map((item) => {
      const protocolRaw = String(item.protocol ?? 'MODBUS_TCP').trim().toUpperCase();
      const protocol: ExecutionPlcProtocol =
        protocolRaw === 'S7' || protocolRaw === 'MC' || protocolRaw === 'FINS'
          ? protocolRaw
          : 'MODBUS_TCP';
      const rawBindings = Array.isArray(item.bindings) ? item.bindings : [];
      return {
        id: String(item.id ?? '').trim(),
        enabled: Boolean(item.enabled),
        protocol,
        host: String(item.host ?? '').trim(),
        port: parseFiniteNumber(item.port, defaultPortForPlcProtocol(protocol)),
        cpuType: String(item.cpuType ?? 'S71200').trim() || 'S71200',
        rack: parseFiniteNumber(item.rack, 0),
        slot: parseFiniteNumber(item.slot, 1),
        unitId: parseFiniteNumber(item.unitId, 1),
        bindings: rawBindings
          .filter((b): b is Record<string, unknown> => Boolean(b && typeof b === 'object'))
          .map((b) => ({
            address: String(b.address ?? '').trim(),
            dataType: String(b.dataType ?? 'Word').trim() || 'Word',
            canRead: b.canRead !== false,
            canWrite: Boolean(b.canWrite),
            maxElementCount: parseFiniteNumber(b.maxElementCount, 1),
            allowedFunctionCodes: Array.isArray(b.allowedFunctionCodes)
              ? b.allowedFunctionCodes.map((fc) => String(fc).trim()).filter(Boolean)
              : [],
          })),
      };
    });

  const serialProfiles: SerialExecutionResourceProfile[] = rawSerial
    .filter((item): item is Record<string, unknown> => Boolean(item && typeof item === 'object'))
    .map((item) => {
      const stopBitsRaw = String(item.stopBits ?? 'One').trim();
      const parityRaw = String(item.parity ?? 'None').trim();
      return {
        id: String(item.id ?? '').trim(),
        enabled: Boolean(item.enabled),
        portName: String(item.portName ?? '').trim(),
        baudRate: parseFiniteNumber(item.baudRate, 9600),
        dataBits: parseFiniteNumber(item.dataBits, 8),
        stopBits:
          stopBitsRaw === 'OnePointFive' || stopBitsRaw === 'Two' ? stopBitsRaw : 'One',
        parity: parityRaw === 'Odd' || parityRaw === 'Even' ? parityRaw : 'None',
      };
    });

  return { plcProfiles, serialProfiles };
}

export function cloneExecutionResources(payload: ExecutionResourcesPayload): ExecutionResourcesPayload {
  return JSON.parse(JSON.stringify(payload)) as ExecutionResourcesPayload;
}
