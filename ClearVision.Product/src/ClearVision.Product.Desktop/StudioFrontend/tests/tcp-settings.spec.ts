import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { ApiError, isPersistenceConflictError, syncApiSessionBinding } from '@/lib/apiClient';
import { useTcpStore } from '@/stores/tcp';
import { normalizeTcpProfile, type TcpCommunicationProfile, type TcpProfileStatus } from '@/types/tcp';

const jsonResp = (body: unknown, status = 200): Response =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const makeStatus = (p: Partial<TcpProfileStatus> = {}): TcpProfileStatus => ({
  profileId: 'client-1', mode: 'Client', isConnected: false, isListening: false,
  localEndpoint: null, remoteEndpoint: null, connectedClients: 0, lastError: '',
  lastConnectedAtUtc: null, lastReceivedAtUtc: null, lastSentAtUtc: null, ...p,
});

const sampleClient = normalizeTcpProfile({
  id: 'client-1', name: '机械手客户端', enabled: true, mode: 'Client',
  remoteHost: '192.168.1.10', remotePort: 9000, frameMode: 'Line', lineEnding: 'CRLF', timeoutMs: 3000,
});

describe('tcp store contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-admin');
    syncApiSessionBinding('tok-admin');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    useTcpStore().reset();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('loads, edits and saves PUT /tcp/profiles with expectedRevision, keeping draft on 409', async () => {
    let serverRev = 3;
    const putBodies: Array<Record<string, unknown>> = [];

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (method === 'GET' && url.endsWith('/tcp/profiles')) {
          return jsonResp({ success: true, profiles: [sampleClient], revision: serverRev });
        }
        if (method === 'PUT' && url.endsWith('/tcp/profiles')) {
          const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
          putBodies.push(body);
          if (body.expectedRevision !== serverRev) {
            return jsonResp({ success: false, errorCode: 'APP_CONFIG_REVISION_CONFLICT', message: '版本冲突' }, 409);
          }
          serverRev += 1;
          return jsonResp({ success: true, profiles: body.profiles, revision: serverRev, noOp: false });
        }
        return jsonResp({}, 404);
      })
    );

    const store = useTcpStore();
    await store.loadProfiles();
    expect(store.revision).toBe(3);
    expect(store.selectedProfileId).toBe('client-1');
    expect(store.dirty).toBe(false);

    store.updateProfile('client-1', { remotePort: 9100 });
    expect(store.dirty).toBe(true);
    await store.saveProfiles();
    expect(putBodies[0]?.expectedRevision).toBe(3);
    expect((putBodies[0]?.profiles as TcpCommunicationProfile[])[0]?.remotePort).toBe(9100);
    expect(store.revision).toBe(4);
    expect(store.dirty).toBe(false);

    serverRev = 7;
    store.updateProfile('client-1', { name: '冲突草稿' });
    const conflictErr = await store.saveProfiles().catch((err: unknown) => err);
    expect(isPersistenceConflictError(conflictErr)).toBe(true);
    expect(store.dirty).toBe(true);
    expect(store.selectedProfile?.name).toBe('冲突草稿');
  });

  it('handles client connect/disconnect/send, server start/stop, frames and clear', async () => {
    const calls: Array<{ method: string; url: string; body?: unknown }> = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        const body = init?.body ? JSON.parse(String(init.body)) : undefined;
        calls.push({ method, url, body });

        if (method === 'POST' && url.endsWith('/client-1/connect')) {
          return jsonResp({ success: true, status: makeStatus({ isConnected: true, remoteEndpoint: '192.168.1.10:9000' }) });
        }
        if (method === 'POST' && url.endsWith('/client-1/send')) {
          return jsonResp({ success: true, response: 'PONG', status: makeStatus({ isConnected: true }) });
        }
        if (method === 'POST' && url.endsWith('/client-1/disconnect')) {
          return jsonResp({ success: true, status: makeStatus({ isConnected: false }) });
        }
        if (method === 'POST' && url.endsWith('/srv-1/server/start')) {
          return jsonResp({ success: true, status: makeStatus({ profileId: 'srv-1', mode: 'Server', isListening: true, connectedClients: 2 }) });
        }
        if (method === 'POST' && url.endsWith('/srv-1/server/stop')) {
          return jsonResp({ success: false, message: '停止失败', status: makeStatus({ profileId: 'srv-1', mode: 'Server', lastError: 'busy' }) }, 400);
        }
        if (method === 'GET' && url.endsWith('/client-1/frames')) {
          return jsonResp({
            success: true,
            frames: [{ id: 'f1', profileId: 'client-1', direction: 'TX', timestampUtc: '2026-12-05T00:00:00Z', byteCount: 4, text: 'PING', hex: '50494E47', remoteEndpoint: '192.168.1.10:9000' }],
          });
        }
        if (method === 'POST' && url.endsWith('/client-1/frames/clear')) {
          return jsonResp({ success: true, message: '已清空' });
        }
        return jsonResp({}, 404);
      })
    );

    const store = useTcpStore();
    await store.connect('client-1');
    expect(store.statusById['client-1']?.isConnected).toBe(true);

    const sent = await store.send('client-1', { payload: 'PING', isHex: false, waitResponse: true, responseTimeoutMs: 3000 });
    expect(sent.response).toBe('PONG');
    expect(store.lastResponseById['client-1']).toBe('PONG');
    expect(calls.find((c) => c.url.endsWith('/send'))?.body).toEqual({
      payload: 'PING', isHex: false, waitResponse: true, responseTimeoutMs: 3000,
    });

    await store.disconnect('client-1');
    expect(store.statusById['client-1']?.isConnected).toBe(false);

    await store.startServer('srv-1');
    expect(store.statusById['srv-1']?.isListening).toBe(true);
    expect(store.statusById['srv-1']?.connectedClients).toBe(2);

    await expect(store.stopServer('srv-1')).rejects.toBeInstanceOf(ApiError);
    expect(store.statusById['srv-1']?.lastError).toBe('busy');

    expect(await store.fetchFrames('client-1')).toHaveLength(1);
    await store.clearFrames('client-1');
    expect(store.framesById['client-1']).toEqual([]);
  });

  it('clears polling interval on profile switch and reset()', async () => {
    vi.useFakeTimers();
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/status')) return jsonResp({ success: true, status: makeStatus({ isConnected: true }) });
      if (url.endsWith('/frames')) return jsonResp({ success: true, frames: [] });
      return jsonResp({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    const store = useTcpStore();
    store.profiles = [sampleClient, normalizeTcpProfile({ id: 'srv-1', mode: 'Server' })];
    store.revision = 5;
    store.loaded = true;
    store.selectedProfileId = 'client-1';

    store.startPolling('client-1', 1000);
    await vi.advanceTimersByTimeAsync(2000);
    expect(fetchMock).toHaveBeenCalledTimes(4);

    store.selectProfile('srv-1');
    expect(store.polling).toBe(false);
    await vi.advanceTimersByTimeAsync(3000);
    expect(fetchMock).toHaveBeenCalledTimes(4);

    store.startPolling('srv-1', 1000);
    await vi.advanceTimersByTimeAsync(1000);
    expect(fetchMock).toHaveBeenCalledTimes(6);

    store.reset();
    await vi.advanceTimersByTimeAsync(3000);
    expect(fetchMock).toHaveBeenCalledTimes(6);
    expect(store.polling).toBe(false);
    expect(store.profiles).toEqual([]);
    expect(store.revision).toBeNull();
    expect(store.selectedProfileId).toBeNull();
    expect(store.statusById).toEqual({});
    expect(store.framesById).toEqual({});
  });
});
