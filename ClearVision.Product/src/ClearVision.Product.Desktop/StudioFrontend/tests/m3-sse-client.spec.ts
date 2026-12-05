import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import {
  apiClient, ApiError, getApiAuthToken, getApiSessionSignal,
  StaleSessionError, syncApiSessionBinding,
} from '@/lib/apiClient';
import { computeSseReconnectDelayMs, createSseClient } from '@/lib/sseClient';

const encoder = new TextEncoder();

function sseResponse(chunks: string[], keepOpen = false): Response {
  const body = new ReadableStream<Uint8Array>({
    start(ctrl) {
      for (const chunk of chunks) ctrl.enqueue(encoder.encode(chunk));
      if (!keepOpen) ctrl.close();
    },
  });
  return new Response(body, { status: 200, headers: { 'Content-Type': 'text/event-stream' } });
}

async function flushMicrotasks(rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i += 1) await Promise.resolve();
}

describe('M3 base: SSE client & apiClient.getBlob', () => {
  beforeEach(() => {
    window.sessionStorage.clear();
    window.localStorage.clear();
    syncApiSessionBinding('token-a');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });
  afterEach(() => { vi.useRealTimers(); vi.restoreAllMocks(); });

  it('reconnects with Last-Event-ID and exponential backoff (1s -> 10s cap)', async () => {
    vi.useFakeTimers();
    expect([1, 2, 4, 5].map((n) => computeSseReconnectDelayMs(n))).toEqual([1000, 2000, 8000, 10_000]);

    const calls: Array<{ url: string; headers: Record<string, string> }> = [];
    const received: Array<{ eventName: string; eventId: string | null; payload: unknown }> = [];
    const scheduled: number[] = [];

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      calls.push({ url: String(input), headers: (init?.headers ?? {}) as Record<string, string> });
      if (calls.length === 1) {
        return sseResponse([
          'id: evt-1\nevent: stateChanged\ndata: {"state":"Running"}\n\n',
          'id: evt-2\r\nevent: resultProduced\r\ndata: {"seq":2}\r\n\r\n',
        ]);
      }
      if (calls.length === 2) return new Response('unavailable', { status: 503 });
      return sseResponse(['id: evt-3\nevent: resultProduced\ndata: {"seq":3}\n\n'], true);
    });
    vi.stubGlobal('fetch', fetchMock);

    const client = createSseClient({
      url: '/inspection/realtime/p-1/events',
      onEvent: (f) => received.push(f),
      onReconnectScheduled: (i) => scheduled.push(i.delayMs),
    });
    client.start();
    await flushMicrotasks();
    expect(received).toHaveLength(2);
    expect(client.getLastEventId()).toBe('evt-2');
    expect(scheduled).toEqual([1000]);

    await vi.advanceTimersByTimeAsync(1000);
    await flushMicrotasks();
    expect(calls[1]).toEqual({
      url: 'http://localhost:5000/api/inspection/realtime/p-1/events?lastEventId=evt-2',
      headers: { Authorization: 'Bearer token-a', 'Last-Event-ID': 'evt-2' },
    });
    expect(scheduled).toEqual([1000, 2000]);

    await vi.advanceTimersByTimeAsync(1999);
    expect(calls).toHaveLength(2);
    await vi.advanceTimersByTimeAsync(1);
    await flushMicrotasks();
    expect(calls).toHaveLength(3);
    expect(received.map((f) => f.eventId)).toEqual(['evt-1', 'evt-2', 'evt-3']);
    client.stop();
  });

  it('aborts immediately and stops reconnecting on session switch, stop(), and 401/403', async () => {
    vi.useFakeTimers();
    const signals: AbortSignal[] = [];
    const fetchMock = vi.fn(async (_input: RequestInfo | URL, init?: RequestInit) => {
      if (init?.signal) signals.push(init.signal);
      return sseResponse(['id: evt-9\ndata: {"ok":true}\n\n'], true);
    });
    vi.stubGlobal('fetch', fetchMock);

    const oldSignal = getApiSessionSignal();
    const client = createSseClient({ url: '/inspection/realtime/p-2/events', onEvent: () => {} });
    client.start();
    await flushMicrotasks();
    expect(client.getLastEventId()).toBe('evt-9');

    syncApiSessionBinding('token-b');
    expect(oldSignal.aborted).toBe(true);
    expect(signals[0].aborted).toBe(true);
    expect(client.isActive()).toBe(false);
    expect(client.getLastEventId()).toBeNull();
    expect(getApiAuthToken()).toBe('token-b');
    await vi.advanceTimersByTimeAsync(15_000);
    expect(fetchMock).toHaveBeenCalledTimes(1);

    fetchMock.mockResolvedValueOnce(sseResponse(['id: evt-10\ndata: {"ok":true}\n\n'], false));
    client.start();
    await flushMicrotasks();
    client.stop();
    expect(client.getLastEventId()).toBeNull();
    await vi.advanceTimersByTimeAsync(15_000);
    expect(fetchMock).toHaveBeenCalledTimes(2);

    const onAuthError = vi.fn();
    fetchMock.mockResolvedValueOnce(new Response('unauthorized', { status: 401 }));
    createSseClient({ url: '/inspection/realtime/p-2/events', onEvent: () => {}, onAuthError }).start();
    await flushMicrotasks();
    expect(onAuthError).toHaveBeenCalledTimes(1);
    expect(onAuthError.mock.calls[0][0]).toBeInstanceOf(ApiError);
    expect((onAuthError.mock.calls[0][0] as ApiError).status).toBe(401);
    await vi.advanceTimersByTimeAsync(15_000);
    expect(fetchMock).toHaveBeenCalledTimes(3);
  });

  it('apiClient.getBlob sends Bearer, returns { blob, headers }, and throws ApiError / StaleSessionError', async () => {
    const fetchMock = vi.fn(async (_input: RequestInfo | URL, init?: RequestInit) => {
      expect((init?.headers as Record<string, string>).Authorization).toBe('Bearer token-a');
      return new Response(new Uint8Array([1, 2, 3, 4]), {
        status: 200,
        headers: { 'Content-Type': 'image/png', 'Content-Disposition': 'attachment; filename="r.png"' },
      });
    });
    vi.stubGlobal('fetch', fetchMock);

    const { blob, headers } = await apiClient.getBlob('/results/1/image');
    expect(blob.size).toBe(4);
    expect(headers.get('content-type')).toBe('image/png');
    expect(headers.get('content-disposition')).toContain('r.png');

    fetchMock.mockResolvedValueOnce(new Response(JSON.stringify({ code: 'RES404', error: '图像不存在' }), { status: 404 }));
    await expect(apiClient.getBlob('/results/missing/image')).rejects.toMatchObject({ name: 'ApiError', status: 404, code: 'RES404' });

    fetchMock.mockImplementationOnce((_input, init) => new Promise((_r, reject) => {
      init?.signal?.addEventListener('abort', () => reject(init.signal?.reason));
    }));
    const pending = apiClient.getBlob('/results/slow/image');
    syncApiSessionBinding('token-c');
    await expect(pending).rejects.toBeInstanceOf(StaleSessionError);
  });
});
