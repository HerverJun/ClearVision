import { translatePermissionErrorCode } from '@/lib/permissions';

export class ApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly details: unknown;
  readonly payload: Record<string, unknown> | null;

  constructor(
    message: string,
    options: { status?: number; code?: string; details?: unknown; payload?: Record<string, unknown> | null } = {}
  ) {
    super(message);
    this.name = 'ApiError';
    this.status = options.status ?? 0;
    this.code = options.code ?? '';
    this.details = options.details ?? null;
    this.payload = options.payload ?? null;
  }
}

export class StaleSessionError extends Error {
  constructor(message = '请求所属的登录会话已切换或失效') {
    super(message);
    this.name = 'StaleSessionError';
  }
}

export function isStaleSessionError(error: unknown): boolean {
  return error instanceof StaleSessionError;
}

export function isPersistenceConflictError(error: unknown): boolean {
  if (!(error instanceof ApiError)) return false;
  if (error.status === 409) {
    const code = error.code.toUpperCase();
    return code === 'PSV011' || code.includes('REVISION');
  }
  return false;
}

export function isProjectRunningConflictError(error: unknown): boolean {
  if (!(error instanceof ApiError)) return false;
  return error.status === 409 && error.code.toUpperCase() === 'GV031';
}

export function isDuplicateProjectNameError(error: unknown): boolean {
  if (!(error instanceof ApiError)) return false;
  return error.status === 409 && error.code.toUpperCase() === 'PSV027';
}

export function isNotFoundError(error: unknown): boolean {
  return error instanceof ApiError && error.status === 404;
}

export function describeApiError(
  error: unknown,
  fallback = '操作失败',
  options?: { notFoundMessage?: string }
): string {
  if (isPersistenceConflictError(error)) {
    return '版本冲突：内容已被他人或后台更新，当前修改未覆盖服务端内容，请刷新后核对。';
  }
  if (isDuplicateProjectNameError(error)) {
    return '已存在同名工程，请更换名称后重试。';
  }
  if (isProjectRunningConflictError(error)) {
    return '工程正在运行检测中，请先停止检测后再操作。';
  }
  if (error instanceof ApiError && error.status === 403) {
    const msg = error.message.trim();
    return msg && !/^请求失败/.test(msg) && msg.toLowerCase() !== 'forbidden'
      ? msg
      : '当前账号没有执行该操作的权限。';
  }
  if (isNotFoundError(error)) {
    const msg = error instanceof ApiError ? error.message.trim() : '';
    if (msg && !/^请求失败/.test(msg) && msg.toLowerCase() !== 'not found') {
      return msg;
    }
    return options?.notFoundMessage ?? '工程或目标资源不存在，可能已被删除。';
  }
  if (error instanceof ApiError && error.status === 0) {
    return '无法连接本地服务，请确认程序正在运行。';
  }
  if (error instanceof Error && error.message.trim()) {
    return error.message.replace(/\s*[\(（]HTTP\s*\d+[\)）]/gi, '').trim() || fallback;
  }
  return fallback;
}

const TOKEN_KEY = 'cv_auth_token';

function readStoredAuthToken(): string | null {
  try {
    return window.sessionStorage.getItem(TOKEN_KEY) || window.localStorage.getItem(TOKEN_KEY);
  } catch {
    return null;
  }
}

export function resolveApiBaseUrl(): string {
  const injected = (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__;
  if (typeof injected === 'string' && injected.trim()) {
    return injected.replace(/\/+$/, '');
  }
  const { protocol, hostname, port } = window.location;
  if (hostname === 'app.local' || protocol === 'file:') {
    try {
      const savedPort = window.localStorage.getItem('cv_api_port');
      if (savedPort) return `http://localhost:${savedPort}/api`;
    } catch {
      // ignore storage errors
    }
    return 'http://localhost:5000/api';
  }
  return `${protocol}//${hostname}:${port || '5000'}/api`;
}

export interface ApiSessionSnapshot {
  sessionEpoch: number;
  authToken: string | null;
}

interface ActiveSessionState {
  epoch: number;
  token: string | null;
  controller: AbortController;
}

let activeSession: ActiveSessionState = {
  epoch: 0,
  token: null,
  controller: new AbortController(),
};

/**
 * 同步当前活动会话代次与令牌，并立即中止上一会话所有在途受保护请求。
 */
export function syncApiSessionBinding(nextToken: string | null): number {
  const prevController = activeSession.controller;
  const nextEpoch = activeSession.epoch + 1;
  activeSession = {
    epoch: nextEpoch,
    token: nextToken && nextToken.trim() ? nextToken.trim() : null,
    controller: new AbortController(),
  };
  prevController.abort(new StaleSessionError());
  return nextEpoch;
}

export function getApiSessionEpoch(): number {
  return activeSession.epoch;
}

export function getApiSessionSignal(): AbortSignal {
  return activeSession.controller.signal;
}

export function getApiAuthToken(): string | null {
  return activeSession.token ?? readStoredAuthToken();
}

export function captureApiSessionSnapshot(): ApiSessionSnapshot {
  return {
    sessionEpoch: activeSession.epoch,
    authToken: getApiAuthToken(),
  };
}

export interface UnauthorizedEventContext {
  status: number;
  path: string;
  sessionEpoch: number;
  notice?: string;
}

type UnauthorizedListener = (context: UnauthorizedEventContext) => void;
let unauthorizedHandler: UnauthorizedListener | null = null;

export function setUnauthorizedHandler(handler: UnauthorizedListener | null): void {
  unauthorizedHandler = handler;
}

export function notifyUnauthorized(context: UnauthorizedEventContext): void {
  unauthorizedHandler?.(context);
}

export interface RequestOptions {
  signal?: AbortSignal;
  skipAuth?: boolean;
  headers?: Record<string, string>;
  /** 显式锁定发起时的会话代次（例如多步保存链、登录后的 /auth/me 水合） */
  sessionEpoch?: number;
  /** 显式锁定发起时的令牌，避免在异步间隙错读新会话令牌 */
  authToken?: string | null;
  /** 如为 true，401 时不自动触发全局未授权回跳（调用方自行兜底，例如中途保存失效写定制提示） */
  suppressUnauthorizedHandler?: boolean;
}

function createLinkedAbortController(signals: Array<AbortSignal | undefined>): {
  signal: AbortSignal;
  cleanup: () => void;
} {
  const controller = new AbortController();
  const cleanups: Array<() => void> = [];

  for (const sig of signals) {
    if (!sig) continue;
    if (sig.aborted) {
      controller.abort(sig.reason);
      break;
    }
    const onAbort = () => {
      controller.abort(sig.reason);
    };
    sig.addEventListener('abort', onAbort, { once: true });
    cleanups.push(() => sig.removeEventListener('abort', onAbort));
  }

  return {
    signal: controller.signal,
    cleanup: () => {
      for (const fn of cleanups) fn();
    },
  };
}

async function executeRequest(
  method: string,
  path: string,
  body?: unknown,
  options: RequestOptions = {}
): Promise<{ response: Response; isProtected: boolean; boundEpoch: number }> {
  const baseUrl = resolveApiBaseUrl();
  const normalizedPath = path.startsWith('/') ? path : `/${path}`;
  const url = `${baseUrl}${normalizedPath}`;

  const isProtected = !options.skipAuth;
  const boundEpoch =
    options.sessionEpoch !== undefined ? options.sessionEpoch : activeSession.epoch;
  const boundToken = isProtected
    ? options.authToken !== undefined
      ? options.authToken
      : getApiAuthToken()
    : null;

  if (isProtected && options.sessionEpoch !== undefined && boundEpoch !== activeSession.epoch) {
    throw new StaleSessionError();
  }

  const isFormData = typeof FormData !== 'undefined' && body instanceof FormData;
  const headers: Record<string, string> = {
    ...(body !== undefined && !isFormData ? { 'Content-Type': 'application/json' } : {}),
    ...(options.headers ?? {}),
  };

  if (isProtected && boundToken) {
    headers.Authorization = `Bearer ${boundToken}`;
  }

  const sessionSignal = isProtected ? activeSession.controller.signal : undefined;
  const linked = createLinkedAbortController([options.signal, sessionSignal]);

  let response: Response;
  try {
    response = await fetch(url, {
      method,
      headers,
      body: body !== undefined ? (isFormData ? (body as FormData) : JSON.stringify(body)) : undefined,
      signal: linked.signal,
    });
  } catch (err) {
    if (isProtected && boundEpoch !== activeSession.epoch) {
      throw new StaleSessionError();
    }
    if (err instanceof StaleSessionError) {
      throw err;
    }
    if (err instanceof DOMException && err.name === 'AbortError') {
      if (isProtected && boundEpoch !== activeSession.epoch) {
        throw new StaleSessionError();
      }
      throw err;
    }
    throw new ApiError(err instanceof Error ? err.message : '网络请求失败，请检查本地服务状态');
  } finally {
    linked.cleanup();
  }

  // 关键跨会话防串写守卫：若等待响应期间会话已切换/失效，丢弃迟到的 200 或 401 响应，
  // 绝不把账号 A 的数据写进账号 B，也绝不用账号 A 的迟到 401 把已登录的账号 B 踢下线。
  if (isProtected && boundEpoch !== activeSession.epoch) {
    throw new StaleSessionError();
  }

  if (!response.ok) {
    const rawText = await response.text();
    if (isProtected && boundEpoch !== activeSession.epoch) {
      throw new StaleSessionError();
    }

    let parsed: Record<string, unknown> | null = null;
    if (rawText) {
      try {
        parsed = JSON.parse(rawText) as Record<string, unknown>;
      } catch {
        parsed = null;
      }
    }

    const code = String(parsed?.code ?? parsed?.Code ?? parsed?.errorCode ?? '');
    const details = parsed?.details ?? parsed?.Details ?? null;
    const rawMessage = String(
      parsed?.message ??
      parsed?.Message ??
      parsed?.error ??
      parsed?.Error ??
      parsed?.detail ??
      parsed?.Detail ??
      parsed?.publicMessage ??
      parsed?.PublicMessage ??
      `请求失败 (${response.status})`
    );

    if (response.status === 401 && isProtected && !options.suppressUnauthorizedHandler) {
      unauthorizedHandler?.({
        status: 401,
        path: normalizedPath,
        sessionEpoch: boundEpoch,
      });
    }

    const displayMessage =
      response.status === 403
        ? translatePermissionErrorCode(code, rawMessage)
        : rawMessage;

    throw new ApiError(displayMessage, {
      status: response.status,
      code,
      details,
      payload: parsed,
    });
  }

  return { response, isProtected, boundEpoch };
}

async function request<T>(
  method: string,
  path: string,
  body?: unknown,
  options: RequestOptions = {}
): Promise<T> {
  const { response, isProtected, boundEpoch } = await executeRequest(method, path, body, options);
  const rawText = await response.text();
  if (isProtected && boundEpoch !== activeSession.epoch) {
    throw new StaleSessionError();
  }
  if (!rawText) {
    return undefined as T;
  }

  try {
    return JSON.parse(rawText) as T;
  } catch {
    return rawText as unknown as T;
  }
}

async function requestBlob(
  method: string,
  path: string,
  body?: unknown,
  options: RequestOptions = {}
): Promise<{ blob: Blob; headers: Headers }> {
  const { response, isProtected, boundEpoch } = await executeRequest(method, path, body, options);
  const blob = await response.blob();
  if (isProtected && boundEpoch !== activeSession.epoch) {
    throw new StaleSessionError();
  }
  return { blob, headers: response.headers };
}

export const apiClient = {
  get: <T>(path: string, options?: RequestOptions) => request<T>('GET', path, undefined, options),
  getBlob: (path: string, options?: RequestOptions) => requestBlob('GET', path, undefined, options),
  post: <T>(path: string, body?: unknown, options?: RequestOptions) => request<T>('POST', path, body, options),
  postBlob: (path: string, body?: unknown, options?: RequestOptions) => requestBlob('POST', path, body, options),
  put: <T>(path: string, body?: unknown, options?: RequestOptions) => request<T>('PUT', path, body, options),
  delete: <T>(path: string, options?: RequestOptions) => request<T>('DELETE', path, undefined, options),
};
