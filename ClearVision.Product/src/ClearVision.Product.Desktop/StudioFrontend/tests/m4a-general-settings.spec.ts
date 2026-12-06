import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { applyStudioTheme } from '@/lib/theme';
import { clearToasts, useToasts } from '@/lib/toast';
import { useAuthStore } from '@/stores/auth';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import ChangePasswordDialog from '@/components/shell/ChangePasswordDialog.vue';
import GeneralSettingsTab from '@/components/settings/GeneralSettingsTab.vue';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const MOUNT_OPTS = { attachTo: document.body, global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } } };
const mockFetch = (h: (m: string, u: string, i?: RequestInit) => Promise<Response> | Response) =>
  vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => h(init?.method ?? 'GET', String(input), init)));
const clickFlush = async (w: ReturnType<typeof mount>, id: string) => { await w.get(`[data-testid="${id}"]`).trigger('click'); await flushPromises(); };
const isDisabled = (w: ReturnType<typeof mount>, id: string) => w.get(`[data-testid="${id}"]`).attributes('disabled') !== undefined;

function seedAuth(capabilities: string[], minLen = 10) {
  const auth = useAuthStore();
  auth.token = 'tok-test';
  auth.user = { username: capabilities.length ? 'admin' : 'operator', displayName: capabilities.length ? '管理员' : '操作员', role: capabilities.length ? 'admin' : 'operator', capabilities, passwordPolicy: { minimumLength: minLen } };
  return auth;
}

describe('M4A-1: generalSettings store & GeneralSettingsTab', () => {
  beforeEach(() => {
    setActivePinia(createPinia()); clearToasts(); window.sessionStorage.clear(); window.localStorage.clear();
    syncApiSessionBinding('tok-test');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    applyStudioTheme('dark', { persist: false });
  });
  afterEach(() => { vi.restoreAllMocks(); document.body.innerHTML = ''; });

  it('loads admin/safeSubset config, saves draft without autoStart, and resets store', async () => {
    let isAdmin = true;
    const putBodies: Record<string, unknown>[] = [];
    mockFetch((method, url, init) => {
      if (method === 'GET' && url.endsWith('/settings')) {
        return isAdmin ? json({ revision: 4, general: { softwareTitle: '产线站 A', theme: 'dark', autoStart: true } }) : json({ safeSubset: true, revision: 4, general: { softwareTitle: '产线站 A', theme: 'light' } });
      }
      if (method === 'PUT' && url.endsWith('/settings')) {
        const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
        putBodies.push(body);
        return json({ message: '设置已保存', revision: 5, noOp: false, config: { revision: 5, general: { ...(body.general as { softwareTitle: string; theme: 'light' | 'dark' }), autoStart: true } } });
      }
      return json({}, 404);
    });
    const store = useGeneralSettingsStore();
    await store.load();
    expect([store.revision, store.safeSubset]).toEqual([4, false]);
    store.updateDraft({ softwareTitle: '  视觉站 B  ', theme: 'light' });
    const saved = await store.save();
    expect(putBodies[0]).toEqual({ expectedRevision: 4, saveScope: 'general', general: { softwareTitle: '视觉站 B', theme: 'light' } });
    expect('autoStart' in (putBodies[0]!.general as Record<string, unknown>)).toBe(false);
    expect([saved.revision, document.documentElement.dataset.theme]).toEqual([5, 'light']);
    isAdmin = false;
    await store.load();
    expect(store.safeSubset).toBe(true);
    store.reset();
    expect([store.loaded, store.revision, store.conflictRevision]).toEqual([false, null, null]);
  });

  it('merges only dirty fields on 409 refresh and top reload', async () => {
    seedAuth([Capabilities.SETTINGS_UPDATE, Capabilities.SETTINGS_RESET]);
    let serverRev = 4;
    let serverGeneral = { softwareTitle: '原始标题', theme: 'dark' as 'dark' | 'light', autoStart: true };
    const putBodies: Record<string, unknown>[] = [];
    mockFetch((method, url, init) => {
      if (method === 'GET' && url.endsWith('/settings')) return json({ revision: serverRev, general: serverGeneral });
      if (method === 'PUT' && url.endsWith('/settings')) {
        const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
        putBodies.push(body);
        if (body.expectedRevision !== serverRev) return json({ errorCode: 'APP_CONFIG_REVISION_CONFLICT', actualRevision: serverRev }, 409);
        serverGeneral = { ...(body.general as { softwareTitle: string; theme: 'dark' | 'light' }), autoStart: true };
        return json({ message: '设置已保存', revision: ++serverRev, noOp: false, config: { revision: serverRev, general: serverGeneral } });
      }
      return json({}, 404);
    });
    const wrapper = mount(GeneralSettingsTab, MOUNT_OPTS);
    await flushPromises();
    const store = useGeneralSettingsStore();
    serverRev = 9;
    serverGeneral = { softwareTitle: '原始标题', theme: 'light', autoStart: true };
    await wrapper.get('[data-testid="general-software-title-input"]').setValue('B 的新标题');
    await clickFlush(wrapper, 'btn-general-save');
    expect([store.conflictRevision, store.revision]).toEqual([9, 4]);
    await clickFlush(wrapper, 'btn-general-refresh-latest');
    expect([store.revision, store.conflictRevision]).toEqual([9, null]);
    expect(store.draft).toEqual({ softwareTitle: 'B 的新标题', theme: 'light' });
    await clickFlush(wrapper, 'btn-general-reload');
    expect(store.draft).toEqual({ softwareTitle: 'B 的新标题', theme: 'light' });
    await clickFlush(wrapper, 'btn-general-save');
    expect(putBodies[1]).toEqual({ expectedRevision: 9, saveScope: 'general', general: { softwareTitle: 'B 的新标题', theme: 'light' } });
    expect(store.revision).toBe(10);
    wrapper.unmount();
  });

  it('handles reset CAMERA_RUNTIME_CONFLICT, 409 revision conflict, and 503 partial-reset lock + theme/policy refresh', async () => {
    const auth = seedAuth([Capabilities.SETTINGS_UPDATE, Capabilities.SETTINGS_RESET], 12);
    let resetMode: 'ok' | 'camera' | '409' | '503' = 'ok';
    let getMode: 'init' | 'fail' | 'committed' = 'init';
    let serverRev = 6;
    let serverGeneral = { softwareTitle: '当前标题', theme: 'light' as 'dark' | 'light', autoStart: false };
    let getCount = 0;
    const putBodies: Record<string, unknown>[] = [];
    mockFetch((method, url, init) => {
      if (method === 'GET' && url.endsWith('/settings')) {
        getCount += 1;
        if (getMode === 'fail') return json({ message: 'read failed' }, 503);
        if (getMode === 'committed') return json({ revision: 11, general: { softwareTitle: 'ClearVision 检测站', theme: 'dark', autoStart: false }, security: { passwordMinLength: 6 } });
        return json({ revision: serverRev, general: serverGeneral, security: { passwordMinLength: 12 } });
      }
      if (method === 'PUT' && url.endsWith('/settings')) {
        const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
        putBodies.push(body);
        if (body.expectedRevision !== serverRev) return json({ errorCode: 'APP_CONFIG_REVISION_CONFLICT', actualRevision: serverRev }, 409);
        serverGeneral = { ...(body.general as { softwareTitle: string; theme: 'dark' | 'light' }), autoStart: false };
        return json({ revision: ++serverRev, config: { revision: serverRev, general: serverGeneral } });
      }
      if (method === 'POST' && url.endsWith('/settings/reset')) {
        if (resetMode === 'ok') {
          serverRev = 7;
          serverGeneral = { softwareTitle: 'ClearVision 检测站', theme: 'dark', autoStart: false };
          return json({ message: '已恢复默认值', revision: 7, resetScope: ['appConfig', 'aiModels'], config: { revision: 7, general: serverGeneral, security: { passwordMinLength: 6 } } });
        }
        if (resetMode === 'camera') return json({ errorCode: 'CAMERA_RUNTIME_CONFLICT', message: 'Camera preview or acquisition is active.' }, 409);
        if (resetMode === '409') return json({ errorCode: 'APP_CONFIG_REVISION_CONFLICT', actualRevision: serverRev }, 409);
        return json({ errorCode: 'AI_CONFIG_WRITE_FAILED', publicMessage: 'AI 写入失败', appConfigCommitted: true, appConfigRevision: 11 }, 503);
      }
      return json({}, 404);
    });

    const wrapper = mount(GeneralSettingsTab, MOUNT_OPTS);
    await flushPromises();
    const store = useGeneralSettingsStore();
    await wrapper.get('[data-testid="btn-general-reset-all"]').trigger('click');
    expect(wrapper.get('[data-testid="general-reset-confirm-dialog"]').text()).toMatch(/密码最小长度恢复为 6 位.*登录失败锁定阈值恢复为 5 次/);
    await clickFlush(wrapper, 'btn-general-reset-confirm');
    expect([store.revision, auth.passwordPolicy.minimumLength]).toEqual([7, 6]);

    // 409 CAMERA_RUNTIME_CONFLICT：不设 conflictRevision、不显示版本冲突横幅，保留停止相机采集指引
    clearToasts();
    resetMode = 'camera';
    await wrapper.get('[data-testid="btn-general-reset-all"]').trigger('click');
    await clickFlush(wrapper, 'btn-general-reset-confirm');
    expect([store.conflictRevision, wrapper.find('[data-testid="general-conflict-banner"]').exists()]).toEqual([null, false]);
    expect(wrapper.get('[data-testid="general-error-banner"]').text()).toContain('停止相机采集');
    expect(wrapper.get('[data-testid="general-error-banner"]').text()).not.toContain('工程已被更新');
    expect(useToasts().items.at(-1)).toMatchObject({ tone: 'error', message: expect.stringContaining('停止相机采集') });

    // 409 APP_CONFIG_REVISION_CONFLICT：设 conflictRevision 且保留旧 rev 拦截后续 save
    serverRev = 9; serverGeneral = { softwareTitle: 'ClearVision 检测站', theme: 'light', autoStart: false };
    store.updateDraft({ softwareTitle: 'B 冲突标题' });
    resetMode = '409';
    const getsBefore409 = getCount;
    await expect(store.resetAll()).rejects.toMatchObject({ status: 409 });
    expect([getCount, store.revision, store.conflictRevision]).toEqual([getsBefore409, 7, 9]);
    await expect(store.save()).rejects.toMatchObject({ status: 409 });
    expect(putBodies[0]).toMatchObject({ expectedRevision: 7, saveScope: 'general' });

    // 503 appConfigCommitted：禁用编辑与保存；刷新失败维持横幅与禁用；刷新成功应用落盘主题、同步密码策略并解锁
    applyStudioTheme('light', { persist: true });
    const themeEvents: string[] = [];
    const onTheme = (e: Event) => themeEvents.push((e as CustomEvent<{ theme: string }>).detail.theme);
    window.addEventListener('cv:theme-changed', onTheme);
    auth.user = { ...auth.user!, passwordPolicy: { minimumLength: 12 } };
    resetMode = '503';
    await wrapper.get('[data-testid="btn-general-reset-all"]').trigger('click');
    await clickFlush(wrapper, 'btn-general-reset-confirm');
    const lockedIds = ['general-software-title-input', 'general-theme-select', 'btn-general-save', 'btn-general-reset-all'];
    expect(lockedIds.every((id) => isDisabled(wrapper, id))).toBe(true);
    expect([isDisabled(wrapper, 'btn-general-reload'), isDisabled(wrapper, 'btn-general-partial-refresh')]).toEqual([false, false]);
    getMode = 'fail';
    await clickFlush(wrapper, 'btn-general-partial-refresh');
    expect([wrapper.find('[data-testid="general-partial-reset-banner"]').exists(), lockedIds.every((id) => isDisabled(wrapper, id))]).toEqual([true, true]);
    getMode = 'committed';
    await clickFlush(wrapper, 'btn-general-partial-refresh');
    window.removeEventListener('cv:theme-changed', onTheme);
    expect([wrapper.find('[data-testid="general-partial-reset-banner"]').exists(), lockedIds.every((id) => !isDisabled(wrapper, id))]).toEqual([false, true]);
    expect([document.documentElement.dataset.theme, themeEvents.at(-1)]).toEqual(['dark', 'dark']);
    expect([store.revision, auth.passwordPolicy.minimumLength, store.draft.softwareTitle]).toEqual([11, 6, 'ClearVision 检测站']);
    wrapper.unmount();
  });

  it('disables save/reset for non-admin while allowing ChangePasswordDialog to open', async () => {
    seedAuth([]);
    mockFetch(() => json({ safeSubset: true, revision: 3, general: { softwareTitle: 'ClearVision', theme: 'light' } }));
    const wrapper = mount(GeneralSettingsTab, MOUNT_OPTS);
    await flushPromises();
    expect([wrapper.find('[data-testid="general-readonly-banner"]').exists(), isDisabled(wrapper, 'btn-general-save'), isDisabled(wrapper, 'btn-general-reset-all')]).toEqual([true, true, true]);
    await clickFlush(wrapper, 'btn-general-change-password');
    expect(wrapper.findComponent(ChangePasswordDialog).props('open')).toBe(true);
    wrapper.unmount();
  });
});
