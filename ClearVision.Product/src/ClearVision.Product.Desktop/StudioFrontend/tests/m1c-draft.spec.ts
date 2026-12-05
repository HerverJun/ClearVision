import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { mount, flushPromises } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { nextTick } from 'vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { buildLocalDraftStorageKey, createLocalDraftStore } from '@/lib/localDraft';
import { Capabilities } from '@/lib/permissions';
import { useAuthStore } from '@/stores/auth';
import { LOCAL_DRAFT_DEBOUNCE_MS, useWorkspaceStore } from '@/stores/workspace';
import AppShell from '@/components/shell/AppShell.vue';
import WorkspaceView from '@/views/WorkspaceView.vue';
import type { ProjectFlowData } from '@/types/studio';

const jsonRes = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const clickByTestId = (id: string) => (document.body.querySelector(`[data-testid="${id}"]`) as HTMLButtonElement).click();

const makeFlow = (threshold: number, opIds = ['op-1']): ProjectFlowData => ({
  name: 'MainFlow',
  operators: opIds.map((id, i) => ({
    id, name: id, type: 'Thresholding', x: 100 + i * 200, y: 120, isEnabled: true,
    inputPorts: [], outputPorts: [], parameters: [{ name: 'Threshold', value: threshold }],
  })),
  connections: [],
  decisionConfiguration: { finalDecisionBinding: { operatorId: opIds[0], key: 'Ok' }, missingDecisionPolicy: 'Fail' },
});

function setUser(id: string, username: string) {
  const auth = useAuthStore();
  auth.token = `tok-${id}`;
  auth.user = { id, userId: id, username, role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT] };
  syncApiSessionBinding(auth.token);
}

function installCanvasStubs() {
  const noop = vi.fn();
  const ctx = new Proxy({ measureText: () => ({ width: 40 }), createLinearGradient: () => ({ addColorStop: noop }) }, {
    get: (t, p) => (p in t ? (t as Record<PropertyKey, unknown>)[p] : noop),
  });
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(ctx as unknown as CanvasRenderingContext2D);
  if (typeof globalThis.ResizeObserver === 'undefined')
    globalThis.ResizeObserver = class { observe() {} unobserve() {} disconnect() {} } as unknown as typeof ResizeObserver;
}

async function mountWorkspace(projectId: string) {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/projects/:id/workspace', name: 'workspace', component: WorkspaceView }] });
  await router.push(`/projects/${projectId}/workspace`); await router.isReady();
  const wrapper = mount({ components: { AppShell }, template: '<AppShell><router-view /></AppShell>' }, { attachTo: document.body, global: { plugins: [router] } });
  await flushPromises(); await nextTick();
  return wrapper;
}

describe('M1-C: save revision guard, debounced local draft & dirty reload confirmation', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear(); window.localStorage.clear();
    syncApiSessionBinding(null);
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    installCanvasStubs();
  });
  afterEach(() => { vi.useRealTimers(); vi.restoreAllMocks(); document.body.innerHTML = ''; });

  it('keeps dirty and local draft on mid-save edit, then clears both on next clean save', async () => {
    vi.useFakeTimers(); setUser('u-a', 'alice');
    let rev = 3, firstPut = true, liveFlow = makeFlow(120);
    let resolveFirstPut!: (r: Response) => void;
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input), method = init?.method ?? 'GET';
      if (method === 'GET' && url.endsWith('/projects/p1')) return jsonRes({ id: 'p1', name: 'Proj1', persistenceRevision: rev, flow: makeFlow(100) });
      if (method === 'PUT' && url.endsWith('/projects/p1')) {
        if (firstPut) { firstPut = false; return new Promise<Response>((r) => { resolveFirstPut = r; }); }
        return jsonRes({ id: 'p1', name: 'Proj1', persistenceRevision: ++rev });
      }
      if (method === 'PUT' && url.endsWith('/projects/p1/flow'))
        return jsonRes({ projectId: 'p1', persistenceRevision: ++rev, flow: JSON.parse(String(init?.body)) });
      return jsonRes({}, 404);
    }));
    const store = useWorkspaceStore();
    await store.openProject('p1');
    store.setFlowSnapshotProvider(() => liveFlow);
    store.markDirty();
    await vi.advanceTimersByTimeAsync(LOCAL_DRAFT_DEBOUNCE_MS);
    const key = buildLocalDraftStorageKey('u-a', 'p1')!;
    expect(window.localStorage.getItem(key)).not.toBeNull();
    const save1 = store.saveProject();
    liveFlow = makeFlow(180, ['op-1', 'op-2']);
    store.markDirty();
    await vi.advanceTimersByTimeAsync(LOCAL_DRAFT_DEBOUNCE_MS);
    resolveFirstPut(jsonRes({ id: 'p1', name: 'Proj1', persistenceRevision: ++rev }));
    await save1;
    expect(store.dirty).toBe(true);
    expect(store.persistenceRevision).toBe(5);
    expect(JSON.parse(window.localStorage.getItem(key)!).flow.operators).toHaveLength(2);
    await store.saveProject();
    expect(store.dirty).toBe(false);
    expect(window.localStorage.getItem(key)).toBeNull();
  });

  it('increments flowRevision for both argless and numeric markDirty calls', () => {
    setUser('u-a', 'alice');
    const store = useWorkspaceStore();
    expect(store.flowRevision).toBe(0);
    store.markDirty(); expect(store.flowRevision).toBe(1);
    store.markDirty(); expect(store.flowRevision).toBe(2);
    store.markDirty(5); expect(store.flowRevision).toBe(5);
    store.markDirty(3); expect(store.flowRevision).toBe(6);
  });

  it('debounces draft write, restores latest edit for same user, isolates other users, and cancels on reset', async () => {
    vi.useFakeTimers(); setUser('u-a', 'alice');
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) =>
      String(input).endsWith('/projects/p2') ? jsonRes({ id: 'p2', name: 'Proj2', persistenceRevision: 7, flow: makeFlow(100) }) : jsonRes({}, 404)
    ));
    const store = useWorkspaceStore();
    await store.openProject('p2');
    let liveFlow = makeFlow(130);
    store.setFlowSnapshotProvider(() => liveFlow);
    store.markDirty(1); await vi.advanceTimersByTimeAsync(200);
    liveFlow = makeFlow(195, ['op-1', 'op-final']);
    store.markDirty(2);
    const keyA = buildLocalDraftStorageKey('u-a', 'p2')!;
    expect(window.localStorage.getItem(keyA)).toBeNull();
    await vi.advanceTimersByTimeAsync(LOCAL_DRAFT_DEBOUNCE_MS);
    expect(window.localStorage.getItem(keyA)).not.toBeNull();
    await store.openProject('p2');
    expect(store.pendingLocalDraft?.basePersistenceRevision).toBe(7);
    expect(store.pendingLocalDraft?.flow.decisionConfiguration).toEqual(liveFlow.decisionConfiguration);
    expect(store.restoreLocalDraft()?.operators).toHaveLength(2);
    expect(store.dirty).toBe(true); expect(store.pendingLocalDraft).toBeNull();
    setUser('u-b', 'bob');
    await store.openProject('p2'); expect(store.pendingLocalDraft).toBeNull();
    store.markDirty(); store.resetWorkspaceSession();
    await vi.advanceTimersByTimeAsync(LOCAL_DRAFT_DEBOUNCE_MS + 100);
    expect(window.localStorage.getItem(buildLocalDraftStorageKey('u-b', 'p2')!)).toBeNull();
  });

  it('shows non-dismissible local draft modal on open with only discard/restore actions', async () => {
    setUser('u-a', 'alice');
    createLocalDraftStore({ userProvider: () => useAuthStore().user }).write({ id: 'p4', name: 'Proj4' }, makeFlow(188, ['op-1', 'op-draft']), 2);
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/operators/library')) return jsonRes([]);
      if (url.endsWith('/projects/p4')) return jsonRes({ id: 'p4', name: 'Proj4', persistenceRevision: 2, flow: makeFlow(100) });
      return jsonRes({}, 404);
    }));
    const wrapper = await mountWorkspace('p4');
    const workspace = useWorkspaceStore();
    const dialog = () => document.body.querySelector('[data-testid="workspace-local-draft-dialog"]');
    expect(document.body.querySelector('[data-testid="workspace-local-draft-banner"]')).toBeNull();
    expect(dialog()?.getAttribute('data-state')).toBe('open');
    expect(Array.from(dialog()!.querySelectorAll('button')).map((b) => b.textContent?.trim())).toEqual(['丢弃草稿', '恢复本机草稿']);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    document.body.dispatchEvent(new Event('pointerdown', { bubbles: true }));
    await flushPromises(); await nextTick();
    expect(dialog()?.getAttribute('data-state')).toBe('open');
    clickByTestId('btn-restore-local-draft'); await flushPromises(); await nextTick();
    expect(dialog()).toBeNull(); expect(workspace.dirty).toBe(true);
    expect(workspace.currentProject?.flow?.operators).toHaveLength(2);
    await workspace.openProject('p4'); await flushPromises(); await nextTick();
    expect(dialog()?.getAttribute('data-state')).toBe('open');
    clickByTestId('btn-discard-local-draft'); await flushPromises(); await nextTick();
    expect(dialog()).toBeNull(); expect(workspace.pendingLocalDraft).toBeNull();
    expect(window.localStorage.getItem(buildLocalDraftStorageKey('u-a', 'p4')!)).toBeNull();
    wrapper.unmount();
  });

  it('preserves canvas and dirty on reload cancel, and discards draft then reloads on confirm', async () => {
    setUser('u-a', 'alice');
    let getCount = 0;
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/operators/library')) return jsonRes([]);
      if (url.endsWith('/projects/p3')) { getCount += 1; return jsonRes({ id: 'p3', name: 'Proj3', persistenceRevision: 2, flow: makeFlow(100) }); }
      return jsonRes({}, 404);
    }));
    const wrapper = await mountWorkspace('p3');
    const workspace = useWorkspaceStore();
    workspace.setFlowSnapshotProvider(() => makeFlow(222, ['op-1', 'op-local']));
    workspace.markDirty();
    await new Promise((r) => setTimeout(r, LOCAL_DRAFT_DEBOUNCE_MS + 60));
    const key = buildLocalDraftStorageKey('u-a', 'p3')!, getBefore = getCount;
    clickByTestId('btn-reload-project'); await nextTick();
    expect(document.body.querySelector('[data-testid="workspace-reload-confirm-dialog"]')).not.toBeNull();
    clickByTestId('reload-confirm-cancel-btn'); await flushPromises();
    expect(getCount).toBe(getBefore); expect(workspace.dirty).toBe(true);
    expect(workspace.getDraftExportSnapshot()?.flow?.operators).toHaveLength(2);
    workspace.conflictMessage = 'PSV011'; await nextTick();
    clickByTestId('btn-refresh-authoritative'); await nextTick();
    clickByTestId('reload-confirm-proceed-btn'); await flushPromises();
    expect(getCount).toBe(getBefore + 1); expect(workspace.dirty).toBe(false);
    expect(workspace.pendingLocalDraft).toBeNull();
    expect(window.localStorage.getItem(key)).toBeNull();
    wrapper.unmount();
  });
});
