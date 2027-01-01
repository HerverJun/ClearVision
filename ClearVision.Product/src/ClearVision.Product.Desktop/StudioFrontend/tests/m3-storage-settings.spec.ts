import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { ApiError, isPersistenceConflictError, syncApiSessionBinding } from '@/lib/apiClient';
import { useStorageSettingsStore } from '@/stores/storageSettings';
import type { DiskUsageDto, StorageSettingsDto } from '@/types/storageSettings';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const makeStorage = (overrides?: Partial<StorageSettingsDto>): StorageSettingsDto => ({
  imageSavePath: 'D:\\VisionData\\Images',
  savePolicy: 'NgOnly',
  retentionDays: 30,
  minFreeSpaceGb: 5,
  ...overrides,
});

const makeDiskUsage = (overrides?: Partial<DiskUsageDto>): DiskUsageDto => ({
  driveName: 'D:\\',
  sourcePath: 'D:\\VisionData\\Images',
  isAccessible: true,
  canWrite: true,
  totalBytes: 500_000_000_000,
  usedBytes: 200_000_000_000,
  freeBytes: 300_000_000_000,
  totalGb: 465.66,
  usedGb: 186.26,
  freeGb: 279.4,
  usedPercent: 40,
  ...overrides,
});

describe('storageSettings store contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-admin');
    syncApiSessionBinding('tok-admin');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => vi.restoreAllMocks());

  it('loads admin settings with disk-usage and records disk-usage error without throwing', async () => {
    const calledUrls: string[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input);
        calledUrls.push(url);
        if (url.endsWith('/settings')) return json({ revision: 3, storage: makeStorage({ minFreeSpaceGb: 8 }) });
        if (url.includes('/settings/disk-usage')) {
          return url.includes('Z%3A') ? json({ error: '磁盘不可用: Z:\\' }, 400) : json(makeDiskUsage());
        }
        return json({}, 404);
      })
    );

    const store = useStorageSettingsStore();
    await store.loadSettings();
    expect(store.loaded).toBe(true);
    expect(store.safeSubset).toBe(false);
    expect(store.revision).toBe(3);
    expect(store.dirty).toBe(false);
    expect(store.config).toEqual(makeStorage({ minFreeSpaceGb: 8 }));
    expect(store.diskUsage?.driveName).toBe('D:\\');
    expect(store.diskUsageError).toBe('');
    expect(calledUrls.some((u) => u.includes('/settings/disk-usage?path=D%3A%5CVisionData%5CImages'))).toBe(true);

    expect(await store.loadDiskUsage('Z:\\Missing')).toBeNull();
    expect(store.diskUsage).toBeNull();
    expect(store.diskUsageError).toContain('磁盘不可用');
  });

  it('handles non-admin safeSubset response without requesting disk-usage', async () => {
    const calledUrls: string[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input);
        calledUrls.push(url);
        return url.endsWith('/settings')
          ? json({ safeSubset: true, revision: 6, general: { softwareTitle: 'CV', theme: 'dark' } })
          : json({}, 404);
      })
    );

    const store = useStorageSettingsStore();
    expect(await store.loadSettings()).toBeNull();
    expect(store.loaded).toBe(true);
    expect(store.safeSubset).toBe(true);
    expect(store.revision).toBe(6);
    expect(store.savedConfig).toBeNull();
    expect(store.diskUsage).toBeNull();
    expect(calledUrls.some((u) => u.includes('/settings/disk-usage'))).toBe(false);
  });

  it('does NOT block saveSettings when diskUsage.canWrite is false, submits minFreeSpaceGb, and refreshes disk usage', async () => {
    let diskChecks = 0;
    const putBodies: Record<string, unknown>[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (method === 'GET' && url.endsWith('/settings')) return json({ revision: 4, storage: makeStorage({ minFreeSpaceGb: 10 }) });
        if (method === 'GET' && url.includes('/settings/disk-usage')) {
          diskChecks += 1;
          return json(makeDiskUsage({ driveName: 'E:\\', sourcePath: 'E:\\ReadOnly\\Images', isAccessible: false, canWrite: false, freeGb: 12.5, usedPercent: 88.5 }));
        }
        if (method === 'PUT' && url.endsWith('/settings')) {
          const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
          putBodies.push(body);
          return json({
            message: '设置已保存',
            revision: 5,
            noOp: false,
            config: { revision: 5, storage: { ...(body.storage as Record<string, unknown>), minFreeSpaceGb: 10 } },
          });
        }
        return json({}, 404);
      })
    );

    const store = useStorageSettingsStore();
    await store.loadSettings();
    expect(store.diskUsage?.canWrite).toBe(false);
    expect(store.diskUsage?.freeGb).toBe(12.5);

    store.updateDraft({ imageSavePath: ' E:\\ReadOnly\\Images ', savePolicy: 'All', retentionDays: 90 });
    expect(store.dirty).toBe(true);

    const saved = await store.saveSettings();
    expect(putBodies).toHaveLength(1);
    expect(putBodies[0]).toEqual({
      saveScope: 'storage',
      expectedRevision: 4,
      storage: { imageSavePath: 'E:\\ReadOnly\\Images', savePolicy: 'All', retentionDays: 90, minFreeSpaceGb: 10 },
    });
    expect((putBodies[0]!.storage as Record<string, unknown>).minFreeSpaceGb).toBe(10);
    expect(saved.revision).toBe(5);
    expect(store.revision).toBe(5);
    expect(store.dirty).toBe(false);
    expect(store.config.minFreeSpaceGb).toBe(10);
    expect(diskChecks).toBe(2);
  });

  it('preserves draft on 409 conflict and 422 validation error, and clears all state on reset', async () => {
    let putStatus: 409 | 422 = 409;
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (method === 'GET' && url.endsWith('/settings')) return json({ revision: 2, storage: makeStorage() });
        if (method === 'GET' && url.includes('/settings/disk-usage')) return json(makeDiskUsage());
        if (method === 'PUT' && url.endsWith('/settings')) {
          return putStatus === 409
            ? json({ errorCode: 'APP_CONFIG_REVISION_CONFLICT', message: 'Conflict', actualRevision: 9 }, 409)
            : json({ errorCode: 'APP_CONFIG_VALIDATION_FAILED', message: 'Invalid', errors: [{ field: 'storage.retentionDays', message: 'Retention days must be between 0 and 3650.' }] }, 422);
        }
        return json({}, 404);
      })
    );

    const store = useStorageSettingsStore();
    await store.loadSettings();
    store.updateDraft({ imageSavePath: 'F:\\Custom', retentionDays: 9999 });

    let conflictErr: unknown;
    try { await store.saveSettings(); } catch (err) { conflictErr = err; }
    expect(isPersistenceConflictError(conflictErr)).toBe(true);
    expect(store.conflictRevision).toBe(9);
    expect(store.dirty).toBe(true);
    expect(store.config.imageSavePath).toBe('F:\\Custom');

    putStatus = 422;
    await expect(store.saveSettings()).rejects.toBeInstanceOf(ApiError);
    expect(store.validationErrors[0]?.field).toBe('storage.retentionDays');
    expect(store.config.retentionDays).toBe(9999);

    store.reset();
    expect(store.loaded).toBe(false);
    expect(store.revision).toBeNull();
    expect(store.safeSubset).toBe(false);
    expect(store.dirty).toBe(false);
    expect(store.savedConfig).toBeNull();
    expect(store.conflictRevision).toBeNull();
    expect(store.validationErrors).toEqual([]);
    expect(store.diskUsage).toBeNull();
    expect(store.diskUsageError).toBe('');
  });
});
