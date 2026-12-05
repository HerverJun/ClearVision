import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { ApiError, isPersistenceConflictError, syncApiSessionBinding } from '@/lib/apiClient';
import { usePlcStore } from '@/stores/plc';
import type { PlcCommunicationConfig } from '@/types/plc';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function makeServerConfig(overrides?: Partial<PlcCommunicationConfig>): PlcCommunicationConfig {
  return {
    activeProtocol: 'S7',
    heartbeatIntervalMs: 1000,
    s7: {
      ipAddress: '192.168.0.10',
      port: 102,
      cpuType: 'S7-1200',
      rack: 0,
      slot: 1,
      mappings: [{ name: 'Start', address: 'DB1.DBX0.0', dataType: 'Bool', description: '启动', canWrite: false }],
    },
    mc: { ipAddress: '', port: 5002, mappings: [] },
    fins: { ipAddress: '', port: 9600, mappings: [] },
    ...overrides,
  };
}

describe('plc store state contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-admin');
    syncApiSessionBinding('tok-admin');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => vi.restoreAllMocks());

  it('loads settings, edits mappings, saves whole Communication via PUT /plc/settings with expectedRevision', async () => {
    let serverRev = 3;
    let serverConfig = makeServerConfig();
    const calledUrls: string[] = [];
    const putBodies: Record<string, unknown>[] = [];

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        calledUrls.push(`${method} ${url}`);
        if (method === 'GET' && url.endsWith('/plc/settings')) {
          return json({ success: true, settings: serverConfig, revision: serverRev });
        }
        if (method === 'PUT' && url.endsWith('/plc/settings')) {
          const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
          putBodies.push(body);
          serverRev += 1;
          const { expectedRevision: _rev, ...nextSettings } = body;
          serverConfig = nextSettings as unknown as PlcCommunicationConfig;
          return json({ success: true, message: 'PLC 配置已保存。', settings: serverConfig, revision: serverRev });
        }
        return json({}, 404);
      })
    );

    const store = usePlcStore();
    await store.loadSettings();
    expect(store.revision).toBe(3);
    expect(store.dirty).toBe(false);
    expect(store.savedProfileIds).toEqual(['S7']);
    expect(store.canTestActiveProfile).toBe(true);

    store.setActiveProtocol('MC');
    store.updateActiveProfile({ ipAddress: '192.168.3.20', port: 5002 });
    store.addMapping({ name: 'Trigger', address: 'D100', dataType: 'Word', canWrite: false });
    store.addMapping({ name: 'Temp', address: 'D102', dataType: 'Int16', canWrite: true });
    store.updateMapping(0, { description: '触发字' });
    store.removeMapping(1);
    expect(store.dirty).toBe(true);
    expect(store.canTestActiveProfile).toBe(false);

    const saved = await store.saveSettings();
    expect(saved.revision).toBe(4);
    expect(store.revision).toBe(4);
    expect(store.dirty).toBe(false);
    expect(store.savedProfileIds).toEqual(['S7', 'MC']);
    expect(store.canTestActiveProfile).toBe(true);
    expect(calledUrls.some((u) => u.includes('/plc/mappings'))).toBe(false);
    expect(putBodies[0]).toMatchObject({
      expectedRevision: 3,
      activeProtocol: 'MC',
      heartbeatIntervalMs: 1000,
      mc: {
        ipAddress: '192.168.3.20',
        port: 5002,
        mappings: [{ name: 'Trigger', address: 'D100', dataType: 'Word', description: '触发字', canWrite: false }],
      },
    });
  });

  it('preserves unsaved local draft on 409 conflict and 422 validation error, then reloads latest', async () => {
    let serverRev = 2;
    let serverConfig = makeServerConfig();
    let mode: 'conflict' | 'validation' = 'conflict';

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (method === 'GET' && url.endsWith('/plc/settings')) {
          return json({ success: true, settings: serverConfig, revision: serverRev });
        }
        if (method === 'PUT' && url.endsWith('/plc/settings')) {
          if (mode === 'conflict') {
            return json({ success: false, errorCode: 'APP_CONFIG_REVISION_CONFLICT', message: 'Conflict', actualRevision: 5 }, 409);
          }
          return json({
            success: false,
            errorCode: 'APP_CONFIG_VALIDATION_FAILED',
            message: 'PLC 配置校验失败。',
            errors: [{ protocol: 'S7', section: 'mapping', field: 'address', index: 0, message: 'PLC 地址格式无效。' }],
          }, 422);
        }
        return json({}, 404);
      })
    );

    const store = usePlcStore();
    await store.loadSettings();
    store.updateActiveProfile({ ipAddress: '192.168.0.88' });
    store.addMapping({ name: 'Result', address: 'BAD_ADDR', dataType: 'Bool', canWrite: true });

    let conflictErr: unknown;
    try { await store.saveSettings(); } catch (err) { conflictErr = err; }
    expect(isPersistenceConflictError(conflictErr)).toBe(true);
    expect(store.dirty).toBe(true);
    expect(store.conflictRevision).toBe(5);
    expect(store.config.s7.ipAddress).toBe('192.168.0.88');
    expect(store.config.s7.mappings).toHaveLength(2);

    mode = 'validation';
    await expect(store.saveSettings()).rejects.toBeInstanceOf(ApiError);
    expect(store.validationErrors).toHaveLength(1);
    expect(store.config.s7.ipAddress).toBe('192.168.0.88');

    serverRev = 5;
    serverConfig = makeServerConfig({ s7: { ...makeServerConfig().s7, ipAddress: '192.168.0.55' } });
    await store.loadSettings();
    expect(store.revision).toBe(5);
    expect(store.conflictRevision).toBeNull();
    expect(store.dirty).toBe(false);
    expect(store.config.s7.ipAddress).toBe('192.168.0.55');
  });

  it('sends only profileId for testConnection without unsaved draft fields and clears all state on reset', async () => {
    const testBodies: Record<string, unknown>[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (method === 'GET' && url.endsWith('/plc/settings')) {
          return json({ success: true, settings: makeServerConfig(), revision: 7 });
        }
        if (method === 'POST' && url.endsWith('/plc/test-connection')) {
          testBodies.push(JSON.parse(String(init?.body)) as Record<string, unknown>);
          return json({ success: true, message: '连接成功。', protocol: 'S7' });
        }
        return json({}, 404);
      })
    );

    const store = usePlcStore();
    await store.loadSettings();
    store.updateActiveProfile({ ipAddress: '10.99.99.99', port: 9999, rack: 7 });

    const res = await store.testConnection('S7');
    expect(testBodies).toEqual([{ profileId: 'S7' }]);
    expect(Object.keys(testBodies[0]!)).toEqual(['profileId']);
    expect(res).toMatchObject({ success: true, protocol: 'S7' });
    expect(res.durationMs).toBeGreaterThanOrEqual(0);
    expect(store.connectionStatus).toBe('connected');

    store.reset();
    expect(store.loaded).toBe(false);
    expect(store.revision).toBeNull();
    expect(store.dirty).toBe(false);
    expect(store.savedConfig).toBeNull();
    expect(store.savedProfileIds).toEqual([]);
    expect(store.conflictRevision).toBeNull();
    expect(store.validationErrors).toEqual([]);
    expect(store.connectionStatus).toBe('idle');
    expect(store.lastTestResult).toBeNull();
    expect(store.config.s7.ipAddress).toBe('');
  });
});
