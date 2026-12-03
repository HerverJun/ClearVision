export class ApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly payload: Record<string, unknown> | null;

  constructor(
    message: string,
    options: { status?: number; code?: string; payload?: Record<string, unknown> | null } = {}
  ) {
    super(message);
    this.name = 'ApiError';
    this.status = options.status ?? 0;
    this.code = options.code ?? '';
    this.payload = options.payload ?? null;
  }
}

export function isPersistenceConflictError(error: unknown): boolean {
  if (!(error instanceof ApiError)) return false;
  if (error.status === 409) {
    const code = error.code.toUpperCase();
    return code === '' || code === 'PSV011' || code.includes('CONFLICT') || code.includes('REVISION');
  }
  return false;
}

const TOKEN_KEY = 'cv_auth_token';

function readAuthToken(): string | null {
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

type UnauthorizedListener = () => void;
let unauthorizedHandler: UnauthorizedListener | null = null;

export function setUnauthorizedHandler(handler: UnauthorizedListener | null): void {
  unauthorizedHandler = handler;
}

export interface RequestOptions {
  signal?: AbortSignal;
  skipAuth?: boolean;
  headers?: Record<string, string>;
}

async function request<T>(
  method: string,
  path: string,
  body?: unknown,
  options: RequestOptions = {}
): Promise<T> {
  const baseUrl = resolveApiBaseUrl();
  const normalizedPath = path.startsWith('/') ? path : `/${path}`;
  const url = `${baseUrl}${normalizedPath}`;

  const headers: Record<string, string> = {
    ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
    ...(options.headers ?? {}),
  };

  if (!options.skipAuth) {
    const token = readAuthToken();
    if (token) {
      headers.Authorization = `Bearer ${token}`;
    }
  }

  let response: Response;
  try {
    response = await fetch(url, {
      method,
      headers,
      body: body !== undefined ? JSON.stringify(body) : undefined,
      signal: options.signal,
    });
  } catch (err) {
    if (err instanceof DOMException && err.name === 'AbortError') {
      throw err;
    }
    throw new ApiError(err instanceof Error ? err.message : '网络请求失败，请检查本地服务状态');
  }

  const rawText = await response.text();
  let parsed: Record<string, unknown> | null = null;
  if (rawText) {
    try {
      parsed = JSON.parse(rawText) as Record<string, unknown>;
    } catch {
      parsed = null;
    }
  }

  if (!response.ok) {
    if (response.status === 401 && !options.skipAuth) {
      unauthorizedHandler?.();
    }
    const code = String(parsed?.code ?? parsed?.Code ?? parsed?.errorCode ?? '');
    const message = String(
      parsed?.error ??
      parsed?.Error ??
      parsed?.detail ??
      parsed?.Detail ??
      parsed?.message ??
      parsed?.Message ??
      `请求失败 (HTTP ${response.status})`
    );
    throw new ApiError(message, {
      status: response.status,
      code,
      payload: parsed,
    });
  }

  if (!rawText) {
    return undefined as T;
  }

  return (parsed ?? (rawText as unknown)) as T;
}

export const apiClient = {
  get: <T>(path: string, options?: RequestOptions) => request<T>('GET', path, undefined, options),
  post: <T>(path: string, body?: unknown, options?: RequestOptions) => request<T>('POST', path, body, options),
  put: <T>(path: string, body?: unknown, options?: RequestOptions) => request<T>('PUT', path, body, options),
  delete: <T>(path: string, options?: RequestOptions) => request<T>('DELETE', path, undefined, options),
};
