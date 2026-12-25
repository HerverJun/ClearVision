import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { ApiError, syncApiSessionBinding } from '@/lib/apiClient';
import { useInspectionStore } from '@/stores/inspection';
import { MAX_SELECTED_INSPECTION_IMAGE_BYTES } from '@/types/inspection';

const encoder = new TextEncoder();
const origCreateObjectURL = URL.createObjectURL;
const origRevokeObjectURL = URL.revokeObjectURL;

const jsonRes = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function createSseStream() {
  let ctrl!: ReadableStreamDefaultController<Uint8Array>;
  const stream = new ReadableStream<Uint8Array>({ start(c) { ctrl = c; } });
  return {
    response: new Response(stream, { status: 200, headers: { 'Content-Type': 'text/event-stream' } }),
    push: (frame: string) => ctrl.enqueue(encoder.encode(frame)),
  };
}

async function flushMicrotasks(rounds = 32): Promise<void> {
  for (let i = 0; i < rounds; i += 1) await Promise.resolve();
}

describe('M3-1 Inspection store contract', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    window.localStorage.clear();
    syncApiSessionBinding('insp-token');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    useInspectionStore().reset();
    URL.createObjectURL = origCreateObjectURL;
    URL.revokeObjectURL = origRevokeObjectURL;
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('executeSingle sends draft authority, validates <=20MB image, and marks ConfigureFinalDecision 400', async () => {
    const store = useInspectionStore();
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    await expect(store.executeSingle({ projectId: 'p1', imageBase64: '', imageSizeBytes: 0 }))
      .rejects.toMatchObject({ name: 'ApiError', status: 400 });
    await expect(store.executeSingle({ projectId: 'p1', imageBase64: 'AQID', imageSizeBytes: MAX_SELECTED_INSPECTION_IMAGE_BYTES + 1 }))
      .rejects.toMatchObject({ name: 'ApiError', status: 400 });
    expect(fetchMock).not.toHaveBeenCalled();

    fetchMock.mockResolvedValueOnce(jsonRes({
      id: 'r-1', projectId: 'p1', status: 'OK', executionOutcome: 'Succeeded',
      decisionOutcome: 'Ok', defectCount: 0, processingTimeMs: 42, timestamp: '2026-12-05T06:00:00Z',
    }));
    const res = await store.executeSingle({
      projectId: 'p1', imageBase64: 'AQID', imageSizeBytes: 3, expectedProjectRevision: 7,
      flowData: { operators: [{ id: 'op1', type: 'VariableWrite', isEnabled: true }], connections: [] },
    });
    expect(res.outcomeCategory).toBe('ok');
    expect(store.latestResult?.id).toBe('r-1');
    const sent = JSON.parse(String(fetchMock.mock.calls[0]?.[1]?.body));
    expect(sent).toMatchObject({ expectedProjectRevision: 7 });
    expect(sent).not.toHaveProperty('capabilityManifest');
    expect(sent.confirmationId && sent.auditId).toBeTruthy();

    fetchMock.mockResolvedValueOnce(jsonRes({
      code: 'ADMISSION_DECISION_REQUIRED', error: '请配置最终判定', action: 'ConfigureFinalDecision',
      violations: [
        { operatorName: 'Flow', code: 'DECISION_BINDING_REQUIRED', reason: 'Final decision binding is required.' },
        'missing',
      ],
    }, 400));
    await expect(store.executeSingle({ projectId: 'p1' })).rejects.toBeInstanceOf(ApiError);
    expect(store.configureFinalDecisionPrompt).toMatchObject({
      required: true,
      code: 'ADMISSION_DECISION_REQUIRED',
      violations: ['[Flow] Final decision binding is required.', 'missing'],
    });
  });

  it('loads runtime state and starts/stops realtime inspection in camera & flow modes', async () => {
    const store = useInspectionStore();
    const sse = createSseStream();
    const calls: Array<{ url: string; body?: Record<string, unknown> }> = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const body = init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : undefined;
      calls.push({ url, body });
      if (url.endsWith('/state')) return jsonRes({ projectId: 'p1', status: 'Idle', isBusy: false });
      if (url.includes('/events')) return sse.response;
      if (url.endsWith('/realtime/start')) return jsonRes({ message: 'ok', projectId: 'p1', runMode: body?.runMode });
      if (url.endsWith('/realtime/stop')) return jsonRes({ message: 'stopped', projectId: 'p1' });
      return jsonRes({});
    }));

    expect((await store.loadState('p1')).status).toBe('Idle');
    await store.startRealtime({ projectId: 'p1', runMode: 'flow', flowData: { operators: [], connections: [] } });
    expect(store.isRealtimeRunning).toBe(true);
    expect(calls.find((c) => c.url.endsWith('/realtime/start'))?.body?.runMode).toBe('flow');
    await store.stopRealtime('p1');
    expect(store.runtimeState.status).toBe('Stopped');
    expect(store.isRealtimeRunning).toBe(false);
    store.stopStream();
  });

  it('dedupes SSE resultId within 5s, logs stateChanged/faulted verbatim, and revokes ObjectURL on switch/reset', async () => {
    vi.useFakeTimers();
    const store = useInspectionStore();
    const sse = createSseStream();
    const createdUrls: string[] = [];
    const revokedUrls: string[] = [];
    URL.createObjectURL = vi.fn(() => { const u = `blob:insp-${createdUrls.length + 1}`; createdUrls.push(u); return u; });
    URL.revokeObjectURL = vi.fn((u: string) => { revokedUrls.push(u); });

    const signals: AbortSignal[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.includes('/events')) { if (init?.signal) signals.push(init.signal); return sse.response; }
      if (url.includes('/inspection-results/')) return new Response(new Uint8Array([1, 2, 3]), { status: 200, headers: { 'Content-Type': 'image/png' } });
      return jsonRes({});
    }));

    store.connectEvents('p1');
    await flushMicrotasks();
    expect(store.streamState).toBe('connected');

    const frame = (id: string) =>
      `event: resultProduced\ndata: ${JSON.stringify({ projectId: 'p1', resultId: id, imageId: `img-${id}`, status: 'NG', executionOutcome: 'Succeeded', decisionOutcome: 'Ng', processingTimeMs: 18, timestamp: '2026-12-05T06:01:00Z' })}\n\n`;
    sse.push(frame('r-dup'));
    sse.push(frame('r-dup'));
    await flushMicrotasks();
    expect(store.recentResults).toHaveLength(1);
    expect(store.resultImageUrl).toBe('blob:insp-1');

    await vi.advanceTimersByTimeAsync(5001);
    sse.push(frame('r-dup'));
    await flushMicrotasks();
    expect(createdUrls).toEqual(['blob:insp-1', 'blob:insp-2']);
    expect(revokedUrls).toEqual(['blob:insp-1']);

    sse.push(`event: stateChanged\ndata: ${JSON.stringify({ projectId: 'p1', sessionId: 's1', oldState: 'Running', newState: 'Stopped', errorMessage: null, timestamp: '2026-12-05T06:02:00Z', isSnapshot: false })}\n\n`);
    sse.push(`event: faulted\ndata: ${JSON.stringify({ projectId: 'p1', sessionId: 's1', errorMessage: 'Camera disconnected', timestamp: '2026-12-05T06:02:05Z' })}\n\n`);
    await flushMicrotasks();
    expect(store.eventLogs).toHaveLength(2);
    expect(store.eventLogs[0]).toMatchObject({ eventType: 'faulted', errorMessage: 'Camera disconnected', timestamp: '2026-12-05T06:02:05Z' });
    expect(store.eventLogs[1]).toMatchObject({ eventType: 'stateChanged', oldState: 'Running', newState: 'Stopped', timestamp: '2026-12-05T06:02:00Z' });

    store.stopStream();
    expect(signals[0]?.aborted).toBe(true);
    expect(store.streamState).toBe('disconnected');
    store.reset();
    expect(revokedUrls).toEqual(['blob:insp-1', 'blob:insp-2']);
    expect(store.resultImageUrl).toBeNull();
    expect(store.recentResults).toEqual([]);
  });

  it('reads/writes/resets runtime global variables and propagates GV031/GV030 ApiError', async () => {
    const store = useInspectionStore();
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const mk = (value: string, version: number) =>
        jsonRes([{ variableId: 'v1', name: 'Count', displayName: '计数', valueType: 'Int64', value, version, manualWriteAllowed: true }]);
      if (method === 'GET' && url.endsWith('/global-variable-values')) return mk('10', 2);
      if (method === 'PUT' && url.endsWith('/global-variable-values/v1')) {
        expect(JSON.parse(String(init?.body))).toEqual({ value: '12', expectedVersion: 2 });
        return mk('12', 3);
      }
      if (method === 'POST' && url.endsWith('/global-variable-values/v1/reset')) return mk('0', 4);
      if (method === 'POST' && url.endsWith('/global-variable-values/reset')) return mk('0', 5);
      return jsonRes({});
    });
    vi.stubGlobal('fetch', fetchMock);

    await store.loadRuntimeVariables('p1');
    expect(store.runtimeVariables[0]?.value).toBe('10');
    await store.updateRuntimeVariable('p1', 'v1', '12');
    expect(store.runtimeVariables[0]?.value).toBe('12');
    await store.resetRuntimeVariables('p1', 'v1');
    expect(store.runtimeVariables[0]?.version).toBe(4);
    await store.resetRuntimeVariables('p1');
    expect(store.runtimeVariables[0]?.version).toBe(5);

    fetchMock.mockResolvedValueOnce(jsonRes({ code: 'GV031', error: 'Project is currently running.' }, 409));
    await expect(store.updateRuntimeVariable('p1', 'v1', '99')).rejects.toMatchObject({ name: 'ApiError', status: 409, code: 'GV031' });

    fetchMock.mockResolvedValueOnce(jsonRes({ code: 'GV030', error: 'Manual reset is not allowed.' }, 400));
    await expect(store.resetRuntimeVariables('p1', 'v1')).rejects.toMatchObject({ name: 'ApiError', status: 400, code: 'GV030' });
  });
});
