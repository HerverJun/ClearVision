import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { ApiError, isPersistenceConflictError, syncApiSessionBinding } from '@/lib/apiClient';
import { useRuntimeSettingsStore } from '@/stores/runtimeSettings';
import type { RuntimeSettingsDto } from '@/types/runtimeSettings';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function makeRuntime(overrides?: Partial<RuntimeSettingsDto>): RuntimeSettingsDto {
  return {
    autoRun: false,
    autoRunProjectId: null,
    autoRunCameraId: null,
    stopOnConsecutiveNg: 3,
    consecutiveFailureStopThreshold: 0,
    missingMaterialTimeoutSeconds: 120,
    applyProtectionRules: true,
    protectionStopPlcProfileId: null,
    protectionStopPlcAddress: null,
    protectionStopPlcValue: null,
    ...overrides,
  };
}

describe('runtimeSettings store state contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-admin');
    syncApiSessionBinding('tok-admin');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => vi.restoreAllMocks());

  it('loads admin runtime config and recognizes non-admin safeSubset response', async () => {
    let isAdmin = true;
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        if ((init?.method ?? 'GET') === 'GET' && String(input).endsWith('/settings')) {
          return isAdmin
            ? json({
                revision: 4,
                runtime: { ...makeRuntime({ autoRun: true, stopOnConsecutiveNg: 5 }), runtimePreviewPilot: { enabled: true } },
              })
            : json({ safeSubset: true, revision: 4, general: { softwareTitle: 'ClearVision', theme: 'light' } });
        }
        return json({}, 404);
      })
    );

    const store = useRuntimeSettingsStore();
    const loaded = await store.loadSettings();
    expect(loaded).toEqual(makeRuntime({ autoRun: true, stopOnConsecutiveNg: 5 }));
    expect(store.revision).toBe(4);
    expect(store.safeSubset).toBe(false);
    expect(store.degraded).toBe(false);
    expect(store.dirty).toBe(false);

    isAdmin = false;
    expect(await store.loadSettings()).toBeNull();
    expect(store.safeSubset).toBe(true);
    expect(store.revision).toBe(4);
    expect(store.savedConfig).toBeNull();
    expect(store.loaded).toBe(true);
  });

  it('marks degraded state on 503 config failure while preserving lastGood snapshot', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () =>
        json({
          success: false,
          errorCode: 'APP_CONFIG_CORRUPTED',
          message: '配置文件已损坏',
          configStatus: 'Corrupted',
          degraded: true,
          hasLastGood: true,
          revision: 9,
          lastGood: { revision: 9, runtime: makeRuntime({ stopOnConsecutiveNg: 7, missingMaterialTimeoutSeconds: 180 }) },
        }, 503)
      )
    );

    const store = useRuntimeSettingsStore();
    await expect(store.loadSettings()).rejects.toBeInstanceOf(ApiError);
    expect(store.degraded).toBe(true);
    expect(store.loaded).toBe(false);
    expect(store.degradedDetail).toEqual({ message: '配置文件已损坏', configStatus: 'Corrupted', hasLastGood: true });
    expect(store.revision).toBe(9);
    expect(store.savedConfig?.stopOnConsecutiveNg).toBe(7);
    expect(store.config.missingMaterialTimeoutSeconds).toBe(180);
  });

  it('submits runtime saveScope with expectedRevision without runtimePreviewPilot and advances revision', async () => {
    let serverRev = 6;
    const putBodies: Record<string, unknown>[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const method = init?.method ?? 'GET';
        if (method === 'GET' && String(input).endsWith('/settings')) {
          return json({ revision: serverRev, runtime: makeRuntime() });
        }
        if (method === 'PUT' && String(input).endsWith('/settings')) {
          const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
          putBodies.push(body);
          const rt = body.runtime as RuntimeSettingsDto;
          serverRev += 1;
          const normalized = {
            ...rt,
            missingMaterialTimeoutSeconds: rt.missingMaterialTimeoutSeconds === 30 ? 120 : rt.missingMaterialTimeoutSeconds,
          };
          return json({ message: '设置已保存', revision: serverRev, noOp: false, config: { revision: serverRev, runtime: normalized } });
        }
        return json({}, 404);
      })
    );

    const store = useRuntimeSettingsStore();
    await store.loadSettings();
    store.updateConfig({ autoRun: true, stopOnConsecutiveNg: 8, missingMaterialTimeoutSeconds: 30, applyProtectionRules: false });
    expect(store.dirty).toBe(true);

    const saved = await store.saveSettings();
    expect(putBodies[0]).toEqual({
      saveScope: 'runtime',
      expectedRevision: 6,
      runtime: makeRuntime({
        autoRun: true,
        stopOnConsecutiveNg: 8,
        missingMaterialTimeoutSeconds: 30,
        applyProtectionRules: false,
      }),
    });
    expect('runtimePreviewPilot' in (putBodies[0]!.runtime as Record<string, unknown>)).toBe(false);
    expect(saved.revision).toBe(7);
    expect(store.revision).toBe(7);
    expect(store.dirty).toBe(false);
    expect(store.config.missingMaterialTimeoutSeconds).toBe(120);
  });

  it('preserves draft on 409 conflict and 422 validation error, reloads latest, and clears state on reset', async () => {
    let serverRev = 2;
    let serverRuntime = makeRuntime({ stopOnConsecutiveNg: 2 });
    let failMode: 'conflict' | 'validation' = 'conflict';
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const method = init?.method ?? 'GET';
        if (method === 'GET' && String(input).endsWith('/settings')) {
          return json({ revision: serverRev, runtime: serverRuntime });
        }
        if (method === 'PUT' && String(input).endsWith('/settings')) {
          return failMode === 'conflict'
            ? json({ success: false, errorCode: 'APP_CONFIG_REVISION_CONFLICT', message: 'Conflict', actualRevision: 5 }, 409)
            : json({
                success: false,
                errorCode: 'APP_CONFIG_VALIDATION_FAILED',
                message: '校验失败',
                errors: [{ field: 'runtime.stopOnConsecutiveNg', message: 'Stop-on-NG must be between 0 and 100000.' }],
              }, 422);
        }
        return json({}, 404);
      })
    );

    const store = useRuntimeSettingsStore();
    await store.loadSettings();
    store.updateConfig({ stopOnConsecutiveNg: 12, autoRun: true });

    let conflictErr: unknown;
    try { await store.saveSettings(); } catch (err) { conflictErr = err; }
    expect(isPersistenceConflictError(conflictErr)).toBe(true);
    expect(store.conflictRevision).toBe(5);
    expect(store.dirty).toBe(true);
    expect(store.config.stopOnConsecutiveNg).toBe(12);

    failMode = 'validation';
    await expect(store.saveSettings()).rejects.toBeInstanceOf(ApiError);
    expect(store.validationErrors[0]?.field).toBe('runtime.stopOnConsecutiveNg');
    expect(store.config.stopOnConsecutiveNg).toBe(12);

    serverRev = 5;
    serverRuntime = makeRuntime({ stopOnConsecutiveNg: 9, autoRun: false });
    await store.loadSettings();
    expect(store.revision).toBe(5);
    expect(store.conflictRevision).toBeNull();
    expect(store.dirty).toBe(false);

    store.reset();
    expect(store.loaded).toBe(false);
    expect(store.revision).toBeNull();
    expect(store.safeSubset).toBe(false);
    expect(store.degraded).toBe(false);
    expect(store.degradedDetail).toBeNull();
    expect(store.savedConfig).toBeNull();
    expect(store.dirty).toBe(false);
    expect(store.conflictRevision).toBeNull();
    expect(store.validationErrors).toEqual([]);
    expect(store.config).toEqual(makeRuntime({ stopOnConsecutiveNg: 0, consecutiveFailureStopThreshold: 5 }));
  });
});
