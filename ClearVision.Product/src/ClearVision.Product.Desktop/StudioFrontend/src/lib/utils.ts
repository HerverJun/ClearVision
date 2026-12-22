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
  expectedPersistenceRevision?: number | null,
  globalVariables?: Record<string, unknown> | null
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

  if (globalVariables && typeof globalVariables === 'object') {
    request.globalVariables = globalVariables;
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

export function createDraftExecutionAuthority(
  expectedProjectRevision: number | null
): {
  expectedProjectRevision: number | null;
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
