import { buildSseHeaders, buildSseUrl, parseSseFrame, type ParsedSseFrame } from '@/engine/features/inspection/inspectionSseClient.mjs';
import {
  ApiError,
  getApiAuthToken,
  getApiSessionEpoch,
  getApiSessionSignal,
  notifyUnauthorized,
  resolveApiBaseUrl,
} from '@/lib/apiClient';

export interface SseReconnectInfo { attempt: number; delayMs: number; lastEventId: string | null; }
export interface SseClientHandle { start(): void; stop(): void; isActive(): boolean; getLastEventId(): string | null; }

export interface SseClientOptions {
  url: string;
  signal?: AbortSignal;
  initialLastEventId?: string | null;
  baseDelayMs?: number;
  maxDelayMs?: number;
  getToken?: () => string | null;
  onEvent: (frame: ParsedSseFrame<unknown>) => void;
  onOpen?: () => void;
  onReconnectScheduled?: (info: SseReconnectInfo) => void;
  onError?: (error: unknown) => void;
  onAuthError?: (error: ApiError) => void;
}

export function computeSseReconnectDelayMs(attempt: number, baseDelayMs = 1000, maxDelayMs = 10_000): number {
  return Math.min(maxDelayMs, baseDelayMs * 2 ** Math.min(Math.max(0, attempt - 1), 10));
}

function resolveSseUrl(url: string): string {
  return /^https?:\/\//i.test(url) ? url : `${resolveApiBaseUrl()}${url.startsWith('/') ? url : `/${url}`}`;
}

export function createSseClient(options: SseClientOptions): SseClientHandle {
  const baseDelayMs = options.baseDelayMs ?? 1000;
  const maxDelayMs = options.maxDelayMs ?? 10_000;
  let lastEventId: string | null = options.initialLastEventId ?? null;
  let reconnectAttempt = 0;
  let controller: AbortController | null = null;
  let activeReader: ReadableStreamDefaultReader<Uint8Array> | null = null;
  let reconnectTimer: ReturnType<typeof setTimeout> | null = null;
  let unbindSignals: (() => void) | null = null;

  const isCurrent = (ctrl: AbortController) => controller === ctrl && !ctrl.signal.aborted;

  function teardown(resetCursor: boolean): void {
    reconnectAttempt = 0;
    if (reconnectTimer !== null) { clearTimeout(reconnectTimer); reconnectTimer = null; }
    unbindSignals?.();
    unbindSignals = null;
    const prev = controller; controller = null; prev?.abort();
    const reader = activeReader; activeReader = null;
    if (reader) void reader.cancel().catch(() => {});
    if (resetCursor) lastEventId = null;
  }

  function flushFrames(buf: string, ctrl: AbortController): string {
    let rest = buf;
    for (let idx = rest.indexOf('\n\n'); idx >= 0 && isCurrent(ctrl); idx = rest.indexOf('\n\n')) {
      const frame = rest.slice(0, idx);
      rest = rest.slice(idx + 2);
      try {
        const parsed = parseSseFrame(frame);
        if (parsed) {
          if (parsed.eventId) lastEventId = parsed.eventId;
          options.onEvent(parsed);
        }
      } catch (err) { options.onError?.(err); }
    }
    return rest;
  }

  async function consumeStream(ctrl: AbortController, boundEpoch: number): Promise<boolean> {
    const token = (options.getToken ?? getApiAuthToken)();
    const response = await fetch(buildSseUrl(resolveSseUrl(options.url), lastEventId), {
      method: 'GET',
      headers: buildSseHeaders(token, lastEventId),
      signal: ctrl.signal,
    });
    if (!isCurrent(ctrl)) return false;
    if (response.status === 401 || response.status === 403) {
      const authErr = new ApiError(`SSE 鉴权失败 (HTTP ${response.status})`, { status: response.status });
      teardown(true);
      if (response.status === 401) {
        notifyUnauthorized({
          status: 401,
          path: options.url,
          sessionEpoch: boundEpoch,
        });
      }
      (options.onAuthError ?? options.onError)?.(authErr);
      return false;
    }
    if (!response.ok || !response.body) throw new ApiError(`SSE 连接失败 (HTTP ${response.status})`, { status: response.status });
    reconnectAttempt = 0;
    options.onOpen?.();
    const reader = response.body.getReader();
    activeReader = reader;
    const decoder = new TextDecoder();
    let buffer = '';
    try {
      while (isCurrent(ctrl)) {
        const { value, done } = await reader.read();
        if (!isCurrent(ctrl)) return false;
        if (done) {
          flushFrames((buffer + decoder.decode()).replace(/\r\n/g, '\n'), ctrl);
          return isCurrent(ctrl);
        }
        buffer = flushFrames((buffer + decoder.decode(value, { stream: true })).replace(/\r\n/g, '\n'), ctrl);
      }
      return false;
    } finally {
      if (activeReader === reader) activeReader = null;
      try { reader.releaseLock(); } catch { /* ignore */ }
    }
  }

  async function runLoop(ctrl: AbortController, boundEpoch: number): Promise<void> {
    while (isCurrent(ctrl)) {
      try {
        if (!(await consumeStream(ctrl, boundEpoch))) return;
      } catch (err) {
        if (!isCurrent(ctrl)) return;
        options.onError?.(err);
      }
      if (!isCurrent(ctrl)) return;
      reconnectAttempt += 1;
      const delayMs = computeSseReconnectDelayMs(reconnectAttempt, baseDelayMs, maxDelayMs);
      options.onReconnectScheduled?.({ attempt: reconnectAttempt, delayMs, lastEventId });
      const proceed = await new Promise<boolean>((resolve) => {
        const finish = (ok: boolean) => {
          if (reconnectTimer !== null) { clearTimeout(reconnectTimer); reconnectTimer = null; }
          ctrl.signal.removeEventListener('abort', onAbort);
          resolve(ok);
        };
        const onAbort = () => finish(false);
        ctrl.signal.addEventListener('abort', onAbort, { once: true });
        reconnectTimer = setTimeout(() => finish(isCurrent(ctrl)), delayMs);
      });
      if (!proceed) return;
    }
  }

  return {
    start() {
      if (controller) return;
      const boundEpoch = getApiSessionEpoch();
      const sessionSignal = getApiSessionSignal();
      if (sessionSignal.aborted || options.signal?.aborted) { teardown(true); return; }
      const ctrl = new AbortController();
      controller = ctrl;
      reconnectAttempt = 0;
      const onAbort = () => teardown(true);
      sessionSignal.addEventListener('abort', onAbort, { once: true });
      options.signal?.addEventListener('abort', onAbort, { once: true });
      unbindSignals = () => {
        sessionSignal.removeEventListener('abort', onAbort);
        options.signal?.removeEventListener('abort', onAbort);
      };
      void runLoop(ctrl, boundEpoch);
    },
    stop: () => teardown(true),
    isActive: () => controller !== null,
    getLastEventId: () => lastEventId,
  };
}
