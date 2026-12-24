import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { mount } from '@vue/test-utils';
import { nextTick } from 'vue';
import FlowCanvasHost from '@/components/workspace/FlowCanvasHost.vue';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import { isUpstreamChainAutoPreviewSafe } from '@/lib/previewCostPolicy';
import { buildNodeRuntimeStatuses } from '@/lib/flowNodeVisuals';
import { useWorkspaceStore } from '@/stores/workspace';
import type { ProjectFlowData } from '@/types/studio';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

const CHAIN_FLOW: ProjectFlowData = {
  operators: [
    {
      id: 'op-1', name: '采图', type: 'ImageAcquisition', x: 80, y: 120, isEnabled: true,
      inputPorts: [], outputPorts: [{ id: 'p1-out', name: 'Image', dataType: 'Image' }],
      parameters: [{ name: 'SourceType', value: 'File' }],
    },
    {
      id: 'op-2', name: '阈值分割', type: 'Thresholding', x: 360, y: 120, isEnabled: true,
      inputPorts: [{ id: 'p2-in', name: 'Image', dataType: 'Image', isRequired: true }],
      outputPorts: [{ id: 'p2-out', name: 'Image', dataType: 'Image' }],
      parameters: [{ name: 'Threshold', value: 128 }],
    },
    {
      id: 'op-3', name: 'AI检测', type: 'DeepLearning', x: 640, y: 120, isEnabled: true,
      inputPorts: [{ id: 'p3-in', name: 'Image', dataType: 'Image', isRequired: true }],
      outputPorts: [{ id: 'p3-out', name: 'DetectionList', dataType: 'DetectionList' }],
      parameters: [{ name: 'Confidence', value: 0.5 }],
    },
    {
      id: 'op-4', name: '线序判定', type: 'DetectionSequenceJudge', x: 920, y: 120, isEnabled: true,
      inputPorts: [{ id: 'p4-in', name: 'Detections', dataType: 'DetectionList', isRequired: true }],
      outputPorts: [{ id: 'p4-out', name: 'IsOk', dataType: 'Boolean' }],
      parameters: [],
    },
  ],
  connections: [
    { id: 'c1', sourceOperatorId: 'op-1', sourcePortId: 'p1-out', targetOperatorId: 'op-2', targetPortId: 'p2-in' },
    { id: 'c2', sourceOperatorId: 'op-2', sourcePortId: 'p2-out', targetOperatorId: 'op-3', targetPortId: 'p3-in' },
    { id: 'c3', sourceOperatorId: 'op-3', sourcePortId: 'p3-out', targetOperatorId: 'op-4', targetPortId: 'p4-in' },
  ],
};

describe('Node preview selection sync & multi-node continuity', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'test-token');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('syncs selection on mousedown (even when click is swallowed by drag) and selects node before emitting run-node on card ▶ click', async () => {
    const wrapper = mount(FlowCanvasHost, {
      attachTo: document.body,
      props: { flow: CHAIN_FLOW, operatorMap: new Map() },
    });
    await nextTick();
    await nextTick();

    // 1. 先选中上游节点 op-1
    (wrapper.vm as unknown as { selectNode: (id: string) => boolean }).selectNode('op-1');
    await nextTick();

    // 2. 模拟单击下游 op-2 卡片时产生 2px 微动（mousedown -> mousemove -> mouseup），
    //    真实触发 d3-drag 吞噬原生 click，验证仍能一步准确同步选态到 op-2
    const makeMouseEvent = (type: string, clientX: number, clientY: number) => {
      const evt = new MouseEvent(type, { button: 0, clientX, clientY, bubbles: true, cancelable: true });
      Object.defineProperty(evt, 'view', { value: window });
      return evt;
    };
    const node2El = wrapper.get('[data-testid="flow-node-op-2"]').element as HTMLElement;
    node2El.dispatchEvent(makeMouseEvent('mousedown', 400, 160));
    window.dispatchEvent(makeMouseEvent('mousemove', 402, 160));
    window.dispatchEvent(makeMouseEvent('mouseup', 402, 160));
    await new Promise((r) => setTimeout(r, 0));
    await nextTick();

    const selections = wrapper.emitted('selection-change') ?? [];
    expect((selections.at(-1)?.[0] as { id?: string } | null)?.id).toBe('op-2');

    // 3. 切回 op-1 后，直接点击未选中下游 op-2 的卡片上方预览按钮 ▶
    (wrapper.vm as unknown as { selectNode: (id: string) => boolean }).selectNode('op-1');
    await nextTick();

    await wrapper.get('[data-testid="node-action-run-op-2"]').trigger('click');
    await nextTick();

    const afterRunSelections = wrapper.emitted('selection-change') ?? [];
    expect((afterRunSelections.at(-1)?.[0] as { id?: string } | null)?.id).toBe('op-2');
    expect(wrapper.emitted('run-node')?.at(-1)).toEqual(['op-2']);

    wrapper.unmount();
  });

  it('blocks auto-follow when any enabled upstream operator is high-cost or camera, while allowing pure light chains', () => {
    expect(isUpstreamChainAutoPreviewSafe('op-2', CHAIN_FLOW, new Map())).toBe(true);
    // op-4 自身是轻量节点，但上游 op-3 是 DeepLearning，整链必须拦截自动预览
    expect(isUpstreamChainAutoPreviewSafe('op-4', CHAIN_FLOW, new Map())).toBe(false);

    const cameraFlow: ProjectFlowData = {
      ...CHAIN_FLOW,
      operators: CHAIN_FLOW.operators.map((op) =>
        op.id === 'op-1' ? { ...op, parameters: [{ name: 'SourceType', value: 'Camera' }] } : op
      ),
    };
    expect(isUpstreamChainAutoPreviewSafe('op-2', cameraFlow, new Map())).toBe(false);
  });

  it('auto-follows light downstream node after first preview, restores cached node with 0 requests, preserves canvas statuses, and deduplicates card ▶ preview', async () => {
    const requestedNodes: string[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url.endsWith('/projects/proj-cont')) {
          return jsonResponse({ id: 'proj-cont', name: 'Cont', persistenceRevision: 1, flow: CHAIN_FLOW });
        }
        if (url.endsWith('/flows/preview-node')) {
          const body = JSON.parse(String(init?.body)) as { targetNodeId: string };
          requestedNodes.push(body.targetNodeId);
          return jsonResponse({
            success: true,
            projectId: 'proj-cont',
            targetNodeId: body.targetNodeId,
            executionTimeMs: body.targetNodeId === 'op-1' ? 11 : 24,
            outputImageBase64: `IMG_${body.targetNodeId}`,
            executedOperators:
              body.targetNodeId === 'op-1'
                ? [{ operatorId: 'op-1', operatorName: '采图', executionOrder: 0, executionTimeMs: 11, isSuccess: true }]
                : [
                    { operatorId: 'op-1', operatorName: '采图', executionOrder: 0, executionTimeMs: 0, isSuccess: true },
                    { operatorId: 'op-2', operatorName: '阈值分割', executionOrder: 1, executionTimeMs: 24, isSuccess: true },
                  ],
          });
        }
        return jsonResponse({}, 404);
      })
    );

    const store = useWorkspaceStore();
    await store.openProject('proj-cont');
    store.setFlowSnapshotProvider(() => CHAIN_FLOW);

    // 1. 首次选中上游 op-1 并手动预览成功
    store.setSelectedNode({ id: 'op-1', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'File' }] });
    await Promise.resolve();
    expect(requestedNodes).toEqual([]); // 本轮尚未预览过，不自动发请求

    await store.previewNode('op-1');
    expect(requestedNodes).toEqual(['op-1']);
    expect(store.previewResult?.outputImageBase64).toBe('IMG_op-1');

    // 2. 单击切到下游轻量 op-2 -> 自动无缝衔接预览
    store.setSelectedNode({ id: 'op-2', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 128 }] });
    await vi.waitFor(() => expect(store.previewResult?.targetNodeId).toBe('op-2'));
    expect(requestedNodes).toEqual(['op-1', 'op-2']);
    expect(store.previewResult?.outputImageBase64).toBe('IMG_op-2');

    // 3. 切回已预览过的 op-1 -> 0 网络请求，秒级恢复缓存结果，且画布仍保留 op-2 运行态徽章
    store.setSelectedNode({ id: 'op-1', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'File' }] });
    await Promise.resolve();
    expect(requestedNodes).toEqual(['op-1', 'op-2']);
    expect(store.previewResult?.outputImageBase64).toBe('IMG_op-1');
    expect(store.previewStale).toBe(false);
    const statuses = buildNodeRuntimeStatuses({
      previewResult: store.previewResult,
      previewLoading: store.previewLoading,
      previewError: store.previewError,
      selectedNodeId: store.selectedNode?.id ?? null,
      previewTargetNodeId: store.previewTargetNodeId,
      persistedStatuses: store.nodeExecutionStatuses,
    });
    expect(statuses.get('op-1')?.state).toBe('success');
    expect(statuses.get('op-2')?.state).toBe('success');

    // 4. 切到上游含 DeepLearning 的 op-4 -> 自动跟跑被拦截，不发请求
    store.setSelectedNode({ id: 'op-4', type: 'DetectionSequenceJudge', parameters: [] });
    await Promise.resolve();
    expect(requestedNodes).toEqual(['op-1', 'op-2']);
    expect(store.previewResult).toBeNull();

    // 5. 修改流程后切回 op-2 -> 先恢复旧图并标 stale，且同栈紧接显式预览只发 1 次请求
    store.markDirty();
    store.setSelectedNode({ id: 'op-2', type: 'Thresholding', parameters: [{ name: 'Threshold', value: 128 }] });
    expect(store.previewResult?.outputImageBase64).toBe('IMG_op-2');
    expect(store.previewStale).toBe(true);
    await store.previewNode('op-2');
    expect(requestedNodes).toEqual(['op-1', 'op-2', 'op-2']);
    expect(store.previewStale).toBe(false);
  });

  it('emits select-operator when clicking an operator chip in the preview execution chain', async () => {
    const panel = mount(NodePreviewPanel, {
      props: {
        node: { id: 'op-2', type: 'Thresholding', title: '阈值分割' },
        loading: false, pendingDebounce: false, stale: false, autoPreviewEnabled: true,
        costPolicy: { level: 'light', autoPreviewAllowed: true, reason: null, timeoutMs: 15000 },
        result: {
          success: true, projectId: 'p', targetNodeId: 'op-2', executionTimeMs: 24,
          executedOperators: [
            { operatorId: 'op-1', operatorName: '采图', executionOrder: 0, executionTimeMs: 11, isSuccess: true },
            { operatorId: 'op-2', operatorName: '阈值分割', executionOrder: 1, executionTimeMs: 24, isSuccess: true },
          ],
        },
        error: null, previewWarning: null, imageSourceKind: 'summary-only', lastUpdatedAt: '12:00:00',
      },
    });

    await panel.get('[data-testid="preview-chain-op-op-1"]').trigger('click');
    expect(panel.emitted('select-operator')).toEqual([['op-1']]);
    panel.unmount();
  });
});
