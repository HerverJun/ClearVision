import { describe, it, expect, vi, beforeEach } from 'vitest';
import { setActivePinia, createPinia } from 'pinia';
import { useWorkspaceStore } from '@/stores/workspace';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('workspace store persistence revision & preview contract', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'test-token');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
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
            operators: [{ id: 'op-1', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 120 }] }],
            connections: [],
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

  it('rejects stale expectedPersistenceRevision with 409 PSV011 without overwriting saved state', async () => {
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
        return jsonResponse(
          { code: 'PSV011', error: '工程版本已过期，请刷新后重试。' },
          409
        );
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

  it('sends live flow snapshot and parameter values to /flows/preview-node', async () => {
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
});
