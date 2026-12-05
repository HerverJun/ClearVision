import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { mount, flushPromises } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { nextTick } from 'vue';
import FlowCanvas from '@legacy/core/canvas/flowCanvas.js';
import {
  consumeAuthNotice,
  consumeTempPrefillUsername,
  REMEMBERED_USERNAME_KEY,
  useAuthStore,
} from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { AUTO_PREVIEW_DEBOUNCE_MS, useWorkspaceStore } from '@/stores/workspace';
import { apiClient, isStaleSessionError, syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { installAuthSessionHooks } from '@/router';
import AppShell from '@/components/shell/AppShell.vue';
import WorkspaceView from '@/views/WorkspaceView.vue';
import type { ProjectFlowData } from '@/types/studio';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function createDeferred<T>() {
  let resolve!: (val: T) => void;
  const promise = new Promise<T>((res) => {
    resolve = res;
  });
  return { promise, resolve };
}

function sampleFlow(): ProjectFlowData {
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
        parameters: [{ name: 'SourceType', dataType: 'enum', value: 'File' }],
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
        parameters: [{ name: 'Threshold', dataType: 'double', value: 128 }],
      },
    ],
    connections: [
      { id: 'conn-1', sourceOperatorId: 'node-1', sourcePortId: 'p-out-1', targetOperatorId: 'node-2', targetPortId: 'p-in-2' },
    ],
  };
}

function installCanvasStubs() {
  const noop = vi.fn();
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
    save: noop, restore: noop, clearRect: noop, fillRect: noop, strokeRect: noop,
    beginPath: noop, closePath: noop, moveTo: noop, lineTo: noop, bezierCurveTo: noop,
    quadraticCurveTo: noop, arc: noop, fill: noop, stroke: noop, fillText: noop,
    measureText: () => ({ width: 48 }), translate: noop, scale: noop, setTransform: noop,
    createLinearGradient: () => ({ addColorStop: noop }), setLineDash: noop,
    roundRect: noop, clip: noop, rect: noop, drawImage: noop,
  } as unknown as CanvasRenderingContext2D);

  if (typeof globalThis.ResizeObserver === 'undefined') {
    globalThis.ResizeObserver = class {
      observe() {}
      unobserve() {}
      disconnect() {}
    } as unknown as typeof ResizeObserver;
  }
}

function createTestRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/login', name: 'login', component: { template: '<div>login</div>' }, meta: { public: true } },
      { path: '/projects', name: 'projects', component: { template: '<div>projects</div>' } },
      { path: '/projects/:id/workspace', name: 'workspace', component: WorkspaceView },
    ],
  });
}

describe('M1-A: Session epoch isolation, auth hydration, password revoke & readOnly contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    window.localStorage.clear();
    syncApiSessionBinding(null);
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    installCanvasStubs();
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('hydrates capabilities from /auth/me, fails closed when missing, and handles concurrent 401 once', async () => {
    vi.useFakeTimers();
    let mode: 'eng' | 'missing' | '401' = 'eng';
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input);
        if (url.endsWith('/auth/login')) {
          return jsonResponse({ token: `tok-${mode}`, user: { id: 'u1', username: 'user1', role: 'Admin' } });
        }
        if (url.endsWith('/auth/me')) {
          return mode === 'eng'
            ? jsonResponse({ userId: 'u1', username: 'user1', role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT], passwordPolicy: { minimumLength: 8 } })
            : jsonResponse({ userId: 'u1', username: 'user1', role: 'Admin' });
        }
        if (url.endsWith('/projects/p1') && mode !== '401') {
          return jsonResponse({ id: 'p1', name: 'P1', persistenceRevision: 1, flow: sampleFlow() });
        }
        return jsonResponse({ error: 'Unauthorized' }, 401);
      })
    );

    const router = createTestRouter();
    await router.push('/projects/p1/workspace');
    await router.isReady();
    installAuthSessionHooks(router);

    const auth = useAuthStore();
    const workspace = useWorkspaceStore();
    await auth.login('user1', 'Pass#123');
    expect(auth.canEditProject).toBe(true);
    expect(auth.isAdmin).toBe(false);
    expect(auth.passwordPolicy.minimumLength).toBe(8);

    await workspace.openProject('p1');
    workspace.setSelectedNode({ id: 'node-2', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 150 }] });
    workspace.markDirty(2);
    workspace.notifyParameterEdited('node-2');

    mode = '401';
    const replaceSpy = vi.spyOn(router, 'replace');
    await Promise.allSettled([apiClient.get('/projects'), apiClient.get('/operators/library')]);
    await vi.advanceTimersByTimeAsync(AUTO_PREVIEW_DEBOUNCE_MS + 50);
    await flushPromises();

    expect(replaceSpy).toHaveBeenCalledTimes(1);
    expect(auth.isAuthenticated).toBe(false);
    expect(workspace.currentProject).toBeNull();
    expect(consumeAuthNotice()?.message).toContain('未保存修改尚未写入服务端');

    mode = 'missing';
    await auth.login('user1', 'Pass#123');
    expect(auth.canEditProject).toBe(false);
  });

  it('isolates cross-session late responses, blocks multi-step save from borrowing new token, and reports mid-save 401', async () => {
    const auth = useAuthStore();
    const projects = useProjectsStore();
    const workspace = useWorkspaceStore();
    const router = createTestRouter();
    await router.push('/projects');
    await router.isReady();
    installAuthSessionHooks(router);

    const lateListA = createDeferred<Response>();
    const late401A = createDeferred<Response>();
    const step1A = createDeferred<Response>();
    const flowTokens: string[] = [];
    let midSave401 = false;

    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        const authHeader = (init?.headers as Record<string, string> | undefined)?.Authorization ?? '';
        if (url.endsWith('/auth/login')) {
          const { username } = JSON.parse(String(init?.body ?? '{}')) as { username: string };
          return Promise.resolve(jsonResponse({ token: `tok-${username}`, user: { id: username, username, role: 'Engineer' } }));
        }
        if (url.endsWith('/auth/me')) {
          const username = authHeader.replace('Bearer tok-', '');
          return Promise.resolve(jsonResponse({ userId: username, username, role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT] }));
        }
        if (url.endsWith('/projects') && authHeader.includes('tok-userA')) return lateListA.promise;
        if (url.endsWith('/projects/p-late') && authHeader.includes('tok-userA')) return late401A.promise;
        if (url.endsWith('/projects') && authHeader.includes('tok-userB')) {
          return Promise.resolve(jsonResponse([{ id: 'proj-B', name: 'B工程', persistenceRevision: 1 }]));
        }
        if (method === 'GET' && url.endsWith('/projects/proj-save')) {
          return Promise.resolve(jsonResponse({ id: 'proj-save', name: 'SaveProj', persistenceRevision: 1, flow: sampleFlow() }));
        }
        if (method === 'PUT' && url.endsWith('/projects/proj-save')) {
          return midSave401 ? Promise.resolve(jsonResponse({ id: 'proj-save', name: 'SaveProj', persistenceRevision: 2 })) : step1A.promise;
        }
        if (method === 'PUT' && url.endsWith('/projects/proj-save/flow')) {
          if (midSave401) return Promise.resolve(jsonResponse({ error: 'Unauthorized' }, 401));
          flowTokens.push(authHeader);
          return Promise.resolve(jsonResponse({ persistenceRevision: 3 }));
        }
        return Promise.resolve(jsonResponse({}, 404));
      })
    );

    await auth.login('userA', 'Pass#123');
    const pList = projects.fetchProjects();
    const pOpen = workspace.openProject('p-late');

    await auth.login('userB', 'Pass#123');
    await projects.fetchProjects();
    late401A.resolve(jsonResponse({ error: 'Unauthorized' }, 401));
    lateListA.resolve(jsonResponse([{ id: 'proj-A', name: 'A工程' }]));
    const [listSettled] = await Promise.allSettled([pList, pOpen]);

    expect(listSettled.status === 'rejected' && isStaleSessionError(listSettled.reason)).toBe(true);
    expect(auth.user?.username).toBe('userB');
    expect(projects.projects.map((p) => p.id)).toEqual(['proj-B']);

    // Multi-step save started by userA must abort with StaleSessionError when userB logs in mid-flight
    await auth.login('userA', 'Pass#123');
    await workspace.openProject('proj-save');
    const saveA = workspace.saveProject();
    await auth.login('userB', 'Pass#123');
    step1A.resolve(jsonResponse({ id: 'proj-save', name: 'SaveProj', persistenceRevision: 2 }));
    await expect(saveA).rejects.toSatisfy(isStaleSessionError);
    expect(flowTokens).toHaveLength(0);

    // Mid-save 401 (step 1 200, step 2 401) writes partial-save notice and revokes session
    midSave401 = true;
    await auth.login('userC', 'Pass#123');
    await router.push('/projects/proj-save/workspace');
    await workspace.openProject('proj-save');
    await expect(workspace.saveProject()).rejects.toMatchObject({ status: 401 });
    await flushPromises();
    expect(router.currentRoute.value.name).toBe('login');
    expect(consumeAuthNotice()?.message).toContain('保存中途登录状态失效');
  });

  it('revokes session on changePassword without polluting un-checked remembered username', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input);
        if (url.endsWith('/auth/login')) return jsonResponse({ token: 'tok-p', user: { id: 'u', username: 'pwd_user', role: 'Operator' } });
        if (url.endsWith('/auth/me')) return jsonResponse({ userId: 'u', username: 'pwd_user', role: 'Operator', capabilities: [] });
        if (url.endsWith('/auth/change-password')) return jsonResponse({ message: 'ok' }, 200);
        return jsonResponse({}, 404);
      })
    );

    const router = createTestRouter();
    await router.push('/projects');
    await router.isReady();
    installAuthSessionHooks(router);

    const auth = useAuthStore();
    await auth.login('pwd_user', 'Old#1234');
    window.localStorage.removeItem(REMEMBERED_USERNAME_KEY);

    await auth.changePassword('Old#1234', 'New#1234');
    expect(auth.isAuthenticated).toBe(false);
    expect(window.localStorage.getItem(REMEMBERED_USERNAME_KEY)).toBeNull();
    expect(consumeTempPrefillUsername()).toBe('pwd_user');
    expect(consumeTempPrefillUsername()).toBe('');
  });

  it('enforces Operator zero-preview & FlowCanvas readOnly=true data immutability while Engineer previews normally', async () => {
    let previewCalls = 0;
    let putCalls = 0;
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        const isOp = ((init?.headers as Record<string, string> | undefined)?.Authorization ?? '').includes('tok-op');
        if (url.endsWith('/auth/login')) {
          const { username } = JSON.parse(String(init?.body ?? '{}')) as { username: string };
          return jsonResponse({ token: username === 'op' ? 'tok-op' : 'tok-eng', user: { id: username, username, role: 'Operator' } });
        }
        if (url.endsWith('/auth/me')) {
          return jsonResponse({
            userId: isOp ? 'op' : 'eng',
            username: isOp ? 'op' : 'eng',
            role: isOp ? 'Operator' : 'Engineer',
            capabilities: isOp ? [Capabilities.INSPECTION_RESULTS_READ] : [Capabilities.PROJECT_EDIT],
          });
        }
        if (url.endsWith('/operators/library')) return jsonResponse([]);
        if (method === 'GET' && url.endsWith('/projects/p-ro')) return jsonResponse({ id: 'p-ro', name: 'RO', persistenceRevision: 1, flow: sampleFlow() });
        if (url.endsWith('/flows/preview-node')) {
          previewCalls += 1;
          return jsonResponse({ success: true, projectId: 'p-ro', targetNodeId: 'node-2', executionTimeMs: 10 });
        }
        if (method === 'PUT') {
          putCalls += 1;
          return jsonResponse({ persistenceRevision: 2 });
        }
        return jsonResponse({}, 404);
      })
    );

    const router = createTestRouter();
    await router.push('/projects/p-ro/workspace');
    await router.isReady();
    installAuthSessionHooks(router);

    const auth = useAuthStore();
    const workspace = useWorkspaceStore();
    await auth.login('op', 'Pass#123');
    const wrapper = mount({ components: { AppShell, WorkspaceView }, template: '<AppShell><WorkspaceView /></AppShell>' }, { attachTo: document.body, global: { plugins: [router] } });
    await flushPromises();
    await nextTick();

    workspace.setSelectedNode({ id: 'node-2', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 128 }] });
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 's', ctrlKey: true, bubbles: true }));
    await workspace.previewNode('node-2');
    workspace.notifyParameterEdited('node-2');
    await flushPromises();
    expect(previewCalls).toBe(0);
    expect(putCalls).toBe(0);
    wrapper.unmount();

    await auth.login('eng', 'Pass#123');
    await workspace.openProject('p-ro');
    workspace.setSelectedNode({ id: 'node-2', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 128 }] });
    expect((await workspace.previewNode('node-2'))?.success).toBe(true);
    expect(previewCalls).toBe(1);

    // Direct FlowCanvas readOnly=true vs default editable check
    const host = document.createElement('div');
    const cRo = document.createElement('canvas');
    cRo.id = 'fc-ro';
    const cRw = document.createElement('canvas');
    cRw.id = 'fc-rw';
    host.append(cRo, cRw);
    document.body.appendChild(host);

    const fcRo = new FlowCanvas('fc-ro', { readOnly: true });
    fcRo.deserialize(sampleFlow());
    expect(fcRo.requestNodeDuplicate('node-1', 't')).toBe(false);
    expect(fcRo.requestNodeDisabledToggle('node-1', 't')).toBe(false);
    expect(fcRo.requestSelectionDelete('t')).toBe(false);
    expect(fcRo.nodes.size).toBe(2);
    fcRo.destroy();

    const fcRw = new FlowCanvas('fc-rw');
    fcRw.deserialize(sampleFlow());
    expect(fcRw.requestNodeDuplicate('node-1', 't')).toBe(true);
    expect(fcRw.nodes.size).toBe(3);
    fcRw.destroy();
    host.remove();
  });

  it('guards dirty workspace on route leave and same-component project switch until stayed or discarded', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input);
        if (url.endsWith('/operators/library')) return jsonResponse([]);
        if (url.endsWith('/projects/p1')) return jsonResponse({ id: 'p1', name: 'P1', persistenceRevision: 1, flow: sampleFlow() });
        if (url.endsWith('/projects/p2')) return jsonResponse({ id: 'p2', name: 'P2', persistenceRevision: 2, flow: sampleFlow() });
        return jsonResponse({}, 404);
      })
    );

    const router = createTestRouter();
    await router.push('/projects/p1/workspace');
    await router.isReady();
    const workspace = useWorkspaceStore();
    const wrapper = mount({ template: '<router-view />' }, { attachTo: document.body, global: { plugins: [router] } });
    await flushPromises();
    await nextTick();

    workspace.markDirty(1);
    const leaveNav = router.push('/projects');
    await flushPromises();
    await nextTick();
    expect(document.body.querySelector('[data-testid="workspace-unsaved-guard-dialog"]')).not.toBeNull();
    (document.body.querySelector('[data-testid="unsaved-guard-stay-btn"]') as HTMLButtonElement).click();
    await leaveNav;
    expect(router.currentRoute.value.fullPath).toBe('/projects/p1/workspace');
    expect(workspace.dirty).toBe(true);

    const switchNav = router.push('/projects/p2/workspace');
    await flushPromises();
    await nextTick();
    expect(document.body.querySelector('[data-testid="workspace-unsaved-guard-dialog"]')).not.toBeNull();
    (document.body.querySelector('[data-testid="unsaved-guard-discard-btn"]') as HTMLButtonElement).click();
    await switchNav;
    await flushPromises();
    expect(router.currentRoute.value.fullPath).toBe('/projects/p2/workspace');
    expect(workspace.currentProject?.id).toBe('p2');

    workspace.markDirty(2);
    const leaveDiscard = router.push('/projects');
    await flushPromises();
    await nextTick();
    (document.body.querySelector('[data-testid="unsaved-guard-discard-btn"]') as HTMLButtonElement).click();
    await leaveDiscard;
    expect(router.currentRoute.value.name).toBe('projects');
    wrapper.unmount();
  });

  it('prompts dirty confirmation before switching to legacy only for editable roles and skips for Operator', async () => {
    const assignSpy = vi.fn();
    vi.stubGlobal('location', { ...window.location, assign: assignSpy });
    const auth = useAuthStore();
    const workspace = useWorkspaceStore();
    const router = createTestRouter();
    await router.push('/projects');
    await router.isReady();

    auth.token = 'tok-eng';
    auth.user = { id: 'e1', username: 'eng', role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT] };
    workspace.markDirty(1);

    const shell = mount(AppShell, { attachTo: document.body, global: { plugins: [router] }, slots: { default: '<div />' } });
    await nextTick();
    await shell.get('[data-testid="btn-switch-legacy"]').trigger('click');
    await nextTick();
    expect(document.body.querySelector('[data-testid="legacy-switch-dirty-confirm-dialog"]')).not.toBeNull();
    expect(assignSpy).not.toHaveBeenCalled();
    (document.body.querySelector('[data-testid="legacy-switch-cancel"]') as HTMLButtonElement).click();
    await flushPromises();

    auth.user = { id: 'o1', username: 'op', role: 'Operator', capabilities: [Capabilities.INSPECTION_RESULTS_READ] };
    workspace.dirty = true;
    await nextTick();
    await shell.get('[data-testid="btn-switch-legacy"]').trigger('click');
    await nextTick();
    const dialogAfterOp = document.body.querySelector('[data-testid="legacy-switch-dirty-confirm-dialog"]');
    expect(dialogAfterOp === null || dialogAfterOp.getAttribute('data-state') === 'closed').toBe(true);
    expect(assignSpy).toHaveBeenCalledWith('/index.html');
    vi.unstubAllGlobals();
    shell.unmount();
  });
});
