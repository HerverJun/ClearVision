import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { mount, flushPromises } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { defineComponent, h, nextTick, ref, watch } from 'vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import WorkspaceView from '@/views/WorkspaceView.vue';
import FinalDecisionDialog from '@/components/workspace/FinalDecisionDialog.vue';
import TemplateLibraryDialog from '@/components/workspace/TemplateLibraryDialog.vue';
import ParameterRecommendBar from '@/components/workspace/ParameterRecommendBar.vue';
import WireSequenceAssistBar from '@/components/workspace/WireSequenceAssistBar.vue';
import NPointCalibrationWorkbench from '@/components/workspace/NPointCalibrationWorkbench.vue';
import RoiEditorPanel from '@/components/workspace/RoiEditorPanel.vue';
import type { FlowOperatorNode, OperatorMetadata, ProjectFlowData } from '@/types/studio';

const jsonRes = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const THRESHOLD_DEFS = [{ name: 'Threshold', dataType: 'int', defaultValue: 128 }];
const DL_DEFS = [{ name: 'Confidence', dataType: 'double', defaultValue: 0.5 }];
const OPERATORS: OperatorMetadata[] = [
  { type: 'Thresholding', displayName: '二值化', category: '预处理', parameters: THRESHOLD_DEFS },
  { type: 'DeepLearning', displayName: '深度学习', category: 'AI', parameters: DL_DEFS },
  { type: 'DetectionSequenceJudge', displayName: '线序判定', category: '判定', parameters: [{ name: 'ExpectedOrder', dataType: 'string', defaultValue: 'R,G,B' }] },
];
const UPSTREAM_NODE: FlowOperatorNode = Object.freeze({
  id: 'op-dl', name: '上游检测', type: 'DeepLearning', x: 100, y: 120, isEnabled: true,
  inputPorts: [], outputPorts: [], parameters: [{ name: 'Confidence', value: 0.5 }],
});
const JUDGE_NODE: FlowOperatorNode = {
  id: 'op-judge', name: '线序判定', type: 'DetectionSequenceJudge', x: 360, y: 120, isEnabled: true,
  inputPorts: [], outputPorts: [], parameters: [{ name: 'ExpectedOrder', value: 'R,G,B' }],
};
const THRESHOLD_NODE: FlowOperatorNode = {
  id: 'op-th', name: '阈值分割', type: 'Thresholding', x: 120, y: 260, isEnabled: true,
  inputPorts: [], outputPorts: [], parameters: [{ name: 'Threshold', value: 120 }],
};
const NPOINT_NODE: FlowOperatorNode = {
  id: 'op-npt', name: 'N点标定', type: 'NPointCalibration', x: 240, y: 260, isEnabled: true,
  inputPorts: [], outputPorts: [], parameters: [{ name: 'PointPairs', value: '[]' }],
};
const INITIAL_FLOW: ProjectFlowData = {
  name: 'MainFlow',
  operators: [UPSTREAM_NODE, JUDGE_NODE, THRESHOLD_NODE],
  connections: [],
  decisionConfiguration: { finalDecisionBinding: null, missingDecisionPolicy: 'Invalid' },
};
const TEMPLATE_FLOW: ProjectFlowData = {
  name: 'TemplateFlow',
  operators: [{ id: 'tpl-op-1', name: '模板节点', type: 'Thresholding', x: 140, y: 140, isEnabled: true, parameters: [] }],
  connections: [],
};

describe('M2C-B: WorkspaceView 总装接线与参数回写契约', () => {
  const patchSpy = vi.fn().mockReturnValue(true);
  const serializeSpy = vi.fn<() => ProjectFlowData>(() => INITIAL_FLOW);
  const previewTargets: string[] = [];
  const FlowCanvasHostStub = defineComponent({
    name: 'FlowCanvasHost',
    props: { flow: { type: Object, default: null }, operatorMap: { type: Object, default: null }, readOnly: Boolean },
    setup(props, { expose }) {
      const syncedFlow = ref<ProjectFlowData | null>(null);
      watch(() => props.flow, (next) => { syncedFlow.value = (next as ProjectFlowData | null) ?? null; });
      expose({
        serializeFlow: () => syncedFlow.value ?? serializeSpy(),
        patchNodeParameters: patchSpy, fitToView: vi.fn(), addOperator: vi.fn(), setDecisionConfiguration: vi.fn(), setGlobalVariableSchema: vi.fn(),
      });
      return () => h('div', { 'data-testid': 'flow-canvas-stub', 'data-op-count': props.flow?.operators?.length ?? 0 });
    },
  });

  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    window.localStorage.clear();
    patchSpy.mockClear().mockReturnValue(true);
    serializeSpy.mockClear().mockReturnValue(INITIAL_FLOW);
    previewTargets.length = 0;
    if (typeof globalThis.ResizeObserver === 'undefined') {
      globalThis.ResizeObserver = class { observe() {} unobserve() {} disconnect() {} } as unknown as typeof ResizeObserver;
    }
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    const auth = useAuthStore();
    auth.token = 'tok-admin';
    auth.user = { id: 'u1', userId: 'u1', username: 'admin', role: 'Admin', capabilities: [Capabilities.PROJECT_EDIT, Capabilities.USERS_READ] };
    syncApiSessionBinding(auth.token);
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/operators/library')) return jsonRes(OPERATORS);
      if (url.endsWith('/projects/p-asm')) return jsonRes({ id: 'p-asm', name: '总装工程', persistenceRevision: 4, flow: INITIAL_FLOW });
      if (url.endsWith('/flows/preview-node')) {
        const body = JSON.parse(String(init?.body ?? '{}')) as { targetNodeId?: string };
        if (body.targetNodeId) previewTargets.push(body.targetNodeId);
        return jsonRes({ success: true, executionTimeMs: 9 });
      }
      return jsonRes([]);
    }));
  });

  afterEach(() => {
    delete (window as unknown as { __CLEARVISION_STARTUP__?: unknown }).__CLEARVISION_STARTUP__;
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  async function mountWorkspace(path = '/projects/p-asm/workspace') {
    const host = document.createElement('div');
    host.id = 'studio-topbar-actions';
    document.body.appendChild(host);
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/projects/:id/workspace', name: 'workspace', component: WorkspaceView }] });
    await router.push(path);
    await router.isReady();
    const wrapper = mount({ template: '<router-view />' }, {
      attachTo: document.body,
      global: { plugins: [router], provide: { [STUDIO_TOPBAR_READY_KEY as symbol]: ref(true) }, stubs: { FlowCanvasHost: FlowCanvasHostStub } },
    });
    await flushPromises();
    await nextTick();
    return wrapper;
  }

  it('套用模板无确认弹窗、更新画布 flow 且显式标脏并同步清空旧 decisionConfiguration', async () => {
    const confirmSpy = vi.spyOn(window, 'confirm');
    const wrapper = await mountWorkspace();
    const workspace = useWorkspaceStore();
    workspace.setSelectedNode(THRESHOLD_NODE);
    expect(workspace.dirty).toBe(false);
    wrapper.findComponent(TemplateLibraryDialog).vm.$emit('apply-flow', {
      template: { id: 'tpl-1', name: '标准检测模板', description: '', industry: '3C', tags: [], flowJson: '{}' },
      flow: TEMPLATE_FLOW,
    });
    await nextTick();
    expect(confirmSpy).not.toHaveBeenCalled();
    expect(document.body.querySelector('[role="alertdialog"]')).toBeNull();
    expect(workspace.dirty).toBe(true);
    expect(workspace.selectedNode).toBeNull();
    expect(workspace.currentProject?.flow?.decisionConfiguration).toBeNull();
    expect(wrapper.findComponent(FlowCanvasHostStub).props('flow')).toEqual({ ...TEMPLATE_FLOW, decisionConfiguration: null });

    // 模拟后端首次保存因跨工程主键冲突重映射算子 ID 后，画布必须同步权威新 ID，二次保存不再提交旧模板 ID
    const flowPuts: Array<Record<string, unknown>> = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const body = init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : {};
      if (url.endsWith('/projects/p-asm')) return jsonRes({ id: 'p-asm', name: '总装工程', persistenceRevision: (body.expectedPersistenceRevision as number) + 1 });
      if (url.endsWith('/projects/p-asm/flow')) {
        flowPuts.push(body);
        const remapped = { ...TEMPLATE_FLOW, decisionConfiguration: null, operators: [{ ...(TEMPLATE_FLOW.operators[0] as Record<string, unknown>), id: 'remapped-op-1' }] };
        return jsonRes({ projectId: 'p-asm', persistenceRevision: (body.expectedPersistenceRevision as number) + 1, flow: remapped, globalVariables: { variables: [], sourceBindings: [], targetBindings: [{ operatorId: 'remapped-op-1' }] } });
      }
      return jsonRes({});
    }));
    await workspace.saveProject();
    await nextTick();
    expect((wrapper.findComponent(FlowCanvasHostStub).props('flow')?.operators?.[0] as Record<string, unknown>)?.id).toBe('remapped-op-1');
    await workspace.saveProject();
    expect(((flowPuts[1]?.operators as Array<Record<string, unknown>>)?.[0])?.id).toBe('remapped-op-1');
    wrapper.unmount();
  });

  it('携带 ?dialog=finalDecision 进入工作台时等待画布同步后再打开弹窗，不覆盖为空画布', async () => {
    serializeSpy.mockReturnValue({ operators: [], connections: [], decisionConfiguration: null });
    const wrapper = await mountWorkspace('/projects/p-asm/workspace?dialog=finalDecision');
    const dialog = wrapper.findComponent(FinalDecisionDialog);
    expect(dialog.props('open')).toBe(true);
    expect(dialog.props('flow')?.operators).toHaveLength(3);
    expect(dialog.props('decisionConfiguration')).toEqual(INITIAL_FLOW.decisionConfiguration);
    wrapper.unmount();
  });

  it('参数推荐与线序上游回写均经 patchNodeParameters 并按目标节点类型解析参数定义', async () => {
    const wrapper = await mountWorkspace();
    const workspace = useWorkspaceStore();
    workspace.setSelectedNode(THRESHOLD_NODE);
    await nextTick();
    wrapper.findComponent(ParameterRecommendBar).vm.$emit('update-parameters', { nodeId: THRESHOLD_NODE.id, patch: { Threshold: 165 } });
    expect(patchSpy).toHaveBeenLastCalledWith('op-th', { Threshold: 165 }, THRESHOLD_DEFS);
    workspace.setSelectedNode(JUDGE_NODE);
    await nextTick();
    wrapper.findComponent(WireSequenceAssistBar).vm.$emit('apply-upstream-patch', { operatorId: UPSTREAM_NODE.id, parameters: { Confidence: 0.35 }, summary: 'DeepLearning.Confidence = 0.35' });
    await flushPromises();
    expect(patchSpy).toHaveBeenLastCalledWith('op-dl', { Confidence: 0.35 }, DL_DEFS);
    expect(UPSTREAM_NODE.parameters?.[0]?.value).toBe(0.5);
    expect(previewTargets).toEqual(['op-judge']);
    wrapper.unmount();
  });

  it('开启桌面端 NPoint flag 时，#roi-editor 槽对 NPointCalibration 与 RoiEditorPanel 严格互斥', async () => {
    (window as unknown as { __CLEARVISION_STARTUP__?: unknown }).__CLEARVISION_STARTUP__ = {
      featureFlags: { 'Studio:NPointCalibrationWorkbenchEnabled': true },
    };
    const wrapper = await mountWorkspace();
    const workspace = useWorkspaceStore();

    workspace.setSelectedNode(NPOINT_NODE);
    await nextTick();
    expect(wrapper.findComponent(NPointCalibrationWorkbench).exists()).toBe(true);
    expect(wrapper.findComponent(RoiEditorPanel).exists()).toBe(false);
    expect(wrapper.find('[data-testid="npoint-workbench-card"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="roi-editor-card"]').exists()).toBe(false);

    workspace.setSelectedNode(THRESHOLD_NODE);
    await nextTick();
    expect(wrapper.findComponent(NPointCalibrationWorkbench).exists()).toBe(false);
    expect(wrapper.findComponent(RoiEditorPanel).exists()).toBe(true);
    wrapper.unmount();
  });
});
