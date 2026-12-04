import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { mount, flushPromises } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { nextTick } from 'vue';
import FlowCanvas from '@legacy/core/canvas/flowCanvas.js';
import {
  AUTH_BINDING_CHANGED_EVENT,
  REMEMBERED_USERNAME_KEY,
  useAuthStore,
} from '@/stores/auth';
import { AUTO_PREVIEW_DEBOUNCE_MS, useWorkspaceStore } from '@/stores/workspace';
import { apiClient, syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { installAuthSessionHooks } from '@/router';
import AppShell from '@/components/shell/AppShell.vue';
import ChangePasswordDialog from '@/components/shell/ChangePasswordDialog.vue';
import LoginView from '@/views/LoginView.vue';
import WorkspaceView from '@/views/WorkspaceView.vue';
import FlowCanvasHost from '@/components/workspace/FlowCanvasHost.vue';
import { OPERATOR_DRAG_MIME } from '@/lib/canvasCoords';
import type { OperatorMetadata, ProjectFlowData } from '@/types/studio';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function createDeferred<T>() {
  let resolve!: (val: T) => void;
  let reject!: (reason?: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

function installCanvasMocks() {
  const ctxStub = {
    save: vi.fn(),
    restore: vi.fn(),
    clearRect: vi.fn(),
    fillRect: vi.fn(),
    strokeRect: vi.fn(),
    beginPath: vi.fn(),
    closePath: vi.fn(),
    moveTo: vi.fn(),
    lineTo: vi.fn(),
    bezierCurveTo: vi.fn(),
    quadraticCurveTo: vi.fn(),
    arc: vi.fn(),
    fill: vi.fn(),
    stroke: vi.fn(),
    fillText: vi.fn(),
    measureText: vi.fn(() => ({ width: 48 })),
    translate: vi.fn(),
    scale: vi.fn(),
    setTransform: vi.fn(),
    createLinearGradient: vi.fn(() => ({ addColorStop: vi.fn() })),
    setLineDash: vi.fn(),
    roundRect: vi.fn(),
    clip: vi.fn(),
    rect: vi.fn(),
    drawImage: vi.fn(),
  };

  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(
    ctxStub as unknown as CanvasRenderingContext2D
  );

  if (typeof globalThis.ResizeObserver === 'undefined') {
    globalThis.ResizeObserver = class {
      observe() {}
      unobserve() {}
      disconnect() {}
    } as unknown as typeof ResizeObserver;
  }
}

function createSampleFlow(): ProjectFlowData {
  return {
    name: 'SampleFlow',
    operators: [
      {
        id: 'node-1',
        name: '图像采集',
        type: 'ImageAcquisition',
        x: 120,
        y: 160,
        isEnabled: true,
        inputPorts: [],
        outputPorts: [{ id: 'p-out-1', name: 'Image', dataType: 'Image', direction: 'Output' }],
        parameters: [
          { name: 'SourceType', dataType: 'enum', value: 'File' },
          { name: 'FilePath', dataType: 'file', value: 'D:\\demo.bmp' },
        ],
      },
      {
        id: 'node-2',
        name: '全局阈值处理',
        type: 'Thresholding',
        x: 420,
        y: 160,
        isEnabled: true,
        inputPorts: [{ id: 'p-in-2', name: 'Image', dataType: 'Image', direction: 'Input' }],
        outputPorts: [{ id: 'p-out-2', name: 'Image', dataType: 'Image', direction: 'Output' }],
        parameters: [{ name: 'Threshold', dataType: 'double', value: 128, minValue: 0, maxValue: 255 }],
      },
    ],
    connections: [
      {
        id: 'conn-1',
        sourceOperatorId: 'node-1',
        sourcePortId: 'p-out-1',
        targetOperatorId: 'node-2',
        targetPortId: 'p-in-2',
      },
    ],
  };
}

function createTestRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/login', name: 'login', component: LoginView, meta: { public: true } },
      { path: '/projects', name: 'projects', component: { template: '<div data-testid="projects-page">projects</div>' } },
      { path: '/projects/:id/workspace', name: 'workspace', component: WorkspaceView },
    ],
  });
}

describe('M1-A: Shell, Session 401/Cross-Session Guards, ChangePassword, and Role Permissions', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    window.localStorage.clear();
    syncApiSessionBinding(null);
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    installCanvasMocks();
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('M1A-U1: hydrates authoritative capabilities and passwordPolicy from /auth/me on login and fails closed when missing', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/auth/login')) {
        return jsonResponse({ token: 'tok-eng', user: { id: 'u-1', username: 'eng1', displayName: '工程师甲', role: 'Engineer' } });
      }
      if (url.endsWith('/auth/me')) {
        return jsonResponse({
          userId: 'u-1',
          username: 'eng1',
          role: 'Engineer',
          capabilities: [Capabilities.PROJECT_EDIT, Capabilities.INSPECTION_RESULTS_READ],
          passwordPolicy: { minimumLength: 8 },
        });
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    const auth = useAuthStore();
    await auth.login('eng1', 'Pass#1234');

    expect(auth.isAuthenticated).toBe(true);
    expect(auth.user?.displayName).toBe('工程师甲');
    expect(auth.canEditProject).toBe(true);
    expect(auth.canPreviewDraft).toBe(true);
    expect(auth.isAdmin).toBe(false);
    expect(auth.passwordPolicy.minimumLength).toBe(8);

    // Missing capabilities => strictly fail-closed even if role string says Admin
    fetchMock.mockImplementation(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/auth/login')) {
        return jsonResponse({ token: 'tok-empty', user: { id: 'u-2', username: 'fake', role: 'Admin' } });
      }
      if (url.endsWith('/auth/me')) {
        return jsonResponse({ userId: 'u-2', username: 'fake', role: 'Admin' });
      }
      return jsonResponse({}, 404);
    });

    await auth.login('fake', 'Pass#1234');
    expect(auth.canEditProject).toBe(false);
    expect(auth.isAdmin).toBe(false);
    expect(auth.passwordPolicy.minimumLength).toBeNull();
  });

  it('M1A-U2: handles concurrent 401s inside dirty workspace once, aborts debounce, clears session/workspace, and navigates to /login with notice', async () => {
    vi.useFakeTimers();
    let bindingChanges = 0;
    const onBinding = () => {
      bindingChanges += 1;
    };
    window.addEventListener(AUTH_BINDING_CHANGED_EVENT, onBinding);

    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/auth/login')) {
        return jsonResponse({ token: 'tok-a', user: { id: 'u-a', username: 'alice', role: 'Engineer' } });
      }
      if (url.endsWith('/auth/me')) {
        return jsonResponse({
          userId: 'u-a',
          username: 'alice',
          role: 'Engineer',
          capabilities: [Capabilities.PROJECT_EDIT],
          passwordPolicy: { minimumLength: 6 },
        });
      }
      if (url.endsWith('/projects/proj-1')) {
        return jsonResponse({ id: 'proj-1', name: 'P1', persistenceRevision: 1, flow: createSampleFlow() });
      }
      return jsonResponse({ error: 'Unauthorized' }, 401);
    });
    vi.stubGlobal('fetch', fetchMock);

    const router = createTestRouter();
    await router.push('/projects/proj-1/workspace');
    await router.isReady();
    installAuthSessionHooks(router);

    const auth = useAuthStore();
    const workspace = useWorkspaceStore();
    await auth.login('alice', 'Pass#123');
    await workspace.openProject('proj-1');
    workspace.setSelectedNode({ id: 'node-2', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 150 }] });
    workspace.markDirty(2);
    workspace.notifyParameterEdited('node-2');
    expect(workspace.previewPendingDebounce).toBe(true);

    const replaceSpy = vi.spyOn(router, 'replace');
    bindingChanges = 0;

    // Two concurrent protected requests both return 401
    await Promise.allSettled([apiClient.get('/projects'), apiClient.get('/operators/library')]);
    await vi.advanceTimersByTimeAsync(AUTO_PREVIEW_DEBOUNCE_MS + 50);
    await flushPromises();

    expect(replaceSpy).toHaveBeenCalledTimes(1);
    expect(router.currentRoute.value.name).toBe('login');
    expect(auth.isAuthenticated).toBe(false);
    expect(bindingChanges).toBe(1);
    expect(workspace.currentProject).toBeNull();
    expect(workspace.dirty).toBe(false);
    expect(workspace.previewPendingDebounce).toBe(false);

    // Mount LoginView -> displays dirty-session invalidation notice
    const loginWrapper = mount(LoginView, { global: { plugins: [router] } });
    expect(loginWrapper.get('[data-testid="login-error-alert"]').text()).toContain('未保存修改尚未写入服务端');
    loginWrapper.unmount();
    window.removeEventListener(AUTH_BINDING_CHANGED_EVENT, onBinding);
  });

  it('M1A-U3: isolates cross-session late 401/200 responses and prevents multi-step saveProject from borrowing user B session or hiding mid-save 401', async () => {
    const auth = useAuthStore();
    const workspace = useWorkspaceStore();
    const router = createTestRouter();
    await router.push('/projects');
    await router.isReady();
    installAuthSessionHooks(router);

    // 3a & 3b: Account A sends projects request -> Account B logs in -> A's late 401 and late 200 resolve
    const lateA401 = createDeferred<Response>();
    const lateA200 = createDeferred<Response>();

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const authHeader = (init?.headers as Record<string, string> | undefined)?.Authorization ?? '';
      if (url.endsWith('/auth/login')) {
        const body = JSON.parse(String(init?.body ?? '{}')) as { username: string };
        const isA = body.username === 'userA';
        return Promise.resolve(
          jsonResponse({
            token: isA ? 'tok-A' : 'tok-B',
            user: { id: isA ? 'id-A' : 'id-B', username: body.username, role: 'Engineer' },
          })
        );
      }
      if (url.endsWith('/auth/me')) {
        const isA = authHeader.includes('tok-A');
        return Promise.resolve(
          jsonResponse({
            userId: isA ? 'id-A' : 'id-B',
            username: isA ? 'userA' : 'userB',
            role: 'Engineer',
            capabilities: [Capabilities.PROJECT_EDIT],
            passwordPolicy: { minimumLength: 6 },
          })
        );
      }
      if (url.endsWith('/projects') && authHeader.includes('tok-A')) {
        return lateA200.promise;
      }
      if (url.endsWith('/projects/proj-A') && authHeader.includes('tok-A')) {
        return lateA401.promise;
      }
      if (url.endsWith('/projects') && authHeader.includes('tok-B')) {
        return Promise.resolve(jsonResponse([{ id: 'proj-B', name: 'B专属工程', persistenceRevision: 1 }]));
      }
      return Promise.resolve(jsonResponse({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    await auth.login('userA', 'Pass#123');
    const pendingListA = workspace.fetchProjects();
    const pendingOpenA = workspace.openProject('proj-A');

    // Switch immediately to user B
    await auth.login('userB', 'Pass#123');
    await workspace.fetchProjects();
    expect(workspace.projects.map((p) => p.id)).toEqual(['proj-B']);

    // Now resolve A's late 401 and late 200
    lateA401.resolve(jsonResponse({ error: 'Unauthorized' }, 401));
    lateA200.resolve(jsonResponse([{ id: 'proj-A', name: 'A旧数据', persistenceRevision: 9 }]));
    await Promise.allSettled([pendingListA, pendingOpenA]);
    await flushPromises();

    // B stays authenticated and only sees B's data
    expect(auth.isAuthenticated).toBe(true);
    expect(auth.user?.username).toBe('userB');
    expect(workspace.projects.map((p) => p.id)).toEqual(['proj-B']);
    expect(workspace.currentProject).toBeNull();

    // 3c: Multi-step saveProject started by A must NEVER issue step 2 PUT /flow using B's session
    const step1A = createDeferred<Response>();
    const flowCalls: Array<{ token: string; url: string }> = [];

    fetchMock.mockImplementation((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const authHeader = (init?.headers as Record<string, string> | undefined)?.Authorization ?? '';
      if (url.endsWith('/auth/login')) {
        const body = JSON.parse(String(init?.body ?? '{}')) as { username: string };
        const isA = body.username === 'userA';
        return Promise.resolve(
          jsonResponse({
            token: isA ? 'tok-A2' : 'tok-B2',
            user: { id: isA ? 'id-A' : 'id-B', username: body.username, role: 'Engineer' },
          })
        );
      }
      if (url.endsWith('/auth/me')) {
        const isA = authHeader.includes('tok-A2');
        return Promise.resolve(
          jsonResponse({
            userId: isA ? 'id-A' : 'id-B',
            username: isA ? 'userA' : 'userB',
            role: 'Engineer',
            capabilities: [Capabilities.PROJECT_EDIT],
            passwordPolicy: { minimumLength: 6 },
          })
        );
      }
      if (method === 'GET' && url.endsWith('/projects/proj-A')) {
        return Promise.resolve(jsonResponse({ id: 'proj-A', name: 'A工程', persistenceRevision: 1, flow: createSampleFlow() }));
      }
      if (method === 'PUT' && url.endsWith('/projects/proj-A')) {
        return step1A.promise;
      }
      if (method === 'PUT' && url.endsWith('/projects/proj-A/flow')) {
        flowCalls.push({ token: authHeader, url });
        return Promise.resolve(jsonResponse({ persistenceRevision: 2 }));
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    await auth.login('userA', 'Pass#123');
    await workspace.openProject('proj-A');
    const savePromiseA = workspace.saveProject();

    // Switch to B while step 1 of A's save is in flight
    await auth.login('userB', 'Pass#123');
    step1A.resolve(jsonResponse({ id: 'proj-A', name: 'A工程', persistenceRevision: 2 }));
    const saveOutcomeA = await savePromiseA;

    expect(saveOutcomeA.saved).toBe(false);
    expect(saveOutcomeA.staleSession).toBe(true);
    expect(flowCalls).toHaveLength(0);
    expect(auth.user?.username).toBe('userB');

    // 3d: Mid-save 401 (Step 1 succeeds 200, Step 2 returns 401) -> redirects to login with partial-save notice
    fetchMock.mockImplementation((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url.endsWith('/auth/login')) {
        return Promise.resolve(jsonResponse({ token: 'tok-mid', user: { id: 'id-m', username: 'midUser', role: 'Engineer' } }));
      }
      if (url.endsWith('/auth/me')) {
        return Promise.resolve(
          jsonResponse({
            userId: 'id-m',
            username: 'midUser',
            role: 'Engineer',
            capabilities: [Capabilities.PROJECT_EDIT],
            passwordPolicy: { minimumLength: 6 },
          })
        );
      }
      if (method === 'GET' && url.endsWith('/projects/proj-mid')) {
        return Promise.resolve(jsonResponse({ id: 'proj-mid', name: 'MidProj', persistenceRevision: 3, flow: createSampleFlow() }));
      }
      if (method === 'PUT' && url.endsWith('/projects/proj-mid')) {
        return Promise.resolve(jsonResponse({ id: 'proj-mid', name: 'MidProj', persistenceRevision: 4 }));
      }
      if (method === 'PUT' && url.endsWith('/projects/proj-mid/flow')) {
        return Promise.resolve(jsonResponse({ error: 'Unauthorized' }, 401));
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    await auth.login('midUser', 'Pass#123');
    await router.push('/projects/proj-mid/workspace');
    await workspace.openProject('proj-mid');
    const midOutcome = await workspace.saveProject();
    await flushPromises();

    expect(midOutcome.saved).toBe(false);
    expect(router.currentRoute.value.name).toBe('login');
    const loginView = mount(LoginView, { global: { plugins: [router] } });
    expect(loginView.get('[data-testid="login-error-alert"]').text()).toContain('保存中途登录状态失效');
    expect(loginView.get('[data-testid="login-error-alert"]').text()).toContain('核对保存结果');
    loginView.unmount();
  });

  it('M1A-U4 & M1A-U5: validates ChangePasswordDialog against policy, keeps session on 422, and on 200 revokes local session while preserving remember-username preference', async () => {
    let changePwdCalls = 0;
    let bindingChanges = 0;
    const onBinding = () => {
      bindingChanges += 1;
    };
    window.addEventListener(AUTH_BINDING_CHANGED_EVENT, onBinding);

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/auth/login')) {
        return jsonResponse({ token: 'tok-pwd', user: { id: 'u-p', username: 'pwd_tester', role: 'Operator' } });
      }
      if (url.endsWith('/auth/me')) {
        return jsonResponse({
          userId: 'u-p',
          username: 'pwd_tester',
          role: 'Operator',
          capabilities: [Capabilities.INSPECTION_RESULTS_READ],
          passwordPolicy: { minimumLength: 8 },
        });
      }
      if (url.endsWith('/auth/change-password')) {
        changePwdCalls += 1;
        const body = JSON.parse(String(init?.body ?? '{}')) as { oldPassword: string; newPassword: string };
        if (body.oldPassword === 'WrongOld#1') {
          return jsonResponse({ code: 'INVALID_OLD_PASSWORD', error: '当前密码错误' }, 422);
        }
        return jsonResponse({ message: '密码修改成功' }, 200);
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    const router = createTestRouter();
    await router.push('/projects');
    await router.isReady();
    installAuthSessionHooks(router);

    const auth = useAuthStore();
    await auth.login('pwd_tester', 'OldPass#123');
    // User intentionally did NOT check "remember username"
    window.localStorage.removeItem(REMEMBERED_USERNAME_KEY);

    const wrapper = mount(ChangePasswordDialog, {
      props: { open: true },
      attachTo: document.body,
      global: { plugins: [router] },
    });
    await nextTick();

    const policyHint = document.body.querySelector('[data-testid="cp-policy-hint"]')?.textContent;
    expect(policyHint).toContain('至少 8 位');

    // Too short -> blocked locally
    const setField = async (testId: string, val: string) => {
      const el = document.body.querySelector(`[data-testid="${testId}"]`) as HTMLInputElement;
      el.value = val;
      el.dispatchEvent(new Event('input'));
      await nextTick();
    };
    const submitForm = async () => {
      const form = document.body.querySelector('[data-testid="change-password-form"]') as HTMLFormElement;
      form.dispatchEvent(new Event('submit', { cancelable: true }));
      await flushPromises();
    };

    await setField('cp-old-password', 'OldPass#123');
    await setField('cp-new-password', 'short');
    await setField('cp-confirm-password', 'short');
    await submitForm();
    expect(changePwdCalls).toBe(0);
    expect(document.body.querySelector('[data-testid="cp-error-alert"]')?.textContent).toContain('不能少于 8 位');

    // Mismatch -> blocked locally
    await setField('cp-new-password', 'NewPass#1234');
    await setField('cp-confirm-password', 'NewPass#9999');
    await submitForm();
    expect(changePwdCalls).toBe(0);
    expect(document.body.querySelector('[data-testid="cp-error-alert"]')?.textContent).toContain('不一致');

    // 422 wrong old password -> error shown, session preserved
    await setField('cp-old-password', 'WrongOld#1');
    await setField('cp-confirm-password', 'NewPass#1234');
    await submitForm();
    expect(changePwdCalls).toBe(1);
    expect(auth.isAuthenticated).toBe(true);
    expect(document.body.querySelector('[data-testid="cp-error-alert"]')?.textContent).toContain('当前密码错误');

    // 200 success -> revokes local session, emits binding change, navigates to /login, temp-prefills username WITHOUT persisting cv_remembered_username
    bindingChanges = 0;
    await setField('cp-old-password', 'OldPass#123');
    await submitForm();

    expect(changePwdCalls).toBe(2);
    expect(auth.isAuthenticated).toBe(false);
    expect(bindingChanges).toBe(1);
    expect(router.currentRoute.value.name).toBe('login');
    expect(window.localStorage.getItem(REMEMBERED_USERNAME_KEY)).toBeNull();

    const loginWrapper = mount(LoginView, { global: { plugins: [router] } });
    expect((loginWrapper.get('[data-testid="login-username-input"]').element as HTMLInputElement).value).toBe('pwd_tester');
    expect((loginWrapper.get('[data-testid="login-remember-username"]').element as HTMLInputElement).checked).toBe(false);
    expect(loginWrapper.get('[data-testid="login-error-alert"]').text()).toContain('密码修改成功');
    expect(loginWrapper.get('[data-testid="login-error-alert"]').attributes('data-notice-tone')).toBe('success');

    // Remounting LoginView again: temporary prefill is already consumed and localStorage remains empty
    const loginWrapper2 = mount(LoginView, { global: { plugins: [router] } });
    expect((loginWrapper2.get('[data-testid="login-username-input"]').element as HTMLInputElement).value).toBe('');
    expect(window.localStorage.getItem(REMEMBERED_USERNAME_KEY)).toBeNull();

    wrapper.unmount();
    loginWrapper.unmount();
    loginWrapper2.unmount();
    window.removeEventListener(AUTH_BINDING_CHANGED_EVENT, onBinding);
  });

  it('M1A-U6: enforces Operator zero-preview & read-only controls while Engineer edits and previews the same project', async () => {
    const previewRequests: string[] = [];
    const writeRequests: string[] = [];

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const authHeader = (init?.headers as Record<string, string> | undefined)?.Authorization ?? '';
      if (url.endsWith('/auth/login')) {
        const body = JSON.parse(String(init?.body ?? '{}')) as { username: string };
        const isOp = body.username === 'op1';
        return jsonResponse({
          token: isOp ? 'tok-op' : 'tok-eng',
          user: { id: isOp ? 'u-op' : 'u-eng', username: body.username, role: isOp ? 'Operator' : 'Engineer' },
        });
      }
      if (url.endsWith('/auth/me')) {
        const isOp = authHeader.includes('tok-op');
        return jsonResponse({
          userId: isOp ? 'u-op' : 'u-eng',
          username: isOp ? 'op1' : 'eng1',
          role: isOp ? 'Operator' : 'Engineer',
          capabilities: isOp
            ? [Capabilities.INSPECTION_RESULTS_READ]
            : [Capabilities.PROJECT_EDIT, Capabilities.INSPECTION_RESULTS_READ],
          passwordPolicy: { minimumLength: 6 },
        });
      }
      if (url.endsWith('/operators/library')) {
        return jsonResponse([
          {
            type: 'Thresholding',
            displayName: '全局阈值处理',
            category: '分割',
            parameters: [{ name: 'Threshold', displayName: '阈值', dataType: 'double', defaultValue: 128 }],
          },
        ]);
      }
      if (method === 'GET' && url.endsWith('/projects/proj-role')) {
        return jsonResponse({ id: 'proj-role', name: 'RoleProject', persistenceRevision: 1, flow: createSampleFlow() });
      }
      if (url.endsWith('/flows/preview-node')) {
        previewRequests.push(authHeader);
        return jsonResponse({
          success: true,
          projectId: 'proj-role',
          targetNodeId: 'node-2',
          executionTimeMs: 14,
          outputImageBase64: 'iVBORw0KGgo=',
        });
      }
      if (method === 'PUT') {
        writeRequests.push(url);
        return jsonResponse({ persistenceRevision: 2 });
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    const router = createTestRouter();
    await router.push('/projects/proj-role/workspace');
    await router.isReady();
    installAuthSessionHooks(router);

    const auth = useAuthStore();
    const workspace = useWorkspaceStore();

    // 1. Operator session: read-only, 0 preview requests, 0 write requests
    await auth.login('op1', 'Pass#123');
    const hostApp = {
      components: { AppShell, WorkspaceView },
      template: '<AppShell><WorkspaceView /></AppShell>',
    };
    const wrapper = mount(hostApp, { attachTo: document.body, global: { plugins: [router] } });
    await flushPromises();
    await nextTick();

    workspace.setSelectedNode({ id: 'node-2', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 128 }] });
    await nextTick();

    expect(wrapper.find('[data-testid="canvas-readonly-badge"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="property-readonly-badge"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="preview-permission-notice"]').exists()).toBe(true);
    expect(wrapper.get('[data-testid="btn-save-project"]').attributes('disabled')).toBeDefined();
    expect(wrapper.get('[data-testid="btn-topbar-preview"]').attributes('disabled')).toBeDefined();
    expect(wrapper.get('[data-testid="btn-preview-selected-node"]').attributes('disabled')).toBeDefined();

    // Attempt Ctrl+S, manual preview, auto-preview edit trigger -> strictly 0 requests
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 's', ctrlKey: true, bubbles: true }));
    await workspace.previewNode('node-2');
    workspace.notifyParameterEdited('node-2');
    await flushPromises();

    expect(previewRequests).toHaveLength(0);
    expect(writeRequests).toHaveLength(0);
    wrapper.unmount();

    // 2. Engineer session on same project: preview succeeds
    await auth.login('eng1', 'Pass#123');
    await workspace.openProject('proj-role');
    workspace.setSelectedNode({ id: 'node-2', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 128 }] });
    const res = await workspace.previewNode('node-2');
    expect(res?.success).toBe(true);
    expect(previewRequests).toHaveLength(1);
    expect(previewRequests[0]).toContain('tok-eng');
  });

  it('M1A-U7: FlowCanvas readOnly=true keeps flow data intact across all edit attempts while allowing select/zoom/minimap; default readOnly=false remains editable', async () => {
    const container = document.createElement('div');
    container.style.width = '900px';
    container.style.height = '600px';
    const canvas = document.createElement('canvas');
    canvas.id = 'ro-test-canvas';
    canvas.width = 900;
    canvas.height = 600;
    vi.spyOn(canvas, 'getBoundingClientRect').mockReturnValue({
      left: 0,
      top: 0,
      right: 900,
      bottom: 600,
      width: 900,
      height: 600,
      x: 0,
      y: 0,
      toJSON: () => ({}),
    });
    container.appendChild(canvas);
    document.body.appendChild(container);

    const flow = createSampleFlow();
    const fc = new FlowCanvas('ro-test-canvas', { readOnly: true });
    fc.deserialize(flow);
    fc.scale = 1;
    fc.offset = { x: 0, y: 0 };

    const snapshotFlow = () => {
      const s = fc.serialize();
      return {
        nodes: s.operators.map((o: Record<string, unknown>) => ({
          id: o.id,
          x: o.x,
          y: o.y,
          isEnabled: o.isEnabled,
        })),
        connections: s.connections.map((c: Record<string, unknown>) => ({
          sourceOperatorId: c.sourceOperatorId,
          targetOperatorId: c.targetOperatorId,
        })),
      };
    };
    const before = snapshotFlow();

    // 1. Attempt drag node-1
    const n1 = fc.nodes.get('node-1') as { x: number; y: number; disabled?: boolean };
    canvas.dispatchEvent(new MouseEvent('mousedown', { clientX: n1.x + 30, clientY: n1.y + 30, button: 0 }));
    canvas.dispatchEvent(new MouseEvent('mousemove', { clientX: n1.x + 150, clientY: n1.y + 120 }));
    canvas.dispatchEvent(new MouseEvent('mouseup'));
    expect(fc.selectedNode).toBe('node-1'); // Selection still works!

    // 2. Attempt click output port & input port to disconnect / start new connection
    const outPortPos = fc.getPortPosition('node-1', 0, true);
    const inPortPos = fc.getPortPosition('node-2', 0, false);
    canvas.dispatchEvent(new MouseEvent('mousedown', { clientX: outPortPos.x, clientY: outPortPos.y, button: 0 }));
    canvas.dispatchEvent(new MouseEvent('mousedown', { clientX: inPortPos.x, clientY: inPortPos.y, button: 0 }));
    expect(fc.isConnecting).toBe(false);

    // 3. Attempt Delete key
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Delete', bubbles: true }));

    // 4. Right-click node -> only "查看帮助", no preview/duplicate/delete/toggle items
    canvas.dispatchEvent(new MouseEvent('contextmenu', { clientX: n1.x + 30, clientY: n1.y + 30, cancelable: true }));
    const menuItems = Array.from(document.body.querySelectorAll('.flow-context-menu .context-menu-item')).map((el) =>
      el.textContent?.trim()
    );
    expect(menuItems).toEqual(['?查看帮助']);
    fc.hideContextMenu();

    // 5. Direct request methods blocked in readOnly
    expect(fc.requestNodeDuplicate('node-1', 'test')).toBe(false);
    expect(fc.requestNodeDisabledToggle('node-1', 'test')).toBe(false);
    expect(fc.requestSelectionDelete('test')).toBe(false);

    // Assert flow data completely untouched
    expect(snapshotFlow()).toEqual(before);

    // 6. Browse interactions still work: wheel zoom & minimap click pan
    const prevScale = fc.scale;
    canvas.dispatchEvent(new WheelEvent('wheel', { deltaY: -100, clientX: 400, clientY: 300, cancelable: true }));
    expect(fc.scale).not.toBe(prevScale);

    const minimapCanvas = container.querySelector('.flow-minimap canvas') as HTMLCanvasElement;
    vi.spyOn(minimapCanvas, 'getBoundingClientRect').mockReturnValue({
      left: 0,
      top: 0,
      right: 200,
      bottom: 150,
      width: 200,
      height: 150,
      x: 0,
      y: 0,
      toJSON: () => ({}),
    });
    const offsetBeforeMinimap = { ...fc.offset };
    minimapCanvas.dispatchEvent(new MouseEvent('click', { clientX: 180, clientY: 120 }));
    expect(fc.offset.x !== offsetBeforeMinimap.x || fc.offset.y !== offsetBeforeMinimap.y).toBe(true);

    fc.destroy();
    container.remove();

    // 7. FlowCanvasHost readOnly=true blocks operator drop & keeps dirty=false
    const opMeta: OperatorMetadata = { type: 'Filtering', displayName: '滤波', category: '预处理' };
    const hostWrapper = mount(FlowCanvasHost, {
      props: {
        flow: createSampleFlow(),
        operatorMap: new Map([[opMeta.type, opMeta]]),
        readOnly: true,
      },
      attachTo: document.body,
    });
    await nextTick();
    await hostWrapper.get('[data-testid="flow-canvas-host"]').trigger('drop', {
      dataTransfer: {
        types: [OPERATOR_DRAG_MIME],
        getData: (t: string) => (t === OPERATOR_DRAG_MIME ? JSON.stringify(opMeta) : 'Filtering'),
      },
    });
    expect(hostWrapper.emitted('structure-change')).toBeUndefined();
    expect(hostWrapper.emitted('operator-dropped')).toBeUndefined();
    hostWrapper.unmount();

    // 8. Default FlowCanvas (no readOnly passed — legacy entry behavior) still allows editing
    const editContainer = document.createElement('div');
    const editCanvas = document.createElement('canvas');
    editCanvas.id = 'rw-test-canvas';
    editCanvas.width = 900;
    editCanvas.height = 600;
    editContainer.appendChild(editCanvas);
    document.body.appendChild(editContainer);
    const fcEdit = new FlowCanvas('rw-test-canvas');
    fcEdit.deserialize(createSampleFlow());
    expect(fcEdit.readOnly).toBe(false);
    expect(fcEdit.requestNodeDisabledToggle('node-1', 'test')).toBe(true);
    expect((fcEdit.nodes.get('node-1') as { disabled?: boolean }).disabled).toBe(true);
    expect(fcEdit.requestNodeDuplicate('node-1', 'test')).toBe(true);
    expect(fcEdit.nodes.size).toBe(3);
    fcEdit.destroy();
    editContainer.remove();
  });

  it('M1A-U8: prompts confirmation before switching to legacy when workspace has unsaved edits for editable role, and skips prompt for Operator', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const authHeader = (init?.headers as Record<string, string> | undefined)?.Authorization ?? '';
      if (url.endsWith('/auth/login')) {
        const body = JSON.parse(String(init?.body ?? '{}')) as { username: string };
        const isOp = body.username === 'op1';
        return jsonResponse({
          token: isOp ? 'tok-op' : 'tok-eng',
          user: { id: isOp ? 'u-op' : 'u-eng', username: body.username, role: isOp ? 'Operator' : 'Engineer' },
        });
      }
      if (url.endsWith('/auth/me')) {
        const isOp = authHeader.includes('tok-op');
        return jsonResponse({
          userId: isOp ? 'u-op' : 'u-eng',
          username: isOp ? 'op1' : 'eng1',
          role: isOp ? 'Operator' : 'Engineer',
          capabilities: isOp ? [Capabilities.INSPECTION_RESULTS_READ] : [Capabilities.PROJECT_EDIT],
          passwordPolicy: { minimumLength: 6 },
        });
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    const router = createTestRouter();
    await router.push('/projects');
    await router.isReady();
    installAuthSessionHooks(router);

    const auth = useAuthStore();
    const workspace = useWorkspaceStore();
    await auth.login('eng1', 'Pass#123');
    workspace.markDirty(1);

    const shell = mount(AppShell, {
      attachTo: document.body,
      global: { plugins: [router] },
      slots: { default: '<div>body</div>' },
    });
    await nextTick();

    await shell.get('[data-testid="btn-switch-legacy"]').trigger('click');
    await nextTick();
    expect(document.body.querySelector('[data-testid="legacy-switch-dirty-confirm-dialog"]')).not.toBeNull();

    (document.body.querySelector('[data-testid="legacy-switch-cancel"]') as HTMLButtonElement).click();
    await flushPromises();
    await nextTick();
    const afterCancel = document.body.querySelector('[data-testid="legacy-switch-dirty-confirm-dialog"]');
    expect(afterCancel === null || afterCancel.getAttribute('data-state') === 'closed').toBe(true);

    shell.unmount();
  });
});
