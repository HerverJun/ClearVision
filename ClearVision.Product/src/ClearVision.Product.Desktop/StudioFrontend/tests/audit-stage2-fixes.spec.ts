import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { useAiAgentStore } from '@/stores/aiAgent';
import { useAiModelsStore } from '@/stores/aiModels';
import { useWorkspaceStore } from '@/stores/workspace';
import { isPersistenceConflictError } from '@/lib/apiClient';
import { ImageCanvas } from '@/engine/core/canvas/imageCanvas.js';

function jsonRes(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function deferred<T>() {
  let resolve!: (v: T) => void;
  const promise = new Promise<T>((res) => { resolve = res; });
  return { promise, resolve };
}

describe('Stage 2 audit regression fixes', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.localStorage.clear();
    window.sessionStorage.clear();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    delete document.documentElement.dataset.theme;
    document.documentElement.classList.remove('dark');
    vi.unstubAllGlobals();
  });

  it('clears workspace dirty state when AI flow apply succeeds and keeps concurrent rename on saveProject', async () => {
    const workspace = useWorkspaceStore();
    const aiAgent = useAiAgentStore();
    const saveMetaGate = deferred<Response>();

    vi.stubGlobal('fetch', vi.fn((url: string, init?: RequestInit) => {
      if (url.endsWith('/projects/p1/bundle') && init?.method === 'PUT') {
        return saveMetaGate.promise;
      }
      if (url.endsWith('/projects/p1/flow') && init?.method === 'PUT') {
        return Promise.resolve(jsonRes({
          persistenceRevision: 2,
          flow: { operators: [{ id: 'op-ai', type: 'Threshold' }], connections: [] },
        }));
      }
      if (url.endsWith('/projects/p1') && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonRes({
          id: 'p1', name: '初始工程', persistenceRevision: 1, createdAt: '2026-01-01T00:00:00Z',
          flow: { operators: [], connections: [] },
        }));
      }
      return Promise.resolve(jsonRes({}));
    }));

    await workspace.openProject('p1');
    workspace.markDirty();
    expect(workspace.dirty).toBe(true);

    aiAgent.turns = [{
      id: 't1', role: 'assistant', status: 'done', text: 'ok', steps: [], parameterChanges: [], runs: [], images: [],
      flow: { operators: [{ id: 'op-ai', type: 'Threshold' }], connections: [] },
      commitId: null, appliedProjectId: null, errorMessage: '', retryable: false,
      promptText: '', imageId: null, modelId: 'm1', modelName: 'test-model',
    }];
    await aiAgent.applyTurnFlow('t1');
    expect(workspace.dirty).toBe(false);
    expect(workspace.persistenceRevision).toBe(2);

    const saving = workspace.saveProject();
    workspace.syncRenamedProject('p1', '并发新名称', '2026-01-02T00:00:00Z', 3);
    saveMetaGate.resolve(jsonRes({ id: 'p1', name: '旧名称', description: '', persistenceRevision: 3, flow: { operators: [], connections: [] } }));
    await saving;
    expect(workspace.currentProject?.name).toBe('并发新名称');
  });

  it('passes session snapshot options to refreshAdminState after createProviderWithModels', async () => {
    const aiModels = useAiModelsStore();
    const authHeaders: string[] = [];
    vi.stubGlobal('fetch', vi.fn((url: string, init?: RequestInit) => {
      const h = new Headers(init?.headers);
      authHeaders.push(`${url}:${h.get('Authorization') ?? ''}`);
      if (url.endsWith('/ai/providers') && init?.method === 'POST') return Promise.resolve(jsonRes({ id: 'prov-1', name: 'Test' }));
      return Promise.resolve(jsonRes([]));
    }));

    await aiModels.createProviderWithModels({ name: 'Test', protocol: 'openai', baseUrl: 'https://example.com' } as never);
    expect(authHeaders.some((x) => x.includes('/ai/models'))).toBe(true);
    expect(isPersistenceConflictError({ status: 409 })).toBe(false);
  });

  it('handles ImageCanvas dark theme background, invalid loadImage source, and zero-size resetView', async () => {
    const canvas = document.createElement('canvas');
    canvas.id = 'audit-test-canvas';
    const parent = document.createElement('div');
    parent.appendChild(canvas);
    document.body.appendChild(parent);
    const fillStyles: string[] = [];
    const ctx = {
      clearRect: vi.fn(),
      fillRect: vi.fn(),
      setTransform: vi.fn(),
      save: vi.fn(),
      restore: vi.fn(),
      translate: vi.fn(),
      scale: vi.fn(),
      drawImage: vi.fn(),
      beginPath: vi.fn(),
      stroke: vi.fn(),
      fillText: vi.fn(),
      set fillStyle(v: string) { fillStyles.push(v); },
      get fillStyle() { return fillStyles.at(-1) ?? ''; },
    };
    vi.spyOn(canvas, 'getContext').mockReturnValue(ctx as unknown as CanvasRenderingContext2D);
    vi.stubGlobal('requestAnimationFrame', (cb: FrameRequestCallback) => { cb(0); return 1; });
    vi.stubGlobal('cancelAnimationFrame', vi.fn());

    document.documentElement.dataset.theme = 'dark';
    const ic = new ImageCanvas('audit-test-canvas');
    expect(fillStyles).toContain('#11161d');

    await expect(ic.loadImage(12345 as unknown as string)).rejects.toThrow(TypeError);

    ic.image = { width: 0, height: 0 } as HTMLImageElement;
    ic.scale = 1;
    ic.offset = { x: 0, y: 0 };
    ic.resetView();
    expect(Number.isFinite(ic.scale)).toBe(true);
    expect(Number.isFinite(ic.offset.x)).toBe(true);
    ic.destroy();
    parent.remove();
  });
});
