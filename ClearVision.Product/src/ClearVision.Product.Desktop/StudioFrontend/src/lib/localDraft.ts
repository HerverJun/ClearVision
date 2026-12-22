import type { AuthUser, ProjectDetail, ProjectFlowData } from '@/types/studio';

export const LOCAL_DRAFT_SCHEMA = 'clearvision.local-project-draft';
export const LOCAL_DRAFT_VERSION = 1;
export const LOCAL_DRAFT_DEBOUNCE_MS = 400;

const LOCAL_DRAFT_KEY_PREFIX = `cv_local_draft:v${LOCAL_DRAFT_VERSION}`;

export type LocalDraftUserRef = Pick<AuthUser, 'id' | 'userId' | 'username'> | null | undefined;

export interface LocalProjectDraft {
  schema: typeof LOCAL_DRAFT_SCHEMA;
  version: typeof LOCAL_DRAFT_VERSION;
  userId: string;
  projectId: string;
  projectName: string;
  timestamp: string;
  basePersistenceRevision: number | null;
  nodeCount: number;
  flow: ProjectFlowData;
  globalVariables?: Record<string, unknown> | null;
}

export interface LocalDraftStoreOptions {
  userProvider: () => LocalDraftUserRef;
  storageProvider?: () => Storage | null;
  nowProvider?: () => string;
}

export interface ProjectDraftControllerOptions extends LocalDraftStoreOptions {
  delayMs?: number;
  getProject: () => ProjectDetail | null;
  getLiveFlow: () => ProjectFlowData | null;
  getGlobalVariables?: () => Record<string, unknown> | null | undefined;
  getBaseRevision: () => number | null;
  isDirty: () => boolean;
}

function normalizeStableId(value: unknown): string | null {
  if (typeof value !== 'string') return null;
  const normalized = value.trim();
  return normalized && normalized.length <= 256 ? normalized : null;
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

function isValidTimestamp(value: unknown): value is string {
  return (
    typeof value === 'string' &&
    value.length > 0 &&
    value.length <= 128 &&
    Number.isFinite(Date.parse(value))
  );
}

function normalizeRevision(value: unknown): number | null {
  if (typeof value === 'number' && Number.isFinite(value)) return value;
  return null;
}

function defaultStorageProvider(): Storage | null {
  try {
    return globalThis.window?.localStorage ?? globalThis.localStorage ?? null;
  } catch {
    return null;
  }
}

export function resolveLocalDraftUserId(user: LocalDraftUserRef): string | null {
  return normalizeStableId(user?.userId ?? user?.id ?? user?.username ?? null);
}

export function buildLocalDraftStorageKey(
  userId: string | null | undefined,
  projectId: string | null | undefined
): string | null {
  const owner = normalizeStableId(userId);
  const project = normalizeStableId(projectId);
  if (!owner || !project) return null;
  return `${LOCAL_DRAFT_KEY_PREFIX}:${encodeURIComponent(owner)}:${encodeURIComponent(project)}`;
}

function isValidDraftPayload(
  payload: unknown,
  expectedUserId: string,
  expectedProjectId: string
): payload is Record<string, unknown> & { flow: ProjectFlowData; timestamp: string } {
  if (!isPlainObject(payload)) return false;
  return (
    payload.schema === LOCAL_DRAFT_SCHEMA &&
    payload.version === LOCAL_DRAFT_VERSION &&
    payload.userId === expectedUserId &&
    payload.projectId === expectedProjectId &&
    isPlainObject(payload.flow) &&
    isValidTimestamp(payload.timestamp)
  );
}

export function createLocalDraftStore(options: LocalDraftStoreOptions) {
  const getStorage = options.storageProvider ?? defaultStorageProvider;
  const getNow = options.nowProvider ?? (() => new Date().toISOString());

  function resolveContext(projectId: string) {
    let storage: Storage | null = null;
    try {
      const candidate = getStorage();
      if (
        candidate &&
        typeof candidate.getItem === 'function' &&
        typeof candidate.setItem === 'function' &&
        typeof candidate.removeItem === 'function'
      ) {
        storage = candidate;
      }
    } catch {
      return null;
    }

    const userId = resolveLocalDraftUserId(options.userProvider());
    const normalizedProjectId = normalizeStableId(projectId);
    const key = buildLocalDraftStorageKey(userId, normalizedProjectId);
    if (!storage || !userId || !normalizedProjectId || !key) return null;
    return { storage, userId, projectId: normalizedProjectId, key };
  }

  function read(projectId: string): LocalProjectDraft | null {
    const ctx = resolveContext(projectId);
    if (!ctx) return null;
    try {
      const raw = ctx.storage.getItem(ctx.key);
      if (!raw) return null;
      const parsed: unknown = JSON.parse(raw);
      if (!isValidDraftPayload(parsed, ctx.userId, ctx.projectId)) {
        ctx.storage.removeItem(ctx.key);
        return null;
      }
      const operators = Array.isArray(parsed.flow.operators) ? parsed.flow.operators : [];
      return {
        schema: LOCAL_DRAFT_SCHEMA,
        version: LOCAL_DRAFT_VERSION,
        userId: ctx.userId,
        projectId: ctx.projectId,
        projectName: typeof parsed.projectName === 'string' ? parsed.projectName : '',
        timestamp: parsed.timestamp,
        basePersistenceRevision: normalizeRevision(parsed.basePersistenceRevision),
        nodeCount:
          typeof parsed.nodeCount === 'number' && Number.isFinite(parsed.nodeCount)
            ? parsed.nodeCount
            : operators.length,
        flow: parsed.flow,
        ...(isPlainObject(parsed.globalVariables) ? { globalVariables: parsed.globalVariables } : {}),
      };
    } catch {
      try {
        ctx.storage.removeItem(ctx.key);
      } catch {
        // ignore cleanup failure
      }
      return null;
    }
  }

  function write(
    project: Pick<ProjectDetail, 'id' | 'name'>,
    flow: ProjectFlowData,
    basePersistenceRevision: number | null,
    globalVariables?: Record<string, unknown> | null
  ): LocalProjectDraft | null {
    const ctx = resolveContext(project.id);
    if (!ctx || !isPlainObject(flow)) return null;
    const timestamp = getNow();
    if (!isValidTimestamp(timestamp)) return null;

    const payload: LocalProjectDraft = {
      schema: LOCAL_DRAFT_SCHEMA,
      version: LOCAL_DRAFT_VERSION,
      userId: ctx.userId,
      projectId: ctx.projectId,
      projectName: typeof project.name === 'string' ? project.name : '',
      timestamp,
      basePersistenceRevision: normalizeRevision(basePersistenceRevision),
      nodeCount: Array.isArray(flow.operators) ? flow.operators.length : 0,
      flow,
      ...(isPlainObject(globalVariables) ? { globalVariables } : {}),
    };

    try {
      ctx.storage.setItem(ctx.key, JSON.stringify(payload));
      return payload;
    } catch {
      return null;
    }
  }

  function clear(projectId: string): boolean {
    const ctx = resolveContext(projectId);
    if (!ctx) return false;
    try {
      const existed = ctx.storage.getItem(ctx.key) !== null;
      ctx.storage.removeItem(ctx.key);
      return existed;
    } catch {
      return false;
    }
  }

  return { read, write, clear };
}

export function createProjectDraftController(options: ProjectDraftControllerOptions) {
  const store = createLocalDraftStore(options);
  const delayMs = options.delayMs ?? LOCAL_DRAFT_DEBOUNCE_MS;
  let timer: ReturnType<typeof setTimeout> | null = null;

  function cancel(): void {
    if (timer !== null) {
      clearTimeout(timer);
      timer = null;
    }
  }

  function scheduleWrite(): void {
    cancel();
    const scheduledProjectId = options.getProject()?.id ?? null;
    const scheduledUserId = resolveLocalDraftUserId(options.userProvider());
    if (!scheduledProjectId || !scheduledUserId) return;

    timer = setTimeout(() => {
      timer = null;
      const project = options.getProject();
      const currentUserId = resolveLocalDraftUserId(options.userProvider());
      if (
        !options.isDirty() ||
        !project ||
        project.id !== scheduledProjectId ||
        currentUserId !== scheduledUserId
      ) {
        return;
      }
      const liveFlow = options.getLiveFlow();
      if (!liveFlow) return;
      store.write(project, liveFlow, options.getBaseRevision(), options.getGlobalVariables?.() ?? null);
    }, delayMs);
  }

  function clear(projectId: string): boolean {
    cancel();
    return store.clear(projectId);
  }

  return {
    scheduleWrite,
    cancel,
    read: store.read,
    clear,
  };
}
