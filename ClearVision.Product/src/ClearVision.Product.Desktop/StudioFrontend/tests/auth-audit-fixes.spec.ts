import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import UserEditorDialog from '@/components/settings/UserEditorDialog.vue';
import {
  apiClient,
  getApiSessionEpoch,
  setUnauthorizedHandler,
  syncApiSessionBinding,
} from '@/lib/apiClient';
import { createSseClient } from '@/lib/sseClient';
import { consumeAuthNotice, consumeTempPrefillUsername, useAuthStore } from '@/stores/auth';
import { useUnsupervisedModelsStore } from '@/stores/unsupervisedModels';
import type { UserItemDto } from '@/types/users';

const MOUNT_OPTS = { attachTo: document.body, global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } } };

function makeUser(overrides: Partial<UserItemDto> = {}): UserItemDto {
  return {
    id: 'u-admin',
    username: 'admin',
    displayName: '系统管理员',
    role: 'Admin',
    isActive: true,
    lastLoginAt: null,
    ...overrides,
  };
}

describe('auth audit bug fixes (self-mutation revocation, SSE 401, FormData upload)', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    window.localStorage.clear();
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    setUnauthorizedHandler(null);
    vi.restoreAllMocks();
  });

  it('revokes local session and navigates to login immediately after self edit, while keeping session on other-user edit', async () => {
    const auth = useAuthStore();
    const onReset = vi.fn();
    const onNavigate = vi.fn();
    auth.registerSessionHooks({ onResetWorkspace: onReset, onNavigateToLogin: onNavigate });
    auth.token = 'tok-admin';
    auth.user = { id: 'u-admin', userId: 'u-admin', username: 'admin', displayName: '管理员', role: 'Admin', capabilities: ['users.read'] };
    auth.sessionEpoch = syncApiSessionBinding('tok-admin');

    vi.spyOn(apiClient, 'put').mockResolvedValue(makeUser({ displayName: '新名称' }));

    const selfDlg = mount(UserEditorDialog, {
      ...MOUNT_OPTS,
      props: { open: true, mode: 'edit', user: makeUser(), passwordMinLength: 6 },
    });
    await selfDlg.get('[data-testid="user-dialog-display-name"]').setValue('新名称');
    await selfDlg.get('[data-testid="user-dialog-form"]').trigger('submit');
    await flushPromises();

    expect(auth.isAuthenticated).toBe(false);
    expect(onReset).toHaveBeenCalledTimes(1);
    expect(onNavigate).toHaveBeenCalledWith({ preserveRedirect: false });
    expect(consumeTempPrefillUsername()).toBe('admin');
    expect(consumeAuthNotice()?.message).toContain('会话已失效');
    selfDlg.unmount();

    // Editing another user must preserve current admin session
    auth.token = 'tok-admin-2';
    auth.user = { id: 'u-admin', userId: 'u-admin', username: 'admin', displayName: '管理员', role: 'Admin', capabilities: ['users.read'] };
    auth.sessionEpoch = syncApiSessionBinding('tok-admin-2');
    const otherUser = makeUser({ id: 'u-op', username: 'op1', role: 'Operator' });
    vi.spyOn(apiClient, 'put').mockResolvedValue({ ...otherUser, displayName: '操作员A' });

    const otherDlg = mount(UserEditorDialog, {
      ...MOUNT_OPTS,
      props: { open: true, mode: 'edit', user: otherUser, passwordMinLength: 6 },
    });
    await otherDlg.get('[data-testid="user-dialog-display-name"]').setValue('操作员A');
    await otherDlg.get('[data-testid="user-dialog-form"]').trigger('submit');
    await flushPromises();

    expect(auth.isAuthenticated).toBe(true);
    expect(onNavigate).toHaveBeenCalledTimes(1);
    otherDlg.unmount();
  });

  it('notifies global unauthorized handler with bound sessionEpoch when SSE receives 401', async () => {
    syncApiSessionBinding('tok-sse');
    const expectedEpoch = getApiSessionEpoch();
    const unauthorized = vi.fn();
    setUnauthorizedHandler(unauthorized);

    vi.stubGlobal('fetch', vi.fn(async () => new Response('unauthorized', { status: 401 })));
    const onAuthError = vi.fn();
    createSseClient({ url: '/stations/events', onEvent: () => {}, onAuthError }).start();
    await flushPromises();

    expect(unauthorized).toHaveBeenCalledTimes(1);
    expect(unauthorized).toHaveBeenCalledWith({
      status: 401,
      path: '/stations/events',
      sessionEpoch: expectedEpoch,
    });
    expect(onAuthError).toHaveBeenCalledTimes(1);
  });

  it('uploads unsupervised samples through apiClient FormData without JSON Content-Type and triggers 401 handler', async () => {
    const auth = useAuthStore();
    const onNavigate = vi.fn();
    auth.registerSessionHooks({ onNavigateToLogin: onNavigate });
    auth.token = 'tok-upload';
    auth.user = { id: 'u-eng', userId: 'u-eng', username: 'eng', role: 'Engineer', capabilities: ['project.edit'] };
    auth.sessionEpoch = syncApiSessionBinding('tok-upload');

    const fetchMock = vi.fn(async (_input: RequestInfo | URL, init?: RequestInit) => {
      const headers = (init?.headers ?? {}) as Record<string, string>;
      expect(headers.Authorization).toBe('Bearer tok-upload');
      expect(headers['Content-Type']).toBeUndefined();
      expect(init?.body).toBeInstanceOf(FormData);
      return new Response(JSON.stringify({ images: [{ filePath: '/tmp/a.png', fileName: 'a.png', sizeBytes: 3 }] }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      });
    });
    vi.stubGlobal('fetch', fetchMock);

    const store = useUnsupervisedModelsStore();
    const file = new File([new Uint8Array([1, 2, 3])], 'a.png', { type: 'image/png' });
    const uploaded = await store.uploadSamples([file]);
    expect(uploaded).toHaveLength(1);

    fetchMock.mockResolvedValueOnce(new Response(JSON.stringify({ error: 'Unauthorized' }), { status: 401 }));
    await expect(store.uploadSamples([file])).rejects.toThrow();
    expect(auth.isAuthenticated).toBe(false);
    expect(onNavigate).toHaveBeenCalledWith({ preserveRedirect: true });
  });
});
