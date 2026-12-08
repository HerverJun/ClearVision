import { clsx, type ClassValue } from 'clsx';
import { twMerge } from 'tailwind-merge';
import type { ProjectFlowData } from '@/types/studio';

export function cn(...inputs: ClassValue[]): string {
  return twMerge(clsx(inputs));
}

export const safePanelStorage = {
  getItem(name: string): string | null {
    try {
      return typeof window !== 'undefined' && window.localStorage ? window.localStorage.getItem(name) : null;
    } catch {
      return null;
    }
  },
  setItem(name: string, value: string): void {
    try {
      if (typeof window !== 'undefined' && window.localStorage) {
        window.localStorage.setItem(name, value);
      }
    } catch {
      // ignore storage errors
    }
  },
};

export function readPersistenceRevision(source: Record<string, unknown> | null | undefined): number | null {
  if (!source) return null;
  const raw = source.persistenceRevision ?? source.PersistenceRevision;
  if (raw === null || raw === undefined || raw === '') return null;
  const parsed = Number(raw);
  return Number.isFinite(parsed) ? parsed : null;
}

function readOwnDecisionConfiguration(
  source: Record<string, unknown>
): { found: boolean; value: Record<string, unknown> | null } {
  const hasCamel = Object.prototype.hasOwnProperty.call(source, 'decisionConfiguration');
  const hasPascal = Object.prototype.hasOwnProperty.call(source, 'DecisionConfiguration');
  if (hasCamel && source.decisionConfiguration !== undefined) {
    return { found: true, value: (source.decisionConfiguration ?? null) as Record<string, unknown> | null };
  }
  if (hasPascal && source.DecisionConfiguration !== undefined) {
    return { found: true, value: (source.DecisionConfiguration ?? null) as Record<string, unknown> | null };
  }
  return { found: hasCamel || hasPascal, value: null };
}

export function toUpdateFlowRequest(
  flow: ProjectFlowData | Record<string, unknown> | null | undefined,
  expectedPersistenceRevision?: number | null
): Record<string, unknown> {
  const source = (flow ?? {}) as Record<string, unknown>;
  const operators = Array.isArray(source.operators)
    ? source.operators
    : Array.isArray(source.Operators)
      ? source.Operators
      : [];
  const connections = Array.isArray(source.connections)
    ? source.connections
    : Array.isArray(source.Connections)
      ? source.Connections
      : [];

  const request: Record<string, unknown> = {
    operators,
    connections,
    decisionConfiguration: readOwnDecisionConfiguration(source).value,
  };

  const name = source.name ?? source.Name;
  if (typeof name === 'string' && name.trim()) {
    request.name = name.trim();
  }

  if (expectedPersistenceRevision !== null && expectedPersistenceRevision !== undefined) {
    const rev = Number(expectedPersistenceRevision);
    if (Number.isFinite(rev)) {
      request.expectedPersistenceRevision = rev;
    }
  }

  return request;
}

export function formatDurationMs(ms: number | null | undefined): string {
  if (typeof ms !== 'number' || !Number.isFinite(ms)) return '--';
  if (ms < 1000) return `${Math.round(ms)} ms`;
  return `${(ms / 1000).toFixed(2)} s`;
}

export function createClientUuid(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
    const r = (Math.random() * 16) | 0;
    const v = c === 'x' ? r : (r & 0x3) | 0x8;
    return v.toString(16);
  });
}

const NETWORK_WRITE_TYPES = new Set([
  'HttpRequest',
  'TcpCommunication',
  'SerialCommunication',
  'ModbusCommunication',
  'SiemensS7Communication',
  'MitsubishiMcCommunication',
  'OmronFinsCommunication',
  'MqttPublish',
  'DatabaseWrite',
]);

const DEVICE_WRITE_TYPES = new Set([
  'CameraCalibration',
  'FisheyeCalibration',
  'StereoCalibration',
  'NPointCalibration',
  'TranslationRotationCalibration',
  'HandEyeCalibration',
  'CalibrationLoader',
  'TriggerModule',
]);

function readOperatorParameter(operator: Record<string, unknown>, name: string): unknown {
  const params = Array.isArray(operator.parameters)
    ? operator.parameters
    : Array.isArray(operator.Parameters)
      ? operator.Parameters
      : [];
  const targetLower = name.toLowerCase();
  const match = params.find((item) => {
    if (!item || typeof item !== 'object') return false;
    const rec = item as Record<string, unknown>;
    return String(rec.name ?? rec.Name ?? '').toLowerCase() === targetLower;
  }) as Record<string, unknown> | undefined;
  return match?.value ?? match?.Value ?? match?.defaultValue ?? match?.DefaultValue;
}

export function deriveExecutionCapabilities(
  flow: ProjectFlowData | Record<string, unknown> | null | undefined
): string[] {
  const capabilities = new Set<string>();
  const source = (flow ?? {}) as Record<string, unknown>;
  const operators = Array.isArray(source.operators)
    ? source.operators
    : Array.isArray(source.Operators)
      ? source.Operators
      : [];

  for (const rawOp of operators) {
    if (!rawOp || typeof rawOp !== 'object') continue;
    const op = rawOp as Record<string, unknown>;
    if ((op.isEnabled ?? op.IsEnabled) === false) continue;
    const type = String(op.type ?? op.Type ?? '');
    if (NETWORK_WRITE_TYPES.has(type)) capabilities.add('NetworkWrite');
    if (DEVICE_WRITE_TYPES.has(type)) capabilities.add('DeviceWrite');
    if (
      type === 'ImageSave' ||
      type === 'TextSave' ||
      (type === 'ResultOutput' && String(readOperatorParameter(op, 'SaveToFile')).toLowerCase() === 'true')
    ) {
      capabilities.add('FileWrite');
    }
    if (type === 'ImageAcquisition') {
      const sourceType = String(readOperatorParameter(op, 'SourceType') ?? '')
        .split('|')[0]
        .trim()
        .toLowerCase();
      if (sourceType === 'camera') {
        capabilities.add('DeviceRead');
      } else if (String(readOperatorParameter(op, 'FilePath') ?? '').trim()) {
        capabilities.add('FileRead');
      }
    }
    if (type === 'VariableWrite' || type === 'VariableIncrement') {
      capabilities.add('StateWrite');
    }
  }

  return Array.from(capabilities).sort();
}

export function createDraftExecutionAuthority(
  flow: ProjectFlowData | Record<string, unknown> | null | undefined,
  expectedProjectRevision: number | null
): {
  expectedProjectRevision: number | null;
  capabilityManifest: string[];
  confirmationId: string;
  auditId: string;
} {
  const confirmationId = createClientUuid();
  let auditId = createClientUuid();
  while (auditId === confirmationId) {
    auditId = createClientUuid();
  }
  return {
    expectedProjectRevision,
    capabilityManifest: deriveExecutionCapabilities(flow),
    confirmationId,
    auditId,
  };
}

export function mergeFlowWithBaseMetadata(
  liveFlow: ProjectFlowData | null | undefined,
  baseFlow: ProjectFlowData | null | undefined
): ProjectFlowData | null {
  if (!liveFlow) return baseFlow ?? null;
  const liveRec = liveFlow as Record<string, unknown>;
  const baseRec = (baseFlow ?? {}) as Record<string, unknown>;
  const liveDecision = readOwnDecisionConfiguration(liveRec);
  const decisionConfiguration = liveDecision.found
    ? liveDecision.value
    : readOwnDecisionConfiguration(baseRec).value;
  const name = (liveRec.name ?? liveRec.Name ?? baseRec.name ?? baseRec.Name) as string | undefined;
  return {
    ...liveFlow,
    ...(name ? { name } : {}),
    decisionConfiguration,
  };
}
