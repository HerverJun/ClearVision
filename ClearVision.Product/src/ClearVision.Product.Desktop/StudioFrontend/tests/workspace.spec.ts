import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { setActivePinia, createPinia } from 'pinia';
import { AUTO_PREVIEW_DEBOUNCE_MS, useWorkspaceStore } from '@/stores/workspace';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('workspace store persistence revision, preview cost policy & concurrency', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'test-token');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('chains expectedPersistenceRevision across project metadata and flow save', async () => {
    const requests: Array<{ url: string; method: string; body: Record<string, unknown> | null }> = [];
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const body = init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : null;
      requests.push({ url, method, body });

      if (method === 'GET' && url.endsWith('/projects/proj-1')) {
        return jsonResponse({
          id: 'proj-1',
          name: 'DemoVision',
          description: 'existing project',
          persistenceRevision: 3,
          flow: {
            name: 'MainFlow',
            operators: [{ id: 'op-1', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 120 }] }],
            connections: [],
            decisionConfiguration: {
              finalDecisionBinding: null,
              missingDecisionPolicy: 'Invalid',
            },
          },
        });
      }

      if (method === 'PUT' && url.endsWith('/projects/proj-1')) {
        expect(body?.expectedPersistenceRevision).toBe(3);
        return jsonResponse({
          id: 'proj-1',
          name: 'DemoVision',
          description: 'existing project',
          persistenceRevision: 4,
        });
      }

      if (method === 'PUT' && url.endsWith('/projects/proj-1/flow')) {
        expect(body?.expectedPersistenceRevision).toBe(4);
        expect(body?.name).toBe('MainFlow');
        expect(body?.decisionConfiguration).toEqual({
          finalDecisionBinding: null,
          missingDecisionPolicy: 'Invalid',
        });
        return jsonResponse({
          projectId: 'proj-1',
          persistenceRevision: 5,
          flow: body,
        });
      }

      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);
    const store = useWorkspaceStore();
    await store.openProject('proj-1');
    store.setFlowSnapshotProvider(() => ({
      operators: [{ id: 'op-1', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 145 }] }],
      connections: [],
    }));
    store.markDirty(2);

    const outcome = await store.saveProject();

    expect(outcome.saved).toBe(true);
    expect(outcome.conflict).toBe(false);
    expect(outcome.revision).toBe(5);
    expect(store.persistenceRevision).toBe(5);
    expect(store.dirty).toBe(false);
    expect(requests.map((r) => `${r.method} ${r.url}`)).toEqual([
      'GET http://localhost:5000/api/projects/proj-1',
      'PUT http://localhost:5000/api/projects/proj-1',
      'PUT http://localhost:5000/api/projects/proj-1/flow',
    ]);
  });

  it('V7: rejects stale expectedPersistenceRevision with 409 PSV011 without overwriting saved state', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (method === 'GET' && url.endsWith('/projects/proj-2')) {
        return jsonResponse({
          id: 'proj-2',
          name: 'StaleCheck',
          persistenceRevision: 7,
          flow: { operators: [], connections: [] },
        });
      }
      if (method === 'PUT' && url.endsWith('/projects/proj-2')) {
        return jsonResponse({ code: 'PSV011', error: '工程版本已过期，请刷新后重试。' }, 409);
      }
      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);
    const store = useWorkspaceStore();
    await store.openProject('proj-2');
    store.markDirty(1);

    const outcome = await store.saveProject({ expectedRevisionOverride: 5 });

    expect(outcome.saved).toBe(false);
    expect(outcome.conflict).toBe(true);
    expect(store.persistenceRevision).toBe(7);
    expect(store.conflictMessage).toContain('PSV011');
    expect(store.dirty).toBe(true);
  });

  it('sends live flow snapshot, draft authority, and parameter values to /flows/preview-node', async () => {
    const capturedBodies: Record<string, unknown>[] = [];
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/projects/proj-3')) {
        return jsonResponse({
          id: 'proj-3',
          name: 'PreviewCheck',
          persistenceRevision: 2,
          flow: { operators: [], connections: [] },
        });
      }
      if (url.endsWith('/flows/preview-node')) {
        capturedBodies.push(JSON.parse(String(init?.body)) as Record<string, unknown>);
        return jsonResponse({
          success: true,
          projectId: 'proj-3',
          targetNodeId: 'node-a',
          executionTimeMs: 14,
          outputImageBase64: 'iVBORw0KGgo=',
          outputData: { BlobCount: 3 },
        });
      }
      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);
    const store = useWorkspaceStore();
    await store.openProject('proj-3');
    store.setSelectedNode({
      id: 'node-a',
      type: 'BlobAnalysis',
      parameters: [{ name: 'MinArea', value: 250 }],
    });
    store.setFlowSnapshotProvider(() => ({
      operators: [
        {
          id: 'node-acq',
          type: 'ImageAcquisition',
          parameters: [
            { name: 'SourceType', value: 'File' },
            { name: 'FilePath', value: 'sample.bmp' },
          ],
        },
        { id: 'node-a', type: 'BlobAnalysis', parameters: [{ name: 'MinArea', value: 250 }] },
      ],
      connections: [],
    }));

    const result = await store.previewNode();

    expect(result?.success).toBe(true);
    expect(store.previewImageSourceKind).toBe('output');
    expect(store.previewResult?.outputData).toEqual({ BlobCount: 3 });
    expect(capturedBodies).toHaveLength(1);
    const capturedBody = capturedBodies[0]!;
    expect(capturedBody.projectId).toBe('proj-3');
    expect(capturedBody.targetNodeId).toBe('node-a');
    expect(capturedBody.expectedProjectRevision).toBe(2);
    expect(capturedBody.capabilityManifest).toEqual(['FileRead']);
    expect(typeof capturedBody.confirmationId).toBe('string');
    expect(typeof capturedBody.auditId).toBe('string');
    expect(capturedBody.confirmationId).not.toBe(capturedBody.auditId);
    expect(capturedBody.parameters).toEqual({ MinArea: 250 });
  });

  it('V1: coalesces rapid edits into 1 request after 350ms for light operators, and blocks camera & high-cost auto preview', async () => {
    vi.useFakeTimers();
    let previewCalls = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/projects/proj-v1')) {
        return jsonResponse({
          id: 'proj-v1',
          name: 'CostPolicy',
          persistenceRevision: 1,
          flow: { operators: [], connections: [] },
        });
      }
      if (url.endsWith('/flows/preview-node')) {
        previewCalls += 1;
        return jsonResponse({
          success: true,
          projectId: 'proj-v1',
          targetNodeId: 'node-light',
          executionTimeMs: 12,
          outputImageBase64: 'iVBORw0KGgo=',
        });
      }
      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);
    const store = useWorkspaceStore();
    await store.openProject('proj-v1');
    store.setAutoPreviewEnabled(true);

    // 1. Light operator: 5 rapid edits -> strictly 1 request after 350ms
    store.setSelectedNode({
      id: 'node-light',
      type: 'Thresholding',
      parameters: [{ name: 'Threshold', value: 128 }],
    });
    expect(store.selectedPreviewPolicy.autoPreviewAllowed).toBe(true);

    for (let i = 0; i < 5; i += 1) {
      store.notifyParameterEdited('node-light');
      await vi.advanceTimersByTimeAsync(80);
    }
    expect(previewCalls).toBe(0);
    await vi.advanceTimersByTimeAsync(AUTO_PREVIEW_DEBOUNCE_MS);
    expect(previewCalls).toBe(1);

    // 2. Real camera ImageAcquisition: blocked with reason, 0 auto requests
    store.setSelectedNode({
      id: 'node-cam',
      type: 'ImageAcquisition',
      parameters: [{ name: 'SourceType', value: 'Camera' }],
    });
    expect(store.selectedPreviewPolicy.autoPreviewAllowed).toBe(false);
    expect(store.selectedPreviewPolicy.reason).toContain('相机');
    store.notifyParameterEdited('node-cam');
    await vi.advanceTimersByTimeAsync(600);
    expect(previewCalls).toBe(1);

    // 3. High-cost DeepLearning / TemplateMatching: blocked with reason, 0 auto requests
    store.setSelectedNode({
      id: 'node-dl',
      type: 'DeepLearning',
      parameters: [{ name: 'Confidence', value: 0.5 }],
    });
    expect(store.selectedPreviewPolicy.autoPreviewAllowed).toBe(false);
    expect(store.selectedPreviewPolicy.reason).toContain('手动预览');
    store.notifyParameterEdited('node-dl');
    await vi.advanceTimersByTimeAsync(600);
    expect(previewCalls).toBe(1);
  });

  it('V2: drops slow response from node A after switching to node B so B image, status and timing stay intact', async () => {
    let resolveNodeA!: (resp: Response) => void;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/projects/proj-v2')) {
        return jsonResponse({
          id: 'proj-v2',
          name: 'SwitchGuard',
          persistenceRevision: 1,
          flow: { operators: [], connections: [] },
        });
      }
      if (url.endsWith('/flows/preview-node')) {
        const body = JSON.parse(String(init?.body)) as { targetNodeId: string };
        if (body.targetNodeId === 'node-a') {
          return await new Promise<Response>((resolve) => {
            resolveNodeA = resolve;
          });
        }
        return jsonResponse({
          success: true,
          projectId: 'proj-v2',
          targetNodeId: 'node-b',
          executionTimeMs: 22,
          outputImageBase64: 'NODE_B_IMAGE',
        });
      }
      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);
    const store = useWorkspaceStore();
    await store.openProject('proj-v2');

    // Start slow preview on node A
    store.setSelectedNode({ id: 'node-a', type: 'Thresholding', parameters: [] });
    const nodeAPromise = store.previewNode('node-a');

    // Switch to node B and finish B's preview first
    store.setSelectedNode({ id: 'node-b', type: 'BlobAnalysis', parameters: [] });
    await store.previewNode('node-b');
    expect(store.previewResult?.targetNodeId).toBe('node-b');
    expect(store.previewResult?.outputImageBase64).toBe('NODE_B_IMAGE');
    expect(store.previewResult?.executionTimeMs).toBe(22);

    // Late response from node A finally arrives (even if fetch resolved despite abort)
    resolveNodeA(
      jsonResponse({
        success: true,
        projectId: 'proj-v2',
        targetNodeId: 'node-a',
        executionTimeMs: 999,
        outputImageBase64: 'STALE_NODE_A_IMAGE',
      })
    );
    await nodeAPromise;

    // Node B state must remain completely untouched
    expect(store.selectedNode?.id).toBe('node-b');
    expect(store.previewResult?.targetNodeId).toBe('node-b');
    expect(store.previewResult?.outputImageBase64).toBe('NODE_B_IMAGE');
    expect(store.previewResult?.executionTimeMs).toBe(22);
    expect(store.previewLoading).toBe(false);
  });

  it('V3: cancels pending debounced auto-preview so no request is sent afterwards', async () => {
    vi.useFakeTimers();
    let previewCalls = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/projects/proj-v3')) {
        return jsonResponse({
          id: 'proj-v3',
          name: 'CancelDebounce',
          persistenceRevision: 1,
          flow: { operators: [], connections: [] },
        });
      }
      if (url.endsWith('/flows/preview-node')) {
        previewCalls += 1;
        return jsonResponse({ success: true, projectId: 'proj-v3', targetNodeId: 'node-1' });
      }
      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);
    const store = useWorkspaceStore();
    await store.openProject('proj-v3');
    store.setAutoPreviewEnabled(true);
    store.setSelectedNode({ id: 'node-1', type: 'Thresholding', parameters: [] });

    store.notifyParameterEdited('node-1');
    expect(store.previewPendingDebounce).toBe(true);

    await vi.advanceTimersByTimeAsync(150);
    store.cancelPreview();
    expect(store.previewPendingDebounce).toBe(false);

    await vi.advanceTimersByTimeAsync(600);
    expect(previewCalls).toBe(0);
  });
});
