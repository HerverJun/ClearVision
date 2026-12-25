import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { ApiError, syncApiSessionBinding } from '@/lib/apiClient';
import { STATION_TOKEN_AUTO_HIDE_MS, useStationCommunicationStore } from '@/stores/stationCommunication';
import type { StationCommunicationSettingsView } from '@/types/stationCommunication';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function makeView(overrides: Partial<StationCommunicationSettingsView> = {}): StationCommunicationSettingsView {
  return {
    success: true,
    message: 'Station communication settings loaded.',
    generationId: 'gen-1',
    mode: 'LanController',
    authMode: 'SharedToken',
    port: 5050,
    lanHost: '192.168.1.20',
    lanAddresses: ['192.168.1.20', '10.0.0.8'],
    localStationSyncEnabled: true,
    token: { hasToken: true, mask: '****3456', last4: '3456' },
    paths: { studio: 'C:/cv/studio.json', localStation: 'C:/cv/station.json' },
    currentRunning: {
      studioEnabled: true,
      studioListenMode: 'Loopback',
      studioAuthMode: 'SharedToken',
      studioPort: 5000,
      studioToken: { hasToken: true, mask: '****1111', last4: '1111' },
    },
    requiresRestart: { studio: true, localStation: false },
    localStationBaseUrl: 'http://127.0.0.1:5050',
    remoteStationBaseUrl: 'http://192.168.1.20:5050',
    localStationHubUrl: 'http://127.0.0.1:5050/hubs/station-sync',
    remoteStationHubUrl: 'http://192.168.1.20:5050/hubs/station-sync',
    diagnostics: ['需要重启本机 Studio：保存的监听模式、端口或 token 尚未被当前 Studio 进程读取。'],
    ...overrides,
  };
}

describe('stationCommunication store state contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-admin');
    syncApiSessionBinding('tok-admin');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('loads settings and parses currentRunning and requiresRestart.{studio,localStation}', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) =>
        (init?.method ?? 'GET') === 'GET' && String(input).endsWith('/station-communication/settings')
          ? json(makeView({ requiresRestart: { studio: true, localStation: true } }))
          : json({}, 404)
      )
    );

    const store = useStationCommunicationStore();
    const res = await store.loadSettings();

    expect(store.loaded).toBe(true);
    expect(store.dirty).toBe(false);
    expect(res.currentRunning).toEqual({
      studioEnabled: true,
      studioListenMode: 'Loopback',
      studioAuthMode: 'SharedToken',
      studioPort: 5000,
      studioToken: { hasToken: true, mask: '****1111', last4: '1111' },
    });
    expect(store.settings.requiresRestart).toEqual({ studio: true, localStation: true });
    expect(store.settings.lanAddresses).toEqual(['192.168.1.20', '10.0.0.8']);
    expect(store.draft).toEqual({
      mode: 'LanController',
      authMode: 'SharedToken',
      port: 5050,
      lanHost: '192.168.1.20',
      localStationSyncEnabled: true,
    });
  });

  it('forces localStationSyncEnabled=false when Disabled, omits sharedToken, and maps 400 field errors', async () => {
    const putBodies: Record<string, unknown>[] = [];
    let shouldFail = false;

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        if ((init?.method ?? 'GET') !== 'PUT' || !String(input).endsWith('/station-communication/settings')) {
          return json({}, 404);
        }
        putBodies.push(JSON.parse(String(init?.body)) as Record<string, unknown>);
        if (shouldFail) {
          return json({
            success: false,
            message: 'Station communication settings are invalid.',
            errors: [
              { field: 'port', message: 'Port must be between 1 and 65535.' },
              { field: 'lanHost', message: 'LAN host must be a valid host name or IP address.' },
            ],
          }, 400);
        }
        return json(makeView({
          mode: 'Disabled', port: 5050, lanHost: '192.168.1.20',
          localStationSyncEnabled: false, requiresRestart: { studio: true, localStation: true },
        }));
      })
    );

    const store = useStationCommunicationStore();
    store.updateDraft({ mode: 'LanController', port: 70000, lanHost: 'http://bad host', localStationSyncEnabled: true });

    shouldFail = true;
    await expect(store.saveSettings()).rejects.toBeInstanceOf(ApiError);
    expect(store.validationErrors).toHaveLength(2);
    expect(store.getFieldErrors('port')).toEqual(['Port must be between 1 and 65535.']);
    expect(store.getFieldErrors('lanHost')).toEqual(['LAN host must be a valid host name or IP address.']);

    shouldFail = false;
    store.setMode('Disabled');
    expect(store.draft.localStationSyncEnabled).toBe(false);

    const saved = await store.saveSettings({
      mode: 'Disabled', authMode: 'TrustedLan', port: 5050, lanHost: ' 192.168.1.20 ', localStationSyncEnabled: true,
    });
    expect(saved.mode).toBe('Disabled');
    expect(store.validationErrors).toEqual([]);
    expect(putBodies[1]).toEqual({
      mode: 'Disabled', authMode: 'TrustedLan', port: 5050, lanHost: '192.168.1.20', localStationSyncEnabled: false,
    });
    expect('sharedToken' in putBodies[1]!).toBe(false);
    expect('expectedRevision' in putBodies[1]!).toBe(false);

    store.setAuthMode('SharedToken');
    store.updateDraft({ mode: 'LanController', sharedToken: 'line-01' });
    await store.saveSettings();
    expect(putBodies[2]?.sharedToken).toBe('line-01');
  });

  it('auto-hides revealed/regenerated token after 60s and clears immediately on save and reset', async () => {
    vi.useFakeTimers();
    const tokenOps: string[] = [];

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (method === 'POST' && url.endsWith('/station-communication/token')) {
          const { operation } = JSON.parse(String(init?.body)) as { operation: string };
          tokenOps.push(operation);
          const isRegen = operation === 'regenerate';
          const token = isRegen ? '654321' : '123456';
          const tokenInfo = { hasToken: true, mask: `****${token.slice(-4)}`, last4: token.slice(-4) };
          return json({
            success: true, operation, token, tokenInfo, message: 'ok',
            settings: makeView({ token: tokenInfo, requiresRestart: { studio: isRegen, localStation: isRegen } }),
          });
        }
        if (method === 'PUT' && url.endsWith('/station-communication/settings')) {
          return json(makeView({ requiresRestart: { studio: false, localStation: false } }));
        }
        return json({}, 404);
      })
    );

    const store = useStationCommunicationStore();
    await store.revealToken();
    expect(store.revealedToken).toBe('123456');
    expect(vi.getTimerCount()).toBe(1);

    vi.advanceTimersByTime(STATION_TOKEN_AUTO_HIDE_MS - 1);
    expect(store.revealedToken).toBe('123456');
    vi.advanceTimersByTime(1);
    expect(store.revealedToken).toBeNull();
    expect(vi.getTimerCount()).toBe(0);

    await store.regenerateToken();
    expect(store.revealedToken).toBe('654321');
    expect(store.settings.token.mask).toBe('****4321');
    expect(store.settings.requiresRestart).toEqual({ studio: true, localStation: true });

    await store.saveSettings();
    expect(store.revealedToken).toBeNull();
    expect(vi.getTimerCount()).toBe(0);

    await store.revealToken();
    expect(store.revealedToken).toBe('123456');
    store.reset();
    expect(store.revealedToken).toBeNull();
    expect(store.loaded).toBe(false);
    expect(store.validationErrors).toEqual([]);
    expect(vi.getTimerCount()).toBe(0);
    expect(tokenOps).toEqual(['reveal', 'regenerate', 'reveal']);
  });
});
