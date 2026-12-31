import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { ApiError, describeApiError, isPersistenceConflictError, syncApiSessionBinding } from '@/lib/apiClient';
import {
  buildCreateProjectImportPayload,
  parseAndValidateProjectImportJson,
} from '@/lib/projectTransfer';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('projects store contracts, transfer parsing & rapid project switch', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-eng');
    syncApiSessionBinding('tok-eng');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('handles rename revision conflict -> refresh -> retry and syncs open workspace project', async () => {
    let serverRev = 5;
    let serverName = '服务端新名';
    const putBodies: Record<string, unknown>[] = [];

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (method === 'GET' && url.endsWith('/projects/p1')) {
          return jsonResponse({
            id: 'p1',
            name: serverName,
            persistenceRevision: serverRev,
            flow: { operators: [], connections: [] },
          });
        }
        if (method === 'PUT' && url.endsWith('/projects/p1')) {
          const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
          putBodies.push(body);
          if (body.expectedPersistenceRevision !== serverRev) {
            return jsonResponse({ code: 'PSV011', error: 'Revision conflict' }, 409);
          }
          serverRev += 1;
          serverName = String(body.name);
          return jsonResponse({ id: 'p1', name: serverName, persistenceRevision: serverRev });
        }
        return jsonResponse({}, 404);
      })
    );

    const projects = useProjectsStore();
    const workspace = useWorkspaceStore();
    await workspace.openProject('p1');

    let caught: unknown;
    try {
      await projects.renameProject('p1', '目标改名', 3);
    } catch (err) {
      caught = err;
    }
    expect(isPersistenceConflictError(caught)).toBe(true);
    expect(putBodies[0]).toEqual({ name: '目标改名', expectedPersistenceRevision: 3 });

    const refreshed = await projects.refreshProjectDetail('p1');
    expect(refreshed.persistenceRevision).toBe(5);

    const updated = await projects.renameProject('p1', '目标改名', 5);
    expect(updated.persistenceRevision).toBe(6);
    expect(workspace.currentProject?.name).toBe('目标改名');
    expect(workspace.persistenceRevision).toBe(6);
    expect(projects.projects.find((p) => p.id === 'p1')?.name).toBe('目标改名');
  });

  it('cleans current project on 204/404 delete and preserves state with GV031 message on 409', async () => {
    let mode: 'running' | 'ok' | 'gone' = 'running';
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (method === 'GET' && url.endsWith('/projects/p-del')) {
          return jsonResponse({ id: 'p-del', name: '待删工程', persistenceRevision: 2, flow: { operators: [], connections: [] } });
        }
        if (method === 'DELETE' && url.endsWith('/projects/p-del')) {
          if (mode === 'running') return jsonResponse({ code: 'GV031', error: 'Running' }, 409);
          if (mode === 'gone') return jsonResponse({ error: 'Not found' }, 404);
          return new Response(null, { status: 204 });
        }
        return jsonResponse({}, 404);
      })
    );

    const projects = useProjectsStore();
    const workspace = useWorkspaceStore();
    await workspace.openProject('p-del');

    let runErr: unknown;
    try {
      await projects.deleteProject('p-del');
    } catch (err) {
      runErr = err;
    }
    expect(describeApiError(runErr)).toBe('工程正在运行检测中，请先停止检测后再操作。');
    expect((runErr as { code?: string })?.code).toBe('GV031');
    expect(describeApiError(new ApiError('Forbidden', { status: 403 }))).toBe('当前账号没有执行该操作的权限。');
    expect(describeApiError(new ApiError('Failed to fetch', { status: 0 }))).toBe('无法连接本地服务，请确认程序正在运行。');
    expect(workspace.currentProject?.id).toBe('p-del');

    mode = 'ok';
    const delRes = await projects.deleteProject('p-del');
    expect(delRes).toEqual({ wasCurrent: true, alreadyGone: false });
    expect(workspace.currentProject).toBeNull();
    expect(projects.projects).toHaveLength(0);

    mode = 'gone';
    projects.upsertProjectSummary({ id: 'p-del', name: '已删项' });
    const goneRes = await projects.deleteProject('p-del');
    expect(goneRes.alreadyGone).toBe(true);
    expect(projects.projects).toHaveLength(0);
  });

  it('parses legacy/new import JSON (stripping source IDs) and separates draft vs saved export', async () => {
    const rawJson = JSON.stringify({
      version: '1.0',
      project: {
        id: 'old-proj-id',
        name: '检测模板',
        flow: {
          id: 'old-flow-id',
          operators: [{ id: 'op-1', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 120 }] }],
          connections: [],
        },
        globalVariables: { variables: [{ id: 'gv-1', name: 'cnt', valueType: 'Int64', initialValue: 0 }] },
      },
    });

    const parsed = parseAndValidateProjectImportJson(rawJson, ['检测模板']);
    expect(parsed.suggestedName).toBe('检测模板 (导入)');
    const importPayload = buildCreateProjectImportPayload(parsed, { name: parsed.suggestedName });
    expect((importPayload.flow as Record<string, unknown>).id).toBeUndefined();

    const blobs: string[] = [];
    URL.createObjectURL = vi.fn((obj: Blob | MediaSource) => {
      const reader = new FileReader();
      reader.onload = () => blobs.push(String(reader.result ?? ''));
      reader.readAsText(obj as Blob, 'utf-8');
      return 'blob:mock';
    });
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if ((init?.method ?? 'GET') === 'POST' && url.endsWith('/projects')) {
          return jsonResponse({ id: 'new-id', name: importPayload.name, persistenceRevision: 1, flow: importPayload.flow }, 201);
        }
        return jsonResponse({
          id: 'new-id',
          name: '检测模板 (导入)',
          persistenceRevision: 1,
          flow: { operators: [{ id: 'op-1', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 120 }] }], connections: [] },
        });
      })
    );

    const projects = useProjectsStore();
    const workspace = useWorkspaceStore();
    const created = await projects.importProject(importPayload);
    expect(created.id).toBe('new-id');

    await workspace.openProject('new-id');
    workspace.setFlowSnapshotProvider(() => ({
      operators: [{ id: 'op-1', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 200 }] }],
      connections: [],
    }));
    workspace.markDirty(1);

    const draftExp = await projects.exportProjectJson({ projectId: 'new-id', mode: 'draft' });
    const savedExp = await projects.exportProjectJson({ projectId: 'new-id', mode: 'saved' });
    await new Promise((r) => setTimeout(r, 10));

    expect(draftExp.includedUnsavedDraft).toBe(true);
    expect(savedExp.includedUnsavedDraft).toBe(false);
    expect(JSON.parse(blobs[0]!).project.flow.operators[0].parameters[0].value).toBe(200);
    expect(JSON.parse(blobs[1]!).project.flow.operators[0].parameters[0].value).toBe(120);
  });

  it('discards out-of-order openProject response when switching projects rapidly', async () => {
    let resolveSlowA!: (resp: Response) => void;
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        if (String(input).endsWith('/projects/p-a')) {
          return new Promise<Response>((r) => {
            resolveSlowA = r;
          });
        }
        return Promise.resolve(jsonResponse({ id: 'p-b', name: '工程B', persistenceRevision: 2, flow: { operators: [], connections: [] } }));
      })
    );

    const workspace = useWorkspaceStore();
    const pA = workspace.openProject('p-a');
    await workspace.openProject('p-b');
    resolveSlowA(jsonResponse({ id: 'p-a', name: '工程A', persistenceRevision: 9, flow: { operators: [], connections: [] } }));
    expect(await pA).toBeNull();
    expect(workspace.currentProject?.id).toBe('p-b');
  });
});
