import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { flushPromises, mount } from '@vue/test-utils';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { clearToasts, useToasts } from '@/lib/toast';
import { useAuthStore } from '@/stores/auth';
import { useUsersStore } from '@/stores/users';
import UserEditorDialog from '@/components/settings/UserEditorDialog.vue';
import UserManagementTab from '@/components/settings/UserManagementTab.vue';
import { getUserRoleLabel, normalizeUserRole, type UserItemDto } from '@/types/users';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const MOUNT_OPTS = { attachTo: document.body, global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } } };
const ADMIN_CAPS = [Capabilities.USERS_READ, Capabilities.USERS_CREATE, Capabilities.USERS_UPDATE, Capabilities.USERS_DELETE, Capabilities.USERS_RESET_PASSWORD, Capabilities.SETTINGS_UPDATE];
const makeUser = (overrides: Partial<UserItemDto> = {}): UserItemDto => ({ id: 'u-1', username: 'admin', displayName: '系统管理员', role: 'Admin', isActive: true, lastLoginAt: '2026-12-01T08:00:00Z', ...overrides });
const mockFetch = (h: (m: string, u: string, body: unknown) => Promise<Response> | Response) =>
  vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => h(init?.method ?? 'GET', String(input), init?.body ? JSON.parse(String(init.body)) : undefined)));
const clickFlush = async (w: ReturnType<typeof mount>, id: string) => { await w.get(`[data-testid="${id}"]`).trigger('click'); await flushPromises(); };
const submitFlush = async (w: ReturnType<typeof mount>) => { await w.get('[data-testid="user-dialog-form"]').trigger('submit'); await flushPromises(); };
const mountTab = async () => { const w = mount(UserManagementTab, MOUNT_OPTS); await flushPromises(); return w; };
const valOf = (w: ReturnType<typeof mount>, id: string) => (w.get(`[data-testid="${id}"]`).element as HTMLInputElement).value;
const setVal = (w: ReturnType<typeof mount>, id: string, v: string) => w.get(`[data-testid="${id}"]`).setValue(v);

const seedAdminAuth = (minimumLength = 6) => {
  const auth = useAuthStore();
  auth.token = 'tok-admin';
  auth.user = { id: 'u-admin', userId: 'u-admin', username: 'admin', displayName: '管理员', role: 'Admin', capabilities: ADMIN_CAPS, passwordPolicy: { minimumLength } };
  return auth;
};

function mockSettingsApi(rev = 2, passwordMinLength = 6, loginFailureLockoutCount = 5) {
  const state = { rev, sec: { passwordMinLength, loginFailureLockoutCount, sessionTimeoutMinutes: 30 } };
  const putBodies: Record<string, unknown>[] = [];
  const resetBodies: Record<string, unknown>[] = [];
  let holdGet = false, releasePending: (() => void) | null = null;
  mockFetch((method, url, body) => {
    if (method === 'GET' && url.endsWith('/api/users')) return json([makeUser()]);
    if (method === 'GET' && url.endsWith('/api/settings')) {
      const reply = () => json({ revision: state.rev, security: state.sec });
      if (!holdGet) return reply();
      holdGet = false;
      return new Promise<Response>((r) => { releasePending = () => r(reply()); });
    }
    if (method === 'PUT' && url.endsWith('/api/settings')) {
      const req = body as Record<string, unknown>;
      putBodies.push(req);
      if (req.expectedRevision !== state.rev) return json({ errorCode: 'APP_CONFIG_REVISION_CONFLICT', message: 'Conflict', actualRevision: state.rev }, 409);
      state.sec = { ...(req.security as { passwordMinLength: number; loginFailureLockoutCount: number }), sessionTimeoutMinutes: 30 };
      return json({ message: '设置已保存', revision: ++state.rev, noOp: false, config: { revision: state.rev, security: state.sec } });
    }
    if (method === 'POST' && url.endsWith('/reset-password')) { resetBodies.push(body as Record<string, unknown>); return json({ message: 'ok' }); }
    return json({}, 404);
  });
  return { state, putBodies, resetBodies, deferNextGet: () => { holdGet = true; }, releaseGet: () => { releasePending?.(); releasePending = null; } };
}

describe('M4A-1 users & security policy contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia()); clearToasts();
    window.sessionStorage.setItem('cv_auth_token', 'tok-admin'); syncApiSessionBinding('tok-admin');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });
  afterEach(() => { vi.restoreAllMocks(); document.body.innerHTML = ''; });

  it('loads users/settings in parallel with string roles and sends sparse user CRUD payloads', async () => {
    const calls: Array<{ method: string; url: string; body: unknown }> = [];
    mockFetch((method, url, body) => {
      calls.push({ method, url, body });
      if (method === 'GET' && url.endsWith('/users')) return json([makeUser({ id: 'u-a', username: 'adm1', role: 'Admin' }), makeUser({ id: 'u-e', username: 'eng1', role: 'Engineer' }), makeUser({ id: 'u-o', username: 'op1', role: 'Operator', isActive: false })]);
      if (method === 'GET' && url.endsWith('/settings')) return json({ revision: 7, security: { passwordMinLength: 8, loginFailureLockoutCount: 6, sessionTimeoutMinutes: 45 } });
      if (method === 'POST' && url.endsWith('/users')) return json({ id: 'u-new', username: 'op_line1', displayName: '产线操作员', role: 'Operator', isActive: true, lastLoginAt: null }, 201);
      if (method === 'PUT' && url.endsWith('/users/u-new')) return json({ id: 'u-new', username: 'op_line1', displayName: '产线操作员', role: 'Operator', isActive: true, ...(body as Record<string, unknown>), lastLoginAt: null });
      if (method === 'POST' && url.endsWith('/users/u-new/reset-password')) return json({ message: '密码重置成功' });
      if (method === 'DELETE' && url.endsWith('/users/u-new')) return new Response(null, { status: 204 });
      return json({}, 404);
    });
    const store = useUsersStore();
    await store.loadAll();
    expect(store.users.map((u) => getUserRoleLabel(u.role))).toEqual(['管理员', '工程师', '操作员']);
    expect([normalizeUserRole('Engineer'), store.revision]).toEqual(['Engineer', 7]);
    expect((await store.createUser({ username: 'op_line1', password: 'Secret123', displayName: '产线操作员', role: 'Operator' })).id).toBe('u-new');
    expect([(await store.updateUser('u-new', { isActive: false })).isActive, (await store.updateUser('u-new', { role: 'Admin' })).role]).toEqual([false, 'Admin']);
    expect(calls.filter((c) => c.method === 'PUT').map((c) => c.body)).toEqual([{ isActive: false }, { role: 'Admin' }]);
    await store.resetUserPassword('u-new', 'NewPass456');
    expect(calls.find((c) => c.url.endsWith('/reset-password'))?.body).toEqual({ newPassword: 'NewPass456' });
    await store.deleteUser('u-new');
    expect(store.users.some((u) => u.id === 'u-new')).toBe(false);
  });

  it('sends only changed fields on user edit, preserves concurrent role downgrade, skips no-op PUT, and warns on self changes', async () => {
    seedAdminAuth();
    const selfUser = makeUser({ id: 'u-admin', username: 'admin' });
    const target = makeUser({ id: 'u-2', username: 'alice', displayName: '原管理员', role: 'Admin', isActive: true });
    const putBodies: Record<string, unknown>[] = [];
    mockFetch((method, url, body) => {
      if (method === 'GET' && url.endsWith('/users')) return json([selfUser, target]);
      if (method === 'GET' && url.endsWith('/settings')) return json({ revision: 3, security: { passwordMinLength: 8, loginFailureLockoutCount: 5, sessionTimeoutMinutes: 30 } });
      if (method === 'PUT' && url.endsWith('/users/u-2')) { putBodies.push(body as Record<string, unknown>); return json({ ...target, ...(body as Record<string, unknown>), role: 'Operator' }); }
      if (method === 'DELETE') return json({ code: 'LAST_ACTIVE_ADMIN', error: '必须保留至少一个已启用的管理员账户' }, 409);
      return json({}, 404);
    });
    const tab = await mountTab();
    expect([tab.find('[data-testid="btn-toggle-user-admin"]').exists(), tab.find('[data-testid="btn-toggle-user-alice"]').exists()]).toEqual([false, false]);
    await clickFlush(tab, 'btn-edit-user-alice');
    await submitFlush(tab);
    expect([putBodies.length, useToasts().items.at(-1)?.message]).toEqual([0, '未做修改']);
    await clickFlush(tab, 'btn-edit-user-alice');
    await setVal(tab, 'user-dialog-display-name', '新名称');
    await submitFlush(tab);
    expect(putBodies).toEqual([{ displayName: '新名称' }]);
    expect(['role' in putBodies[0]!, 'isActive' in putBodies[0]!]).toEqual([false, false]);
    expect([useUsersStore().users.find((u) => u.id === 'u-2')?.role, tab.get('[data-testid="user-role-alice"]').text()]).toEqual(['Operator', '操作员']);
    tab.unmount();
    for (const mode of ['edit', 'reset-password', 'delete'] as const) {
      const w = mount(UserEditorDialog, { ...MOUNT_OPTS, props: { open: true, mode, user: selfUser, passwordMinLength: 8 } });
      expect(w.find('[data-testid="self-session-revocation-warning"]').text()).toContain('立即吊销本次会话');
      w.unmount();
    }
    const delW = mount(UserEditorDialog, { ...MOUNT_OPTS, props: { open: true, mode: 'delete', user: selfUser, passwordMinLength: 8 } });
    await submitFlush(delW);
    expect(delW.get('[data-testid="user-dialog-error"]').text()).toContain('必须保留至少一个已启用的管理员账户');
    delW.unmount();
  });

  it('saves security policy without sessionTimeoutMinutes, syncs auth policy, and merges only dirty fields on 409 reload', async () => {
    const auth = seedAdminAuth();
    const api = mockSettingsApi(4, 6, 5);
    const tab = await mountTab();
    const store = useUsersStore();
    api.state.rev = 9; api.state.sec = { passwordMinLength: 6, loginFailureLockoutCount: 8, sessionTimeoutMinutes: 30 };
    await setVal(tab, 'security-password-min-length', '10');
    await clickFlush(tab, 'btn-save-security-policy');
    expect([store.conflictRevision, store.revision, tab.find('[data-testid="security-conflict-banner"]').exists()]).toEqual([9, 4, true]);
    await clickFlush(tab, 'btn-security-refresh-latest');
    expect([store.revision, store.conflictRevision]).toEqual([9, null]);
    expect(store.security).toEqual({ passwordMinLength: 10, loginFailureLockoutCount: 8, sessionTimeoutMinutes: 30 });
    await clickFlush(tab, 'btn-save-security-policy');
    expect(api.putBodies[1]).toEqual({ expectedRevision: 9, saveScope: 'users', security: { passwordMinLength: 10, loginFailureLockoutCount: 8 } });
    expect(['sessionTimeoutMinutes' in (api.putBodies[1]!.security as Record<string, unknown>), auth.user?.passwordPolicy?.minimumLength]).toEqual([false, 10]);
    store.reset();
    expect([store.loaded, store.revision, store.conflictRevision]).toEqual([false, null, null]);
    tab.unmount();
  });

  it('absorbs equivalent numeric input ("05" vs 5) on reload and keeps blocking invalid edits ("6.5", "101", "1e2")', async () => {
    seedAdminAuth();
    const api = mockSettingsApi(2, 6, 5);
    const tab = await mountTab();
    await setVal(tab, 'security-lockout-count', '05'); await setVal(tab, 'security-password-min-length', '10');
    api.state.rev = 3; api.state.sec = { passwordMinLength: 6, loginFailureLockoutCount: 20, sessionTimeoutMinutes: 30 };
    await clickFlush(tab, 'btn-users-reload');
    expect([valOf(tab, 'security-password-min-length'), valOf(tab, 'security-lockout-count')]).toEqual(['10', '20']);
    await clickFlush(tab, 'btn-save-security-policy');
    expect(api.putBodies[0]).toEqual({ expectedRevision: 3, saveScope: 'users', security: { passwordMinLength: 10, loginFailureLockoutCount: 20 } });
    await setVal(tab, 'security-lockout-count', '6.5');
    api.state.rev = 5; api.state.sec = { passwordMinLength: 9, loginFailureLockoutCount: 20, sessionTimeoutMinutes: 30 };
    await clickFlush(tab, 'btn-users-reload');
    expect([valOf(tab, 'security-password-min-length'), valOf(tab, 'security-lockout-count')]).toEqual(['9', '6.5']);
    expect(tab.get('[data-testid="security-lockout-count-error"]').text()).toContain('不支持小数');
    await clickFlush(tab, 'btn-save-security-policy');
    await setVal(tab, 'security-lockout-count', '101');
    await clickFlush(tab, 'btn-save-security-policy');
    expect([api.putBodies.length, tab.get('[data-testid="security-lockout-count-error"]').text().includes('1 - 100')]).toEqual([1, true]);
    await clickFlush(tab, 'btn-discard-security-policy');
    await setVal(tab, 'security-lockout-count', '1e2');
    await clickFlush(tab, 'btn-save-security-policy');
    expect(api.putBodies[1]).toEqual({ expectedRevision: 5, saveScope: 'users', security: { passwordMinLength: 9, loginFailureLockoutCount: 100 } });
    expect([tab.find('[data-testid="security-lockout-count-error"]').exists(), valOf(tab, 'security-lockout-count')]).toEqual([false, '100']);
    tab.unmount();
  });

  it('preserves edits made while GET /settings is in flight and syncs auth.passwordPolicy on reload', async () => {
    const auth = seedAdminAuth(12);
    const api = mockSettingsApi(2, 6, 5);
    const tab = await mountTab();
    expect(auth.passwordPolicy.minimumLength).toBe(6);
    api.deferNextGet();
    await tab.get('[data-testid="btn-users-reload"]').trigger('click');
    expect(useUsersStore().loading).toBe(true);
    await setVal(tab, 'security-password-min-length', '10');
    api.state.rev = 3; api.state.sec = { passwordMinLength: 6, loginFailureLockoutCount: 20, sessionTimeoutMinutes: 30 };
    api.releaseGet(); await flushPromises();
    expect([valOf(tab, 'security-password-min-length'), valOf(tab, 'security-lockout-count')]).toEqual(['10', '20']);
    await clickFlush(tab, 'btn-save-security-policy');
    expect(api.putBodies[0]).toEqual({ expectedRevision: 3, saveScope: 'users', security: { passwordMinLength: 10, loginFailureLockoutCount: 20 } });
    api.state.rev = 5; api.state.sec.passwordMinLength = 6;
    await clickFlush(tab, 'btn-users-reload');
    expect(auth.passwordPolicy.minimumLength).toBe(6);
    const dlg = mount(UserEditorDialog, { ...MOUNT_OPTS, props: { open: true, mode: 'reset-password', user: makeUser(), passwordMinLength: auth.passwordPolicy.minimumLength! } });
    await setVal(dlg, 'user-dialog-new-password', 'Pass1234'); await setVal(dlg, 'user-dialog-confirm-password', 'Pass1234');
    await submitFlush(dlg);
    expect(api.resetBodies).toEqual([{ newPassword: 'Pass1234' }]);
    dlg.unmount(); tab.unmount();
  });
});
