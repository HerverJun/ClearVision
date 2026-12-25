import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { nextTick } from 'vue';
import DatabaseMaintenanceTab from '@/components/settings/DatabaseMaintenanceTab.vue';
import { ApiError, describeApiError, syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { clearToasts, useToasts } from '@/lib/toast';
import { useAuthStore } from '@/stores/auth';
import { useDatabaseMaintenanceStore } from '@/stores/databaseMaintenance';
import { KNOWN_DATABASE_TABLES, type VisionDatabaseStatus } from '@/types/databaseMaintenance';

const ALL_DB_CAPS = [Capabilities.DATABASE_STATUS_READ, Capabilities.DATABASE_BACKUP, Capabilities.DATABASE_REPAIR, Capabilities.DATABASE_RESTORE, Capabilities.DATABASE_CLEANUP];
const jsonRes = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const byTestId = <T extends HTMLElement = HTMLElement>(id: string) => document.body.querySelector(`[data-testid="${id}"]`) as T | null;
const clickTestId = (id: string) => byTestId<HTMLButtonElement>(id)!.click();
const clickAndFlush = async (id: string) => { clickTestId(id); await flushPromises(); };

function makeStatus(overrides: Partial<VisionDatabaseStatus> = {}): VisionDatabaseStatus {
  const rowCounts: Record<string, number> = {};
  KNOWN_DATABASE_TABLES.forEach((t, i) => { rowCounts[t.key] = (i + 1) * 10; });
  return {
    databasePath: 'C:\\Data\\clearvision.db', exists: true, state: 'NeedsRepair',
    schemaVersion: 5, currentSchemaVersion: 6, appliedMigrations: ['001_init'],
    pendingMigrations: ['006_add_index'], missingSchemaItems: ['index:IX_InspectionResults_Time'],
    integrityCheck: 'ok', foreignKeyViolationCount: 2, rowCounts,
    issues: ['Pending migration 006_add_index', '2 foreign key violations detected'],
    databaseSizeBytes: 2 * 1024 * 1024, walSizeBytes: 512 * 1024,
    backupRootDirectory: 'C:\\Data\\database-backups', packageRootDirectory: 'C:\\Data\\packages',
    packageFileCount: 7, defaultCleanupRetentionDays: 30, ...overrides,
  };
}

describe('M4A-1 DatabaseMaintenanceTab & store contracts', () => {
  let wrapper: VueWrapper | null = null;

  beforeEach(() => {
    setActivePinia(createPinia());
    clearToasts();
    window.sessionStorage.setItem('cv_auth_token', 'tok-admin');
    syncApiSessionBinding('tok-admin');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    const auth = useAuthStore();
    auth.token = 'tok-admin';
    auth.user = { username: 'admin', displayName: 'Admin', role: 'Admin', capabilities: ALL_DB_CAPS };
  });

  afterEach(() => { wrapper?.unmount(); wrapper = null; document.body.innerHTML = ''; vi.restoreAllMocks(); });

  it('loads GET /settings/database/status and renders metrics, 12 table rowCounts, and issues', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) =>
      String(input).endsWith('/settings/database/status') ? jsonRes(makeStatus()) : jsonRes({}, 404)));
    wrapper = mount(DatabaseMaintenanceTab, { attachTo: document.body });
    await flushPromises();
    expect(byTestId('db-state-badge')?.textContent).toContain('NeedsRepair');
    expect(byTestId('db-schema-version')?.textContent).toContain('5 / 6');
    expect(byTestId('db-size-summary')?.textContent).toContain('2.0 MB / WAL 512.0 KB');
    expect(byTestId('db-fk-violations')?.textContent?.trim()).toBe('2');
    expect(byTestId('db-issues-list')?.textContent).toContain('Pending migration 006_add_index');
    expect(byTestId('system-reset-card')).not.toBeNull();
    expect(KNOWN_DATABASE_TABLES).toHaveLength(12);
    KNOWN_DATABASE_TABLES.forEach((t, i) =>
      expect(byTestId(`db-table-count-${t.key}`)?.textContent).toContain(String((i + 1) * 10)));
  });

  it('returns direct POST results from backup/cleanup and shows only non-blocking banner (no warning toast) on post-write status GET failure', async () => {
    let failStatusGet = false;
    const backupPath = 'C:\\Data\\database-backups\\clearvision-manual-20261205.zip';
    const healthy = makeStatus({ state: 'Healthy', schemaVersion: 6, pendingMigrations: [], foreignKeyViolationCount: 0, issues: [] });
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (method === 'GET' && url.endsWith('/settings/database/status')) {
        return failStatusGet ? jsonRes({ message: 'status timeout' }, 503) : jsonRes(makeStatus());
      }
      if (method === 'POST' && url.endsWith('/settings/database/backup')) {
        return jsonRes({ backupPath, createdAtUtc: '2026-12-05T10:00:00Z', sizeBytes: 3 * 1024 * 1024, databaseSizeBytes: 2 * 1024 * 1024, packageFileCount: 7, packageBytes: 1024 * 1024 });
      }
      if (method === 'POST' && url.endsWith('/settings/database/repair')) return jsonRes(healthy);
      if (method === 'POST' && url.endsWith('/settings/database/cleanup')) {
        return jsonRes({ retentionDays: 30, cutoffUtc: '2026-11-05T00:00:00Z', deletedRows: { InspectionResults: 9 } });
      }
      return jsonRes({}, 404);
    }));
    wrapper = mount(DatabaseMaintenanceTab, { attachTo: document.body });
    await flushPromises();
    const store = useDatabaseMaintenanceStore();

    // 备份 POST 成功，状态 GET 失败：仅非阻断横幅提示，不弹重复 warning toast
    failStatusGet = true;
    clearToasts();
    await clickAndFlush('btn-db-backup');
    expect([byTestId('db-error-banner'), byTestId('db-backup-result-path')?.textContent?.trim()]).toEqual([null, backupPath]);
    expect(byTestId('db-status-refresh-warning')?.textContent).toContain('刷新状态');
    expect(useToasts().items.filter((t) => t.tone === 'warning')).toHaveLength(0);
    expect(useToasts().items.some((t) => t.tone === 'success')).toBe(true);

    failStatusGet = false;
    await clickAndFlush('btn-db-refresh');
    expect(byTestId('db-status-refresh-warning')).toBeNull();

    // 清理 POST 成功，状态 GET 失败：同样仅横幅提示且无重复 warning toast，且确认框明确展示默认保留天数
    failStatusGet = true;
    clearToasts();
    clickTestId('btn-db-cleanup');
    await nextTick();
    expect(byTestId('db-confirm-cleanup-retention')?.textContent).toContain('30 天');
    await clickAndFlush('btn-db-confirm-submit');
    expect([byTestId('db-error-banner'), byTestId('db-cleanup-result')?.textContent?.includes('共删除 9 行'), byTestId('db-status-refresh-warning')?.textContent?.includes('刷新状态')]).toEqual([null, true, true]);
    expect(useToasts().items.filter((t) => t.tone === 'warning')).toHaveLength(0);

    // Store 直接返回 POST 结果对象，并在 statusRefreshError 保存刷新异常
    expect((await store.backup()).backupPath).toBe(backupPath);
    expect((await store.cleanup(30)).retentionDays).toBe(30);
    expect(store.statusRefreshError).toBeInstanceOf(ApiError);

    clickTestId('btn-db-fill-restore-path');
    await nextTick();
    expect(byTestId<HTMLInputElement>('db-restore-path-input')!.value).toBe(backupPath);
    await clickAndFlush('btn-db-repair');
    expect([byTestId('db-state-badge')?.textContent?.includes('Healthy'), byTestId('db-status-refresh-warning')]).toEqual([true, null]);
  });

  it('requires Reka Dialog confirmation before posting restore or cleanup and sends exact payloads', async () => {
    const posts: Array<{ url: string; body: unknown }> = [];
    const targetPath = 'C:\\Data\\database-backups\\snap-01.zip';
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const body = init?.body ? JSON.parse(String(init.body)) : undefined;
      if (method === 'POST') posts.push({ url, body });
      if (method === 'GET' && url.endsWith('/settings/database/status')) return jsonRes(makeStatus({ state: 'Healthy', issues: [] }));
      if (method === 'POST' && url.endsWith('/settings/database/restore')) {
        return jsonRes({ restoredDatabasePath: 'C:\\Data\\clearvision.db', backupPath: targetPath, safetyBackupPath: 'C:\\Data\\database-backups\\pre-restore.zip', restoredPackageFileCount: 5, status: makeStatus({ state: 'Healthy', packageFileCount: 5, issues: [] }) });
      }
      if (method === 'POST' && url.endsWith('/settings/database/cleanup')) {
        return jsonRes({ retentionDays: (body as { retentionDays?: number })?.retentionDays ?? 30, cutoffUtc: '2026-11-05T00:00:00Z', deletedRows: { InspectionResults: 12, Defects: 4 } });
      }
      return jsonRes({}, 404);
    }));
    wrapper = mount(DatabaseMaintenanceTab, { attachTo: document.body });
    await flushPromises();
    await wrapper.find('[data-testid="db-restore-path-input"]').setValue(targetPath);
    clickTestId('btn-db-restore');
    await nextTick();
    expect(posts).toHaveLength(0);
    await clickAndFlush('btn-db-confirm-submit');
    expect(posts[0]).toEqual({ url: 'http://localhost:5000/api/settings/database/restore', body: { backupPath: targetPath } });
    expect(byTestId('db-restore-result')?.textContent).toContain('pre-restore.zip');

    await wrapper.find('[data-testid="db-cleanup-days-input"]').setValue('14');
    clickTestId('btn-db-cleanup');
    await nextTick();
    expect(byTestId('db-confirm-cleanup-retention')?.textContent).toContain('14 天');
    await clickAndFlush('btn-db-confirm-submit');
    expect(posts[1]).toEqual({ url: 'http://localhost:5000/api/settings/database/cleanup', body: { retentionDays: 14 } });
  });

  it('submits the exact displayed default retention days on blank cleanup and refreshes status after system reset', async () => {
    const auth = useAuthStore();
    auth.user = {
      ...auth.user!,
      capabilities: [...ALL_DB_CAPS, Capabilities.SETTINGS_UPDATE, Capabilities.SETTINGS_RESET],
    };
    let serverDefaultDays = 365;
    let statusGets = 0;
    const cleanupPayloads: unknown[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const body = init?.body ? JSON.parse(String(init.body)) : undefined;
      if (method === 'GET' && url.endsWith('/settings/database/status')) {
        statusGets += 1;
        return jsonRes(makeStatus({ state: 'Healthy', issues: [], defaultCleanupRetentionDays: serverDefaultDays }));
      }
      if (method === 'GET' && url.endsWith('/settings')) {
        return jsonRes({ revision: 6, general: { softwareTitle: 'ClearVision' }, security: { passwordMinLength: 8 } });
      }
      if (method === 'POST' && url.endsWith('/settings/reset')) {
        serverDefaultDays = 30;
        return jsonRes({
          message: '已恢复默认值',
          revision: 7,
          resetScope: ['appConfig', 'aiModels'],
          config: { revision: 7, general: { softwareTitle: 'ClearVision' }, security: { passwordMinLength: 6 } },
        });
      }
      if (method === 'POST' && url.endsWith('/settings/database/cleanup')) {
        cleanupPayloads.push(body);
        return jsonRes({ retentionDays: (body as { retentionDays?: number })?.retentionDays ?? 30, cutoffUtc: '2026-11-05T00:00:00Z', deletedRows: { InspectionResults: 3 } });
      }
      return jsonRes({}, 404);
    }));

    wrapper = mount(DatabaseMaintenanceTab, { attachTo: document.body });
    await flushPromises();
    expect(statusGets).toBe(1);

    // 留空打开确认弹窗时捕获展示的 365 天，即便此时服务端默认值被其他会话改小，仍显式按确认的 365 天提交
    clickTestId('btn-db-cleanup');
    await nextTick();
    expect(byTestId('db-confirm-cleanup-retention')?.textContent).toContain('365 天');
    serverDefaultDays = 30;
    await clickAndFlush('btn-db-confirm-submit');
    expect(cleanupPayloads[0]).toEqual({ retentionDays: 365 });

    // 在同页执行全局「恢复默认设置」后，自动刷新数据库状态，默认保留天数更新为 30
    const statusGetsBeforeReset = statusGets;
    clickTestId('btn-general-reset-all');
    await nextTick();
    await clickAndFlush('btn-general-reset-confirm');
    expect(statusGets).toBeGreaterThan(statusGetsBeforeReset);
    clickTestId('btn-db-cleanup');
    await nextTick();
    expect(byTestId('db-confirm-cleanup-retention')?.textContent).toContain('30 天');
  });

  it('displays 503/400 errors, shows missing-backup message on restore 404, and resets store cleanly', async () => {
    let mode: 'ok' | '503' | '400' | '404' = '503';
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (mode === '503' && url.endsWith('/database/status')) return jsonRes({ errorCode: 'DB_RECOVERY_REQUIRED', publicMessage: 'DB locked' }, 503);
      if (mode === '400' && init?.method === 'POST' && url.endsWith('/database/repair')) return jsonRes({ error: 'Database repair rejected.' }, 400);
      if (mode === '404' && init?.method === 'POST' && url.endsWith('/database/restore')) return jsonRes({ error: 'Backup archive missing.' }, 404);
      return jsonRes(makeStatus({ state: 'Healthy', issues: [] }));
    }));
    wrapper = mount(DatabaseMaintenanceTab, { attachTo: document.body });
    await flushPromises();
    expect(byTestId('db-error-banner')?.textContent?.trim()).toBe('DB locked');

    mode = '400';
    await clickAndFlush('btn-db-repair');
    expect(byTestId('db-error-banner')?.textContent?.trim()).toBe(describeApiError(new ApiError('Database repair rejected.', { status: 400 })));

    mode = '404';
    clearToasts();
    await wrapper.find('[data-testid="db-restore-path-input"]').setValue('C:\\missing.zip');
    clickTestId('btn-db-restore');
    await nextTick();
    await clickAndFlush('btn-db-confirm-submit');
    const restore404Text = byTestId('db-error-banner')?.textContent?.trim() ?? '';
    expect(restore404Text).toContain('找不到指定的备份文件');
    expect(restore404Text).not.toContain('工程不存在');
    expect(useToasts().items.at(-1)).toMatchObject({ tone: 'error', message: expect.stringContaining('找不到指定的备份文件') });

    mode = 'ok';
    await clickAndFlush('btn-db-refresh');
    expect(byTestId('db-error-banner')).toBeNull();
    const store = useDatabaseMaintenanceStore();
    store.reset();
    expect([store.status, store.lastBackupResult, store.lastRestoreResult, store.lastCleanupResult, store.statusRefreshError]).toEqual([null, null, null, null, null]);
  });
});
