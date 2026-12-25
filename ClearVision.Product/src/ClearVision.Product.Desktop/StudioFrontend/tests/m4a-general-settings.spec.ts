import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { applyStudioTheme, getCurrentTheme } from '@/lib/theme';
import { clearToasts, useToasts } from '@/lib/toast';
import { useAiModelsStore } from '@/stores/aiModels';
import { useAuthStore } from '@/stores/auth';
import { useCameraStore } from '@/stores/camera';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import { useRuntimeSettingsStore } from '@/stores/runtimeSettings';
import { useStorageSettingsStore } from '@/stores/storageSettings';
import { useUsersStore } from '@/stores/users';
import GeneralSettingsTab from '@/components/settings/GeneralSettingsTab.vue';
import SystemResetCard from '@/components/settings/SystemResetCard.vue';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const MOUNT_OPTS = {
  attachTo: document.body,
  global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } },
};
const mockFetch = (h: (m: string, u: string, i?: RequestInit) => Promise<Response> | Response) =>
  vi.stubGlobal(
    'fetch',
    vi.fn((input: RequestInfo | URL, init?: RequestInit) => h(init?.method ?? 'GET', String(input), init))
  );
const clickFlush = async (w: ReturnType<typeof mount>, id: string) => {
  await w.get(`[data-testid="${id}"]`).trigger('click');
  await flushPromises();
};
const isDisabled = (w: ReturnType<typeof mount>, id: string) =>
  w.get(`[data-testid="${id}"]`).attributes('disabled') !== undefined;

function seedAuth(capabilities: string[], minLen = 10) {
  const auth = useAuthStore();
  auth.token = 'tok-test';
  auth.user = {
    username: capabilities.length ? 'admin' : 'operator',
    displayName: capabilities.length ? '管理员' : '操作员',
    role: capabilities.length ? 'admin' : 'operator',
    capabilities,
    passwordPolicy: { minimumLength: minLen },
  };
  return auth;
}

describe('M4A-1: generalSettings store, GeneralSettingsTab & SystemResetCard', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    clearToasts();
    window.sessionStorage.clear();
    window.localStorage.clear();
    syncApiSessionBinding('tok-test');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    applyStudioTheme('light', { persist: false });
  });
  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('saves softwareTitle without theme or autoStart and never reverts local window theme', async () => {
    let isAdmin = true;
    const putBodies: Record<string, unknown>[] = [];
    mockFetch((method, url, init) => {
      if (method === 'GET' && url.endsWith('/settings')) {
        return isAdmin
          ? json({ revision: 4, general: { softwareTitle: '产线站 A', theme: 'dark', autoStart: true } })
          : json({ safeSubset: true, revision: 4, general: { softwareTitle: '产线站 A', theme: 'dark' } });
      }
      if (method === 'PUT' && url.endsWith('/settings')) {
        const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
        putBodies.push(body);
        return json({
          message: '设置已保存',
          revision: 5,
          noOp: false,
          config: { revision: 5, general: { ...(body.general as { softwareTitle: string }), theme: 'dark', autoStart: true } },
        });
      }
      return json({}, 404);
    });

    const store = useGeneralSettingsStore();
    await store.load();
    expect([store.revision, store.safeSubset, getCurrentTheme()]).toEqual([4, false, 'light']);

    store.updateDraft({ softwareTitle: '  视觉站 B  ' });
    const saved = await store.save();
    expect(putBodies[0]).toEqual({
      expectedRevision: 4,
      saveScope: 'general',
      general: { softwareTitle: '视觉站 B' },
    });
    expect('autoStart' in (putBodies[0]!.general as Record<string, unknown>)).toBe(false);
    expect('theme' in (putBodies[0]!.general as Record<string, unknown>)).toBe(false);
    expect([saved.revision, document.documentElement.dataset.theme, document.title]).toEqual([5, 'light', '视觉站 B']);

    isAdmin = false;
    await store.load();
    expect(store.safeSubset).toBe(true);
    store.reset();
    expect([store.loaded, store.revision, store.conflictRevision]).toEqual([false, null, null]);
  });

  it('merges dirty softwareTitle on 409 refresh, hides dead autoStart/password UI, and lets non-admin toggle theme', async () => {
    seedAuth([Capabilities.SETTINGS_UPDATE]);
    let serverRev = 4;
    let serverTitle = '原始标题';
    const putBodies: Record<string, unknown>[] = [];
    mockFetch((method, url, init) => {
      if (method === 'GET' && url.endsWith('/settings')) {
        return json({ revision: serverRev, general: { softwareTitle: serverTitle, theme: 'dark', autoStart: true } });
      }
      if (method === 'PUT' && url.endsWith('/settings')) {
        const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
        putBodies.push(body);
        if (body.expectedRevision !== serverRev) {
          return json({ errorCode: 'APP_CONFIG_REVISION_CONFLICT', actualRevision: serverRev }, 409);
        }
        serverTitle = (body.general as { softwareTitle: string }).softwareTitle;
        return json({ message: '设置已保存', revision: ++serverRev, noOp: false, config: { revision: serverRev, general: { softwareTitle: serverTitle } } });
      }
      return json({}, 404);
    });

    const wrapper = mount(GeneralSettingsTab, MOUNT_OPTS);
    await flushPromises();
    expect(wrapper.find('[data-testid="general-auto-start-checkbox"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="btn-general-change-password"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="btn-general-reset-all"]').exists()).toBe(false);

    const store = useGeneralSettingsStore();
    serverRev = 9;
    await wrapper.get('[data-testid="general-software-title-input"]').setValue('B 的新标题');
    await clickFlush(wrapper, 'btn-general-save');
    expect([store.conflictRevision, store.revision]).toEqual([9, 4]);
    await clickFlush(wrapper, 'btn-general-refresh-latest');
    expect([store.revision, store.conflictRevision, store.draft.softwareTitle]).toEqual([9, null, 'B 的新标题']);
    await clickFlush(wrapper, 'btn-general-save');
    expect(putBodies[1]).toEqual({ expectedRevision: 9, saveScope: 'general', general: { softwareTitle: 'B 的新标题' } });
    expect(store.revision).toBe(10);
    wrapper.unmount();

    // 非管理员：软件标题禁用保存，但本地外观主题选择器保持可用
    seedAuth([]);
    mockFetch(() => json({ safeSubset: true, revision: 3, general: { softwareTitle: 'ClearVision', theme: 'dark' } }));
    const roWrapper = mount(GeneralSettingsTab, MOUNT_OPTS);
    await flushPromises();
    expect([
      roWrapper.find('[data-testid="general-readonly-banner"]').exists(),
      isDisabled(roWrapper, 'btn-general-save'),
      isDisabled(roWrapper, 'general-theme-select'),
    ]).toEqual([true, true, false]);
    roWrapper.unmount();
  });

  it('SystemResetCard handles reset + cross-store invalidation, CAMERA_RUNTIME_CONFLICT, 409, and 503 partial reset', async () => {
    const auth = seedAuth([Capabilities.SETTINGS_UPDATE, Capabilities.SETTINGS_RESET], 12);
    let resetMode: 'ok' | 'camera' | '409' | '503' = 'ok';
    let getMode: 'init' | 'fail' | 'committed' = 'init';
    let serverRev = 6;
    mockFetch((method, url) => {
      if (method === 'GET' && url.endsWith('/settings')) {
        if (getMode === 'fail') return json({ message: 'read failed' }, 503);
        if (getMode === 'committed') {
          return json({ revision: 11, general: { softwareTitle: 'ClearVision 检测站', theme: 'dark' }, security: { passwordMinLength: 6 } });
        }
        return json({ revision: serverRev, general: { softwareTitle: '当前标题', theme: 'dark' }, security: { passwordMinLength: 12 } });
      }
      if (method === 'POST' && url.endsWith('/settings/reset')) {
        if (resetMode === 'ok') {
          serverRev = 7;
          return json({
            message: '已恢复默认值',
            revision: 7,
            resetScope: ['appConfig', 'aiModels'],
            config: { revision: 7, general: { softwareTitle: 'ClearVision 检测站', theme: 'dark' }, security: { passwordMinLength: 6 } },
          });
        }
        if (resetMode === 'camera') return json({ errorCode: 'CAMERA_RUNTIME_CONFLICT', message: 'Camera active.' }, 409);
        if (resetMode === '409') return json({ errorCode: 'APP_CONFIG_REVISION_CONFLICT', actualRevision: 9 }, 409);
        return json({ errorCode: 'AI_CONFIG_WRITE_FAILED', publicMessage: 'AI 写入失败', appConfigCommitted: true, appConfigRevision: 11 }, 503);
      }
      return json({}, 404);
    });

    // 预置其他设置 Store 脏/已加载缓存，验证 resetAll 会全部失效重置
    const camera = useCameraStore();
    const comm = useCommunicationProfilesStore();
    const runtime = useRuntimeSettingsStore();
    const storage = useStorageSettingsStore();
    const users = useUsersStore();
    const ai = useAiModelsStore();
    camera.configRevision = 6;
    comm.revision = 6;
    comm.dirty = true;
    runtime.loaded = true;
    storage.loaded = true;
    users.loaded = true;
    ai.selectedProviderId = 'p-old';

    const wrapper = mount(SystemResetCard, MOUNT_OPTS);
    await flushPromises();
    const store = useGeneralSettingsStore();
    await wrapper.get('[data-testid="btn-general-reset-all"]').trigger('click');
    expect(wrapper.get('[data-testid="general-reset-confirm-dialog"]').text()).toMatch(/密码最小长度恢复为 6 位.*登录失败锁定阈值恢复为 5 次/);
    await clickFlush(wrapper, 'btn-general-reset-confirm');
    expect([store.revision, auth.passwordPolicy.minimumLength, getCurrentTheme()]).toEqual([7, 6, 'light']);
    expect([camera.configRevision, comm.revision, comm.dirty, runtime.loaded, storage.loaded, users.loaded, ai.selectedProviderId]).toEqual([
      null, null, false, false, false, false, null,
    ]);

    // 409 CAMERA_RUNTIME_CONFLICT
    clearToasts();
    resetMode = 'camera';
    await wrapper.get('[data-testid="btn-general-reset-all"]').trigger('click');
    await clickFlush(wrapper, 'btn-general-reset-confirm');
    expect([store.conflictRevision, wrapper.find('[data-testid="general-conflict-banner"]').exists()]).toEqual([null, false]);
    expect(wrapper.get('[data-testid="general-error-banner"]').text()).toContain('停止相机采集');
    expect(useToasts().items.at(-1)).toMatchObject({ tone: 'error', message: expect.stringContaining('停止相机采集') });

    // 409 APP_CONFIG_REVISION_CONFLICT
    resetMode = '409';
    await expect(store.resetAll()).rejects.toMatchObject({ status: 409 });
    expect([store.revision, store.conflictRevision]).toEqual([7, 9]);

    // 503 appConfigCommitted 锁定 + 刷新后解锁（不覆盖本机浅色主题）
    resetMode = '503';
    await wrapper.get('[data-testid="btn-general-reset-all"]').trigger('click');
    await clickFlush(wrapper, 'btn-general-reset-confirm');
    expect(isDisabled(wrapper, 'btn-general-reset-all')).toBe(true);
    getMode = 'fail';
    await clickFlush(wrapper, 'btn-general-partial-refresh');
    expect([wrapper.find('[data-testid="general-partial-reset-banner"]').exists(), isDisabled(wrapper, 'btn-general-reset-all')]).toEqual([true, true]);
    getMode = 'committed';
    await clickFlush(wrapper, 'btn-general-partial-refresh');
    expect([wrapper.find('[data-testid="general-partial-reset-banner"]').exists(), isDisabled(wrapper, 'btn-general-reset-all')]).toEqual([false, false]);
    expect([store.revision, auth.passwordPolicy.minimumLength, getCurrentTheme()]).toEqual([11, 6, 'light']);
    wrapper.unmount();
  });

  it('ignores stale hydrateFromShell and load responses that finish after newer load, user edits, or save', async () => {
    let resolveShellGet!: (res: Response) => void;
    let resolveStaleLoad!: (res: Response) => void;
    let getCount = 0;
    mockFetch((method, url, init) => {
      if (method === 'GET' && url.endsWith('/settings')) {
        getCount += 1;
        if (getCount === 1) {
          return new Promise<Response>((resolve) => {
            resolveShellGet = resolve;
          });
        }
        if (getCount === 3) {
          return new Promise<Response>((resolve) => {
            resolveStaleLoad = resolve;
          });
        }
        return json({ revision: 4, general: { softwareTitle: '最新标题' } });
      }
      if (method === 'PUT' && url.endsWith('/settings')) {
        const body = JSON.parse(String(init?.body)) as { general: { softwareTitle: string } };
        return json({
          message: '设置已保存',
          revision: 5,
          noOp: false,
          config: { revision: 5, general: body.general },
        });
      }
      return json({}, 404);
    });

    const store = useGeneralSettingsStore();
    const shellHydratePromise = store.hydrateFromShell();
    expect(store.loading).toBe(true);

    // 常规设置页发起较晚但更快返回的 load()，用户随即开始编辑
    await store.load({ preserveDirtyFields: true });
    store.updateDraft({ softwareTitle: '编辑中未保存标题' });
    expect([store.loading, store.dirty, store.revision]).toEqual([false, true, 4]);

    // 迟到的 shell 水合响应必须丢弃，不得清空用户未保存编辑或回滚 revision
    resolveShellGet(json({ revision: 3, general: { softwareTitle: '过期旧标题' } }));
    await shellHydratePromise;
    expect([store.loading, store.dirty, store.revision, store.draft.softwareTitle]).toEqual([
      false,
      true,
      4,
      '编辑中未保存标题',
    ]);

    // 若另一个 load 在途期间用户完成保存，该迟到 load 同样不得回滚已保存的 revision 与标题
    const staleLoadPromise = store.load({ preserveDirtyFields: true });
    await store.save();
    resolveStaleLoad(json({ revision: 4, general: { softwareTitle: '保存前快照' } }));
    await staleLoadPromise;
    expect([store.revision, store.config.softwareTitle, store.draft.softwareTitle]).toEqual([
      5,
      '编辑中未保存标题',
      '编辑中未保存标题',
    ]);
  });
});
