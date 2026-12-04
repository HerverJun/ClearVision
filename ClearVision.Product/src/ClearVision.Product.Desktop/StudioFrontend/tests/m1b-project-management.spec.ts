import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest';
import { mount, flushPromises } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { defineComponent, ref, provide } from 'vue';
import {
  buildCreateProjectImportPayload,
  buildProjectExportEnvelope,
  createProjectExportFilename,
  parseAndValidateProjectImportJson,
  suggestUniqueImportName,
} from '@/lib/projectTransfer';
import { setUnauthorizedHandler, syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import ProjectsView from '@/views/ProjectsView.vue';
import WorkspaceView from '@/views/WorkspaceView.vue';
import RenameProjectDialog from '@/components/projects/RenameProjectDialog.vue';
import DeleteProjectDialog from '@/components/projects/DeleteProjectDialog.vue';
import CreateProjectDialog from '@/components/projects/CreateProjectDialog.vue';
import ImportProjectDialog from '@/components/projects/ImportProjectDialog.vue';
import type { ProjectDetail, ProjectSummary } from '@/types/studio';

function makeJsonResponse(status: number, body?: unknown): Response {
  const text = body === undefined ? '' : JSON.stringify(body);
  return new Response(text, {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function seedRoleSession(role: 'Admin' | 'Engineer' | 'Operator', token = 'tok-test'): void {
  const auth = useAuthStore();
  const capabilities =
    role === 'Operator'
      ? [Capabilities.INSPECTION_RESULTS_READ]
      : [Capabilities.PROJECT_EDIT, Capabilities.INSPECTION_RESULTS_READ];

  auth.token = token;
  auth.user = {
    id: `user-${role.toLowerCase()}`,
    userId: `user-${role.toLowerCase()}`,
    username: role.toLowerCase(),
    displayName: role,
    role,
    capabilities,
    passwordPolicy: { minimumLength: 8 },
  };
  auth.initialized = true;
  syncApiSessionBinding(token);
}

function makeProjectDetail(overrides: Partial<ProjectDetail> = {}): ProjectDetail {
  const id = overrides.id ?? '11111111-1111-1111-1111-111111111111';
  return {
    id,
    name: overrides.name ?? '基线检测工程',
    description: overrides.description ?? '初始描述',
    version: '1.0.0',
    persistenceRevision: overrides.persistenceRevision ?? 1,
    createdAt: '2026-12-01T08:00:00Z',
    modifiedAt: '2026-12-04T10:00:00Z',
    flow: overrides.flow ?? {
      id,
      name: 'MainFlow',
      operators: [
        {
          id: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
          name: '图像采集',
          type: 'ImageAcquisition',
          x: 100,
          y: 120,
          isEnabled: true,
          inputPorts: [],
          outputPorts: [
            {
              id: 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
              name: 'Image',
              dataType: 'Image',
              direction: 'Output',
              isRequired: false,
            },
          ],
          parameters: [],
        },
        {
          id: 'cccccccc-cccc-cccc-cccc-cccccccccccc',
          name: '阈值分割',
          type: 'Thresholding',
          x: 360,
          y: 120,
          isEnabled: true,
          inputPorts: [
            {
              id: 'dddddddd-dddd-dddd-dddd-dddddddddddd',
              name: 'Image',
              dataType: 'Image',
              direction: 'Input',
              isRequired: true,
            },
          ],
          outputPorts: [],
          parameters: [
            {
              id: 'eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee',
              name: 'Threshold',
              displayName: '阈值',
              dataType: 'double',
              value: 128,
              defaultValue: 128,
            },
          ],
        },
      ],
      connections: [
        {
          id: 'ffffffff-ffff-ffff-ffff-ffffffffffff',
          sourceOperatorId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
          sourcePortId: 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
          targetOperatorId: 'cccccccc-cccc-cccc-cccc-cccccccccccc',
          targetPortId: 'dddddddd-dddd-dddd-dddd-dddddddddddd',
        },
      ],
      decisionConfiguration: {
        mode: 'FinalDecision',
        defaultOutcome: 'Ng',
      },
    },
    globalVariables: overrides.globalVariables ?? {
      schemaVersion: '1.0',
      variables: [
        {
          id: '99999999-9999-9999-9999-999999999999',
          name: 'ok_count',
          displayName: 'OK 计数',
          valueType: 'Int64',
          initialValue: 0,
          manualWriteAllowed: true,
        },
      ],
      sourceBindings: [],
      targetBindings: [],
    },
    assets: overrides.assets,
  };
}

describe('M1-B projectTransfer 纯函数校验与往返归一化', () => {
  it('能解析旧版包络与新版含全局变量的 JSON，剥离源 project.id / flow.id 并避让重名', () => {
    const legacyJson = JSON.stringify({
      version: '1.0',
      exportTime: '2026-12-04T10:00:00Z',
      project: {
        id: 'old-proj-id',
        name: '旧入口工程',
        description: '从旧版导出',
        flow: {
          id: 'old-flow-id',
          name: 'LegacyFlow',
          operators: [
            { id: 'op-1', type: 'ImageAcquisition', name: '采图', x: 10, y: 20, inputPorts: [], outputPorts: [], parameters: [] },
          ],
          connections: [],
          decisionConfiguration: { mode: 'FinalDecision' },
        },
      },
    });

    const parsed = parseAndValidateProjectImportJson(legacyJson, ['旧入口工程 (导入)']);
    expect(parsed.sourceFormat).toBe('envelope');
    expect(parsed.suggestedName).toBe('旧入口工程 (导入 2)');
    expect(parsed.operatorCount).toBe(1);
    expect(parsed.hasDecisionConfiguration).toBe(true);
    expect(parsed.globalVariableCount).toBe(0);
    expect(parsed.flow.id).toBeUndefined();

    const payload = buildCreateProjectImportPayload(parsed, { name: parsed.suggestedName });
    expect((payload as unknown as Record<string, unknown>).id).toBeUndefined();
    expect(payload.flow.id).toBeUndefined();
    expect(payload.flow.decisionConfiguration).toEqual({ mode: 'FinalDecision' });
    expect(payload.flow.operators[0].id).toBe('op-1');
  });

  it('无效 JSON、缺少 flow 或算子节点非法时在本地抛出错误', () => {
    expect(() => parseAndValidateProjectImportJson('{ bad json')).toThrow('JSON 格式无效');
    expect(() => parseAndValidateProjectImportJson('{}')).toThrow('缺少 project 或 flow');
    expect(() =>
      parseAndValidateProjectImportJson(JSON.stringify({ project: { name: 'x', flow: { operators: 'bad', connections: [] } } }))
    ).toThrow('flow.operators 必须为数组');
    expect(() =>
      parseAndValidateProjectImportJson(
        JSON.stringify({ project: { name: 'x', flow: { operators: [{ name: 'missing-id-and-type' }], connections: [] } } })
      )
    ).toThrow('缺少有效的 id 或 type');
  });

  it('新版导出格式兼容旧版 { version, exportTime, project: { flow } } 并保留全局变量与安全文件名', () => {
    const detail = makeProjectDetail({ name: 'PCB/检测:工位*1' });
    const env = buildProjectExportEnvelope(detail);
    expect(env.version).toBe('1.0');
    expect(env.project.flow.operators).toHaveLength(2);
    expect(env.project.flow.decisionConfiguration).toEqual({ mode: 'FinalDecision', defaultOutcome: 'Ng' });
    expect(env.project.globalVariables).toEqual(detail.globalVariables);
    expect(createProjectExportFilename(detail.name, new Date(2026, 11, 4))).toBe('PCB_检测_工位_1_2026-12-04.cvproj.json');
    expect(suggestUniqueImportName('A', ['A (导入)', 'A (导入 2)'])).toBe('A (导入 3)');
  });
});

describe('M1-B 核心状态机与交互验收（重命名冲突重试 / 同组件切工程 / 删除500与断网核对 / 权限 / 原子导入）', () => {
  let fetchMock: ReturnType<typeof vi.fn>;
  let originalCreateObjectUrl: typeof URL.createObjectURL;
  let originalRevokeObjectUrl: typeof URL.revokeObjectURL;

  beforeEach(() => {
    setActivePinia(createPinia());
    window.localStorage.clear();
    window.sessionStorage.clear();
    setUnauthorizedHandler(null);
    syncApiSessionBinding(null);
    fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    originalCreateObjectUrl = URL.createObjectURL;
    originalRevokeObjectUrl = URL.revokeObjectURL;
    URL.createObjectURL = vi.fn(() => 'blob:mock-download');
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
  });

  afterEach(() => {
    URL.createObjectURL = originalCreateObjectUrl;
    URL.revokeObjectURL = originalRevokeObjectUrl;
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('M1B-U1: 重命名仅提交 name + expectedPersistenceRevision；409 冲突保留用户输入、刷新最新版本后重试成功并同步列表与当前工程', async () => {
    seedRoleSession('Engineer');
    const workspace = useWorkspaceStore();

    const projectA = makeProjectDetail({
      id: 'proj-a',
      name: '原工程A',
      description: '不可被重命名覆盖的描述',
      persistenceRevision: 1,
    });
    const projectAExternalRev2 = makeProjectDetail({
      id: 'proj-a',
      name: '旧入口改过流程的A',
      description: '不可被重命名覆盖的描述',
      persistenceRevision: 2,
    });

    // 加载工程 A 到工作台（列表页重命名时 dirty 必为 false）
    fetchMock.mockResolvedValueOnce(makeJsonResponse(200, projectA));
    await workspace.openProject('proj-a');
    expect(workspace.persistenceRevision).toBe(1);
    expect(workspace.dirty).toBe(false);

    const wrapper = mount(RenameProjectDialog, {
      props: {
        open: true,
        project: workspace.projects[0] as ProjectSummary,
      },
      attachTo: document.body,
    });
    try {
      await flushPromises();

      // 1. 用户输入新名称提交（携带本地 rev #1），后端返回 409 PSV011
      const input = document.body.querySelector('[data-testid="rename-project-input"]') as HTMLInputElement;
      input.value = '我的新工程名';
      input.dispatchEvent(new Event('input'));
      await flushPromises();

      fetchMock.mockResolvedValueOnce(
        makeJsonResponse(409, { code: 'PSV011', error: 'Project was updated by another save.' })
      );
      (document.body.querySelector('[data-testid="rename-project-form"]') as HTMLFormElement).dispatchEvent(
        new Event('submit', { cancelable: true })
      );
      await flushPromises();

      // 核对第一次重命名载荷仅含 name + expectedPersistenceRevision
      const firstPutCall = fetchMock.mock.calls[1];
      expect(firstPutCall[1].method).toBe('PUT');
      const firstPutBody = JSON.parse(String(firstPutCall[1].body));
      expect(firstPutBody).toEqual({
        name: '我的新工程名',
        expectedPersistenceRevision: 1,
      });
      expect(firstPutBody.description).toBeUndefined();
      expect(firstPutBody.flow).toBeUndefined();

      // 断言冲突后弹窗未关闭、用户输入完整保留、出现刷新按钮
      expect((document.body.querySelector('[data-testid="rename-project-input"]') as HTMLInputElement).value).toBe(
        '我的新工程名'
      );
      expect(document.body.querySelector('[data-testid="rename-refresh-latest-btn"]')).not.toBeNull();

      // 2. 点击「刷新最新版本」拉取 rev #2
      fetchMock.mockResolvedValueOnce(makeJsonResponse(200, projectAExternalRev2));
      (document.body.querySelector('[data-testid="rename-refresh-latest-btn"]') as HTMLButtonElement).click();
      await flushPromises();

      // 断言用户输入仍保留，并同步最新 rev #2
      expect((document.body.querySelector('[data-testid="rename-project-input"]') as HTMLInputElement).value).toBe(
        '我的新工程名'
      );
      expect(workspace.persistenceRevision).toBe(2);

      // 3. 用刷新到的 rev #2 重试重命名 → 服务端返回 200（推进到 rev #3）
      fetchMock.mockResolvedValueOnce(
        makeJsonResponse(200, {
          ...projectAExternalRev2,
          name: '我的新工程名',
          persistenceRevision: 3,
        })
      );
      (document.body.querySelector('[data-testid="rename-project-form"]') as HTMLFormElement).dispatchEvent(
        new Event('submit', { cancelable: true })
      );
      await flushPromises();

      const retryPutBody = JSON.parse(String(fetchMock.mock.calls[3][1].body));
      expect(retryPutBody).toEqual({
        name: '我的新工程名',
        expectedPersistenceRevision: 2,
      });

      // 重命名成功后直接同步列表与当前工程的名称及 persistenceRevision
      expect(workspace.projects[0].name).toBe('我的新工程名');
      expect(workspace.projects[0].persistenceRevision).toBe(3);
      expect(workspace.currentProject?.name).toBe('我的新工程名');
      expect(workspace.persistenceRevision).toBe(3);
    } finally {
      wrapper.unmount();
    }

    // 4. 刷新工程详情返回 404 时，通过 notFound: true 精准收敛并清理
    fetchMock.mockResolvedValueOnce(new Response('', { status: 404 }));
    const notFoundRefresh = await workspace.refreshProjectDetail('proj-a');
    expect(notFoundRefresh.found).toBe(false);
    expect(notFoundRefresh.notFound).toBe(true);
    expect(workspace.projects).toHaveLength(0);
    expect(workspace.currentProject).toBeNull();
  });

  it('M1B-U2: 同组件切工程 (/projects/A/workspace -> /projects/B/workspace) 触发 onBeforeRouteUpdate 三选一守卫，且快速切工程防乱序', async () => {
    seedRoleSession('Engineer');
    const workspace = useWorkspaceStore();

    const projA = makeProjectDetail({ id: 'proj-a', name: '工程A', persistenceRevision: 1 });
    const projB = makeProjectDetail({ id: 'proj-b', name: '工程B', persistenceRevision: 2 });

    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url.endsWith('/operators/library')) return makeJsonResponse(200, []);
      if (url.endsWith('/projects/proj-a') && (!init?.method || init.method === 'GET')) {
        return makeJsonResponse(200, projA);
      }
      if (url.endsWith('/projects/proj-b') && (!init?.method || init.method === 'GET')) {
        return makeJsonResponse(200, projB);
      }
      if (url.endsWith('/projects/proj-a') && init?.method === 'PUT') {
        return makeJsonResponse(409, { code: 'PSV011', error: 'conflict' });
      }
      if (url.endsWith('/projects/proj-b') && init?.method === 'PUT') {
        return makeJsonResponse(200, { ...projB, persistenceRevision: 3 });
      }
      if (url.endsWith('/projects/proj-b/flow') && init?.method === 'PUT') {
        return makeJsonResponse(200, { persistenceRevision: 4, flow: projB.flow });
      }
      return makeJsonResponse(200, []);
    });

    const DummyProjects = defineComponent({ template: '<div data-testid="projects-page">projects</div>' });
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/projects', name: 'projects', component: DummyProjects },
        { path: '/projects/:id/workspace', name: 'workspace', component: WorkspaceView },
      ],
    });
    await router.push('/projects/proj-a/workspace');
    await router.isReady();

    const Host = defineComponent({
      setup() {
        provide(STUDIO_TOPBAR_READY_KEY, ref(false));
      },
      template: '<router-view />',
    });

    const wrapper = mount(Host, {
      global: {
        plugins: [router],
        stubs: {
          FlowCanvasHost: {
            template: '<div data-testid="stub-canvas" />',
            methods: { serializeFlow: () => projA.flow, resizeCanvas: () => {}, fitToView: () => {} },
          },
          OperatorSidebar: true,
          ParameterPanel: true,
          NodePreviewPanel: true,
        },
      },
      attachTo: document.body,
    });
    await flushPromises();
    expect(workspace.currentProject?.id).toBe('proj-a');

    // 在工程 A 制造未保存脏修改
    workspace.markDirty(1);
    expect(workspace.dirty).toBe(true);

    // 1. 同组件从 A 切到 B → 弹出守卫框，选「留在当前工程」
    const nav1 = router.push('/projects/proj-b/workspace');
    await flushPromises();
    expect(document.body.querySelector('[data-testid="workspace-unsaved-guard-dialog"]')).not.toBeNull();
    (document.body.querySelector('[data-testid="unsaved-guard-stay-btn"]') as HTMLButtonElement).click();
    await nav1;
    await flushPromises();
    expect(router.currentRoute.value.params.id).toBe('proj-a');
    expect(workspace.dirty).toBe(true);

    // 2. 再次从 A 切到 B → 选「保存并继续」，但工程 A 保存遇 409 冲突 → 取消切换留在 A
    const nav2 = router.push('/projects/proj-b/workspace');
    await flushPromises();
    (document.body.querySelector('[data-testid="unsaved-guard-save-btn"]') as HTMLButtonElement).click();
    await nav2;
    await flushPromises();
    expect(router.currentRoute.value.params.id).toBe('proj-a');
    expect(workspace.conflictMessage).toContain('PSV011');

    // 3. 再次从 A 切到 B → 选「放弃修改并继续」→ 成功切换到工程 B
    const nav3 = router.push('/projects/proj-b/workspace');
    await flushPromises();
    (document.body.querySelector('[data-testid="unsaved-guard-discard-btn"]') as HTMLButtonElement).click();
    await nav3;
    await flushPromises();
    expect(router.currentRoute.value.params.id).toBe('proj-b');
    expect(workspace.currentProject?.id).toBe('proj-b');
    expect(workspace.dirty).toBe(false);

    // 4. 在工程 B 置脏，离开工作台切回 /projects → 触发 onBeforeRouteLeave，选「保存并继续」成功后放行
    workspace.markDirty(2);
    const nav4 = router.push('/projects');
    await flushPromises();
    expect(document.body.querySelector('[data-testid="workspace-unsaved-guard-dialog"]')).not.toBeNull();
    (document.body.querySelector('[data-testid="unsaved-guard-save-btn"]') as HTMLButtonElement).click();
    await nav4;
    await flushPromises();
    expect(router.currentRoute.value.name).toBe('projects');
    expect(workspace.dirty).toBe(false);

    wrapper.unmount();

    // 5. 快速连续 openProject 防乱序：A 响应慢于 B，最终保留 B
    let resolveSlowA!: (res: Response) => void;
    fetchMock.mockImplementationOnce(
      () => new Promise<Response>((resolve) => { resolveSlowA = resolve; })
    );
    fetchMock.mockResolvedValueOnce(makeJsonResponse(200, projB));

    const pA = workspace.openProject('proj-a');
    const pB = workspace.openProject('proj-b');
    await pB;
    resolveSlowA(makeJsonResponse(200, projA));
    const resA = await pA;
    expect(resA).toBeNull();
    expect(workspace.currentProject?.id).toBe('proj-b');
  });

  it('M1B-U3: 删除四场景与 500 / 网络断开 (status 0) 结果未确认核对收敛', async () => {
    seedRoleSession('Engineer');
    const workspace = useWorkspaceStore();

    const currentProj = makeProjectDetail({ id: 'proj-cur', name: '当前运行工程', persistenceRevision: 2 });
    const otherProj = makeProjectDetail({ id: 'proj-other', name: '其他工程', persistenceRevision: 1 });
    workspace.projects = [currentProj, otherProj];
    fetchMock.mockResolvedValueOnce(makeJsonResponse(200, currentProj));
    await workspace.openProject('proj-cur');

    // 1. 删除非当前工程成功 (204) -> 当前工程丝毫不受影响
    fetchMock.mockResolvedValueOnce(new Response(null, { status: 204 }));
    const delOther = await workspace.deleteProject('proj-other');
    expect(delOther.deleted).toBe(true);
    expect(delOther.wasCurrent).toBe(false);
    expect(workspace.projects.map((p) => p.id)).toEqual(['proj-cur']);
    expect(workspace.currentProject?.id).toBe('proj-cur');

    // 2. 删除当前工程遇到运行中 409 GV031 -> 保留列表与当前工程
    const wrapper = mount(DeleteProjectDialog, {
      props: { open: true, project: workspace.projects[0] },
      attachTo: document.body,
    });
    try {
      await flushPromises();

      fetchMock.mockResolvedValueOnce(
        makeJsonResponse(409, { code: 'GV031', error: 'Project is currently running.' })
      );
      (document.body.querySelector('[data-testid="delete-confirm-btn"]') as HTMLButtonElement).click();
      await flushPromises();
      expect(document.body.querySelector('[data-testid="delete-error-alert"]')?.textContent).toContain('GV031');
      expect(workspace.projects.map((p) => p.id)).toEqual(['proj-cur']);
      expect(workspace.currentProject?.id).toBe('proj-cur');

      // 3. 删除返回 HTTP 500 -> 进入结果未确认态，不提前移除；点核对 GET 返 200 -> 保留列表并提示仍在服务端
      fetchMock.mockResolvedValueOnce(makeJsonResponse(500, { error: 'Internal Server Error' }));
      (document.body.querySelector('[data-testid="delete-confirm-btn"]') as HTMLButtonElement).click();
      await flushPromises();

      expect(document.body.querySelector('[data-testid="delete-uncertain-alert"]')).not.toBeNull();
      expect(workspace.projects.map((p) => p.id)).toEqual(['proj-cur']);
      expect(workspace.currentProject?.id).toBe('proj-cur');

      fetchMock.mockResolvedValueOnce(makeJsonResponse(200, currentProj));
      (document.body.querySelector('[data-testid="delete-verify-status-btn"]') as HTMLButtonElement).click();
      await flushPromises();

      expect(document.body.querySelector('[data-testid="delete-verify-exists-notice"]')).not.toBeNull();
      expect(workspace.projects.map((p) => p.id)).toEqual(['proj-cur']);
      expect(workspace.currentProject?.id).toBe('proj-cur');

      // 4. 删除遇到网络断开 (status 0) -> 进入结果未确认态；点核对 GET 返 404 -> 正确清理列表和当前工程
      fetchMock.mockRejectedValueOnce(new TypeError('Failed to fetch'));
      (document.body.querySelector('[data-testid="delete-confirm-btn"]') as HTMLButtonElement).click();
      await flushPromises();

      expect(document.body.querySelector('[data-testid="delete-uncertain-alert"]')).not.toBeNull();
      expect(workspace.projects.map((p) => p.id)).toEqual(['proj-cur']);
      expect(workspace.currentProject?.id).toBe('proj-cur');

      fetchMock.mockResolvedValueOnce(new Response('', { status: 404 }));
      (document.body.querySelector('[data-testid="delete-verify-status-btn"]') as HTMLButtonElement).click();
      await flushPromises();

      expect(workspace.projects).toHaveLength(0);
      expect(workspace.currentProject).toBeNull();
      expect(workspace.persistenceRevision).toBeNull();
    } finally {
      wrapper.unmount();
    }

    // 5. HTTP 400 不再视为未确认分支
    fetchMock.mockResolvedValueOnce(makeJsonResponse(400, { error: 'Bad Request' }));
    const res400 = await workspace.deleteProject('proj-bad');
    expect(res400.deleted).toBe(false);
    expect(res400.uncertain).toBeUndefined();

    // 6. 删除在途 401 -> 带专门提示触发全局未授权回跳
    const auth = useAuthStore();
    const handleUnauthSpy = vi.spyOn(auth, 'handleUnauthorized').mockImplementation(() => {});
    fetchMock.mockResolvedValueOnce(makeJsonResponse(401, { error: 'Unauthorized' }));
    const res401 = await workspace.deleteProject('proj-any');
    expect(res401.deleted).toBe(false);
    expect(handleUnauthSpy).toHaveBeenCalledWith(
      expect.objectContaining({
        notice: expect.stringContaining('删除过程中登录状态失效'),
      })
    );
  });

  it('M1B-U4: 单次 POST 原子导入失败不留空工程，工作台草稿导出与列表已保存导出来源严格区分', async () => {
    seedRoleSession('Engineer');
    const workspace = useWorkspaceStore();
    const savedProj = makeProjectDetail({ id: 'proj-1', name: '主工程', persistenceRevision: 2 });
    fetchMock.mockResolvedValueOnce(makeJsonResponse(200, savedProj));
    await workspace.openProject('proj-1');

    // 修改画布快照但不保存
    const draftFlow = structuredClone(savedProj.flow!);
    ((draftFlow.operators[1].parameters as Array<Record<string, unknown>>)[0]).value = 222;
    workspace.setFlowSnapshotProvider(() => draftFlow);
    workspace.markDirty(1);

    // 拦截 Blob 捕获导出内容
    const capturedBlobs: string[] = [];
    const OrigBlob = globalThis.Blob;
    vi.stubGlobal(
      'Blob',
      class MockBlob extends OrigBlob {
        constructor(parts?: BlobPart[], options?: BlobPropertyBag) {
          super(parts, options);
          if (parts?.[0] && typeof parts[0] === 'string') {
            capturedBlobs.push(parts[0]);
          }
        }
      }
    );

    // 1. 工作台导出草稿：不发 GET 请求，导出内容包含未保存的 Threshold=222
    const callCountBeforeDraft = fetchMock.mock.calls.length;
    const draftRes = await workspace.exportProjectJson({ projectId: 'proj-1', mode: 'draft' });
    expect(draftRes.exported).toBe(true);
    expect(draftRes.includedUnsavedDraft).toBe(true);
    expect(fetchMock.mock.calls.length).toBe(callCountBeforeDraft);
    const draftJson = JSON.parse(capturedBlobs[0]);
    expect(draftJson.project.flow.operators[1].parameters[0].value).toBe(222);

    // 2. 列表导出已保存版本：发 GET /projects/proj-1，导出服务端 Threshold=128
    fetchMock.mockResolvedValueOnce(makeJsonResponse(200, savedProj));
    const savedRes = await workspace.exportProjectJson({ projectId: 'proj-1', mode: 'saved' });
    expect(savedRes.exported).toBe(true);
    expect(savedRes.includedUnsavedDraft).toBe(false);
    const savedJson = JSON.parse(capturedBlobs[1]);
    expect(savedJson.project.flow.operators[1].parameters[0].value).toBe(128);

    // 3. 导入对话框测试：无效 JSON 发出 0 次 POST；合法 JSON 仅发 1 次 POST，409 PSV027 保留弹窗与输入
    const importWrapper = mount(ImportProjectDialog, {
      props: { open: true },
      attachTo: document.body,
    });
    try {
      await flushPromises();

      const makeMockFile = (content: string, filename: string): File => {
        const f = new File([content], filename, { type: 'application/json' });
        Object.defineProperty(f, 'text', {
          value: async () => content,
          configurable: true,
        });
        return f;
      };

      const fileInput = document.body.querySelector('[data-testid="import-project-file-input"]') as HTMLInputElement;
      const badFile = makeMockFile('{ broken', 'bad.cvproj.json');
      Object.defineProperty(fileInput, 'files', { value: [badFile], configurable: true });
      fileInput.dispatchEvent(new Event('change'));
      await flushPromises();

      expect(document.body.querySelector('[data-testid="import-project-error"]')?.textContent).toContain('JSON 格式无效');
      expect((document.body.querySelector('[data-testid="import-submit-btn"]') as HTMLButtonElement).disabled).toBe(true);

      // 上传合法文件（带 assets 触发边界警示）
      const goodEnvelope = buildProjectExportEnvelope(
        makeProjectDetail({
          id: 'source-id',
          name: '待导入工程',
          assets: { schemaVersion: 1, calibrationAssets: [{ assetId: 'cal-1' }], spatialAssets: [] },
        })
      );
      const goodFile = makeMockFile(JSON.stringify(goodEnvelope), 'good.cvproj.json');
      Object.defineProperty(fileInput, 'files', { value: [goodFile], configurable: true });
      fileInput.dispatchEvent(new Event('change'));
      await flushPromises();

      expect(document.body.querySelector('[data-testid="import-boundary-warning"]')).not.toBeNull();
      expect(document.body.querySelector('[data-testid="import-summary-gvars"]')?.textContent?.trim()).toBe('1');

      // 提交返回 409 PSV027 -> 弹窗保留且仅发 1 次 POST
      const callsBeforeImport = fetchMock.mock.calls.length;
      fetchMock.mockResolvedValueOnce(
        makeJsonResponse(409, { code: 'PSV027', error: 'a project with the same name already exists.' })
      );
      (document.body.querySelector('[data-testid="import-project-form"]') as HTMLFormElement).dispatchEvent(
        new Event('submit', { cancelable: true })
      );
      await flushPromises();

      expect(fetchMock.mock.calls.length).toBe(callsBeforeImport + 1);
      const postPayload = JSON.parse(String(fetchMock.mock.calls[callsBeforeImport][1].body));
      expect(postPayload.id).toBeUndefined();
      expect(postPayload.flow.id).toBeUndefined();
      expect(postPayload.globalVariables.variables).toHaveLength(1);
      expect(document.body.querySelector('[data-testid="import-project-error"]')?.textContent).toContain('已存在名为');
    } finally {
      importWrapper.unmount();
    }
  });

  it('M1B-U5: Operator 下 project.edit 只限制写操作（新建/导入/重命名/删除禁用且 0 写请求；列表导出与演示引导可用）且无 Blob Demo', async () => {
    seedRoleSession('Operator');
    const existing = makeProjectDetail({ id: 'proj-op', name: '产线工程', persistenceRevision: 3 });

    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url.endsWith('/projects') && (!init?.method || init.method === 'GET')) {
        return makeJsonResponse(200, [existing]);
      }
      if (url.endsWith('/projects/proj-op') && (!init?.method || init.method === 'GET')) {
        return makeJsonResponse(200, existing);
      }
      if (url.endsWith('/demo/guide')) {
        return makeJsonResponse(200, {
          title: 'ClearVision 演示指南',
          description: 'PCB 演示',
          steps: [{ step: 1, title: '选择图像', description: '选图', expectedResult: '显示图像' }],
          tips: ['拖拽算子'],
        });
      }
      return makeJsonResponse(403, { code: 'ProjectEditPermissionRequired' });
    });

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/projects', name: 'projects', component: ProjectsView },
        { path: '/projects/:id/workspace', name: 'workspace', component: defineComponent({ template: '<div />' }) },
      ],
    });
    await router.push('/projects');
    await router.isReady();

    const wrapper = mount(ProjectsView, {
      global: { plugins: [router] },
      attachTo: document.body,
    });
    await flushPromises();

    // 写按钮全部禁用
    expect((wrapper.get('[data-testid="btn-create-project"]').element as HTMLButtonElement).disabled).toBe(true);
    expect((wrapper.get('[data-testid="btn-import-project"]').element as HTMLButtonElement).disabled).toBe(true);
    expect((wrapper.get('[data-testid="rename-project-proj-op"]').element as HTMLButtonElement).disabled).toBe(true);
    expect((wrapper.get('[data-testid="delete-project-proj-op"]').element as HTMLButtonElement).disabled).toBe(true);

    // 读操作全部可用：导出已保存 JSON 与查看演示引导
    const exportBtn = wrapper.get('[data-testid="export-project-proj-op"]');
    expect((exportBtn.element as HTMLButtonElement).disabled).toBe(false);
    await exportBtn.trigger('click');
    await flushPromises();

    const guideBtn = wrapper.get('[data-testid="btn-demo-guide"]');
    expect((guideBtn.element as HTMLButtonElement).disabled).toBe(false);
    await guideBtn.trigger('click');
    await flushPromises();
    expect(document.body.querySelector('[data-testid="demo-guide-dialog"]')?.textContent).toContain('ClearVision 演示指南');

    // 全程 0 次写请求（POST/PUT/DELETE）
    const writeCalls = fetchMock.mock.calls.filter(([, init]) => {
      const method = String((init as RequestInit | undefined)?.method ?? 'GET').toUpperCase();
      return method !== 'GET';
    });
    expect(writeCalls).toHaveLength(0);

    wrapper.unmount();

    // 验证新建弹窗绝不包含 Blob Demo 入口
    seedRoleSession('Engineer');
    const createWrapper = mount(CreateProjectDialog, {
      props: { open: true },
      attachTo: document.body,
    });
    await flushPromises();
    const dialogText = document.body.querySelector('[data-testid="create-project-dialog"]')?.textContent ?? '';
    expect(dialogText).toContain('PCB 缺陷检测演示');
    expect(dialogText).toContain('简单检测演示');
    expect(dialogText.toLowerCase()).not.toContain('blob');
    createWrapper.unmount();
  });
});
