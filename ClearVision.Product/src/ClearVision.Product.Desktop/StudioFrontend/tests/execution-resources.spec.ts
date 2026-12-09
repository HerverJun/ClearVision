import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { useExecutionResourcesStore } from '@/stores/executionResources';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('executionResources store contract', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-res');
    syncApiSessionBinding('tok-res');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('loads, mutates, and persists Modbus PLC & Serial profiles with revision locking', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/settings/execution-resources') && (!init?.method || init.method === 'GET')) {
        return json({
          success: true,
          revision: 3,
          executionResources: { plcProfiles: [], serialProfiles: [] },
        });
      }
      if (url.endsWith('/settings/execution-resources') && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body));
        expect(body.expectedRevision).toBe(3);
        expect(body.plcProfiles).toHaveLength(1);
        expect(body.serialProfiles).toHaveLength(1);
        return json({
          success: true,
          revision: 4,
          message: '执行资源 Profile 已保存。',
          executionResources: {
            plcProfiles: body.plcProfiles,
            serialProfiles: body.serialProfiles,
          },
        });
      }
      return json({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    const store = useExecutionResourcesStore();
    await store.load();
    expect(store.revision).toBe(3);
    expect(store.dirty).toBe(false);

    store.addPlcProfile();
    store.addSerialProfile();
    expect(store.dirty).toBe(true);

    const saved = await store.save();
    expect(saved.revision).toBe(4);
    expect(store.dirty).toBe(false);
    expect(store.draft.plcProfiles[0].protocol).toBe('MODBUS_TCP');
    expect(store.draft.serialProfiles[0].portName).toBe('COM1');
  });

  it('records actualRevision and preserves draft on 409 conflict', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((_input: RequestInfo | URL, init?: RequestInit) => {
        if (!init?.method || init.method === 'GET') {
          return json({
            success: true,
            revision: 2,
            executionResources: { plcProfiles: [], serialProfiles: [] },
          });
        }
        return json(
          {
            errorCode: 'APP_CONFIG_REVISION_CONFLICT',
            actualRevision: 7,
            message: 'Revision conflict',
          },
          409
        );
      })
    );

    const store = useExecutionResourcesStore();
    await store.load();
    store.addSerialProfile();

    await expect(store.save()).rejects.toThrow();
    expect(store.conflictRevision).toBe(7);
    expect(store.dirty).toBe(true);
    expect(store.draft.serialProfiles).toHaveLength(1);
  });
});
