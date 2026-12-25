import { afterEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { reactive } from 'vue';
import { flushPromises, mount } from '@vue/test-utils';
import AgentMessageCard from '@/components/ai/AgentMessageCard.vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { createAgentV2Turn } from '@/lib/agentV2Format';
import { appendTimelineEvent, resolveTurnPresentation } from '@/lib/agentV2Timeline';
import { useAiAgentStore } from '@/stores/aiAgent';
import type { AgentV2ImageArtifact, AgentV2SandboxRun, AgentV2SseEvent } from '@/types/agentV2';

const makeImg = (
  id: string,
  runIndex: number,
  role: 'RenderedOverlay' | 'ActualOutput' | 'Input' = 'RenderedOverlay',
  overrides: Partial<AgentV2ImageArtifact> = {}
): AgentV2ImageArtifact => ({
  imageId: id,
  runIndex,
  nodeAlias: 'blob',
  nodeName: `Blob检测_${runIndex}`,
  operatorType: 'BlobAnalysis',
  role,
  sourceKey: 'Overlay',
  width: 640,
  height: 480,
  note: `第${runIndex}轮标注`,
  imageUrl: `/api/ai-v2/sessions/s1/images/${id}`,
  ...overrides,
});

const makeRun = (runIndex: number, blobCount: number, images: AgentV2ImageArtifact[]): AgentV2SandboxRun => ({
  runIndex,
  isSuccess: true,
  executionTimeMs: 32 + runIndex * 5,
  errorMessage: null,
  skippedSideEffectNodes: [],
  nodes: [{
    nodeAlias: 'blob',
    nodeName: 'Blob检测',
    operatorType: 'BlobAnalysis',
    isSuccess: true,
    executionTimeMs: 18,
    errorMessage: null,
    outputs: { BlobCount: blobCount },
  }],
  images,
});

function emitEvent(turn: ReturnType<typeof createAgentV2Turn>, ev: AgentV2SseEvent, ts = '17:20:01'): void {
  appendTimelineEvent(turn, ev, ts);
  if (ev.kind === 'parameter_changed' && ev.change) turn.parameterChanges.push(ev.change);
  if (ev.kind === 'sandbox_run_completed' && ev.run) {
    turn.runs.push(ev.run);
  }
  if (ev.kind === 'vision_image_sent' && ev.image) {
    const target = turn.images.find((i) => i.imageId === ev.image!.imageId);
    if (target) target.sentToModel = true;
    else turn.images.push({ ...ev.image, sentToModel: true, objectUrl: `blob:mock-${ev.image.imageId}`, loading: false, loadError: false });
  }
  if (ev.kind === 'text_delta') turn.text += ev.message;
  if (ev.kind === 'done') {
    turn.status = 'done';
    turn.completionStatus = 'completed';
    turn.modelName = ev.data?.model ?? 'gpt-5';
  }
}

describe('Agent V2 embedded timeline, Plan A auto-collapse & ClearVision precision motion', () => {
  it('only displays AI-reviewed key/process images without raw inputs or unread intermediates, and pairs queued inspections accurately', () => {
    const turn = createAgentV2Turn('assistant', { id: 'a-tl-1' });
    const rawAcq1 = makeImg('img_acq1', 1, 'Input', { nodeAlias: 'acq', nodeName: '图像采集', operatorType: 'ImageAcquisition', sourceKey: 'Image' });
    const unreadBlur1 = makeImg('img_blur1', 1, 'ActualOutput', { nodeAlias: 'blur', nodeName: '高斯滤波', operatorType: 'Filtering', sourceKey: 'Image' });
    const midTh1 = makeImg('img_th1', 1, 'ActualOutput', { nodeAlias: 'th', nodeName: '二值化', operatorType: 'Thresholding', sourceKey: 'Image' });
    const img1 = makeImg('img_r1', 1);
    const midMorph2 = makeImg('img_morph2', 2, 'ActualOutput', { nodeAlias: 'morph', nodeName: '形态学', operatorType: 'MorphologicalOperation', sourceKey: 'Image' });
    const img2 = makeImg('img_r2', 2);

    emitEvent(turn, { kind: 'reasoning_delta', message: '先判断孔洞明暗对比，' });
    emitEvent(turn, { kind: 'reasoning_delta', message: '准备构建局部阈值+Blob流程。' });
    emitEvent(turn, { kind: 'text_delta', message: '我先查询算子并搭建初版流程。' });
    emitEvent(turn, { kind: 'tool_call', message: 'set_flow_draft(...)', data: { tool: 'SetFlowDraft', label: '构建视觉流程草稿', detail: '孔洞检测' } });
    emitEvent(turn, { kind: 'flow_draft_updated', message: '草稿已构建 (v1)：3 个算子，2 条连线', data: { draftRevision: 1, operatorCount: 3, connectionCount: 2 } });
    emitEvent(turn, { kind: 'tool_call', message: 'run_flow_on_image(imageId=s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '样本 s1' } });
    emitEvent(turn, { kind: 'sandbox_run_completed', message: '沙盒执行 #1', run: makeRun(1, 0, [rawAcq1, unreadBlur1, midTh1, img1]) });
    emitEvent(turn, { kind: 'vision_image_sent', message: '已发送结果图', image: img1 });
    emitEvent(turn, { kind: 'tool_call', message: 'inspect_node_image(th)', data: { tool: 'InspectNodeImage', label: '查看中间节点图像 · th', detail: 'th' } });
    emitEvent(turn, { kind: 'vision_image_sent', message: '已发送中间图', image: midTh1 });
    emitEvent(turn, { kind: 'text_delta', message: '\n\n' });
    emitEvent(turn, { kind: 'text_delta', message: '第 1 轮 BlobCount=0，调整形态学与最小面积。' });
    emitEvent(turn, { kind: 'tool_call', message: 'patch_node_parameters(blob, {...})', data: { tool: 'PatchNodeParameters', label: '调整节点参数 · blob', detail: 'blob' } });
    emitEvent(turn, { kind: 'parameter_changed', message: '改参', change: { stepIndex: 1, nodeAlias: 'blob', nodeName: 'Blob检测', parameterName: 'MinArea', oldValue: '500', newValue: '120', draftRevision: 1 } });
    // 同轮连续调用 RunFlowOnImage + InspectNodeImage，随后依次出队两张 vision_image_sent
    emitEvent(turn, { kind: 'tool_call', message: 'run_flow_on_image(imageId=s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '样本 s1' } });
    emitEvent(turn, { kind: 'sandbox_run_completed', message: '沙盒执行 #2', run: makeRun(2, 5, [midMorph2, img2]) });
    emitEvent(turn, { kind: 'tool_call', message: 'inspect_node_image(morph)', data: { tool: 'InspectNodeImage', label: '查看中间节点图像 · morph', detail: 'morph' } });
    emitEvent(turn, { kind: 'vision_image_sent', message: '已发送结果图', image: img2 });
    emitEvent(turn, { kind: 'vision_image_sent', message: '已发送形态学图', image: midMorph2 });
    emitEvent(turn, { kind: 'text_delta', message: '\n\n' });
    emitEvent(turn, { kind: 'text_delta', message: '【实测结果】第 2 轮共检测到 5 个圆孔。' });
    emitEvent(turn, { kind: 'done', message: '完成', data: { sessionId: 's1', projectId: null, model: 'gpt-5', commitId: null, flow: null, parameterChanges: [], runCount: 2, assistantText: turn.text } });

    const pres = resolveTurnPresentation(turn);
    expect(pres.hasProcess).toBe(true);
    expect(pres.finalAnswerText).toBe('【实测结果】第 2 轮共检测到 5 个圆孔。');
    expect(pres.processItems.map((it) => it.kind)).toEqual([
      'reasoning', 'text', 'tool', 'sandbox_run', 'inspect_image', 'text', 'param_patch', 'sandbox_run', 'inspect_image',
    ]);
    const run1 = pres.processItems[3];
    const inspect1 = pres.processItems[4];
    const patch = pres.processItems[6];
    const run2 = pres.processItems[7];
    const inspect2 = pres.processItems[8];
    expect(run1?.kind === 'sandbox_run' ? run1.imageIds : []).toEqual(['img_r1']);
    expect(inspect1?.kind === 'inspect_image' ? inspect1.imageIds : []).toEqual(['img_th1']);
    expect(run2?.kind === 'sandbox_run' ? run2.imageIds : []).toEqual(['img_r2']);
    expect(inspect2?.kind === 'inspect_image' ? inspect2.imageIds : []).toEqual(['img_morph2']);
    expect(patch?.kind === 'param_patch' ? patch.changes.length : 0).toBe(1);
    expect(turn.images.map((i) => i.imageId)).toEqual(['img_r1', 'img_th1', 'img_r2', 'img_morph2']);
    expect(pres.latestKeyImages.map((i) => i.imageId)).toEqual(['img_r2', 'img_morph2']);

    // 回归：Run #1 -> InspectNodeImage(blob) -> Patch -> Run #2（中间无文本/思考）时，Run #2 结果图不得被旧 inspect_image 吞掉
    const continuous = createAgentV2Turn('assistant', { id: 'a-tl-cont' });
    const cImg1 = makeImg('c_r1', 1);
    const cInspect1 = makeImg('c_insp1', 1, 'ActualOutput', { nodeAlias: 'blob', nodeName: 'Blob检测_1' });
    const cImg2 = makeImg('c_r2', 2);
    emitEvent(continuous, { kind: 'tool_call', message: 'run_flow_on_image(s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '' } });
    emitEvent(continuous, { kind: 'sandbox_run_completed', message: '试跑 #1', run: makeRun(1, 1, [cImg1]) });
    emitEvent(continuous, { kind: 'vision_image_sent', message: '已看图', image: cImg1 });
    emitEvent(continuous, { kind: 'tool_call', message: 'inspect_node_image(blob)', data: { tool: 'InspectNodeImage', label: '查看中间节点图像 · blob', detail: 'blob' } });
    emitEvent(continuous, { kind: 'vision_image_sent', message: '已查图', image: cInspect1 });
    emitEvent(continuous, { kind: 'tool_call', message: 'patch_node_parameters(blob, {})', data: { tool: 'PatchNodeParameters', label: '调整节点参数 · blob', detail: 'blob' } });
    emitEvent(continuous, { kind: 'parameter_changed', message: '改参', change: { stepIndex: 1, nodeAlias: 'blob', nodeName: 'Blob', parameterName: 'MinArea', oldValue: '500', newValue: '200', draftRevision: 1 } });
    emitEvent(continuous, { kind: 'tool_call', message: 'run_flow_on_image(s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '' } });
    emitEvent(continuous, { kind: 'sandbox_run_completed', message: '试跑 #2', run: makeRun(2, 4, [cImg2]) });
    emitEvent(continuous, { kind: 'vision_image_sent', message: '已看图', image: cImg2 });
    const cPres = resolveTurnPresentation(continuous);
    expect(cPres.processItems.map((it) => it.kind)).toEqual(['sandbox_run', 'inspect_image', 'param_patch', 'sandbox_run']);
    expect(cPres.processItems[1]?.kind === 'inspect_image' ? cPres.processItems[1].imageIds : []).toEqual(['c_insp1']);
    expect(cPres.processItems[3]?.kind === 'sandbox_run' ? cPres.processItems[3].imageIds : []).toEqual(['c_r2']);
  });

  it('keeps timeline open while streaming, auto-collapses on done (Plan A) with reviewed key image only, and unmounts scan bar', async () => {
    const turn = reactive(createAgentV2Turn('assistant', { id: 'a-plan-a', draftRevision: 1 }));
    const rawAcq = makeImg('img_acq', 2, 'ActualOutput', { nodeAlias: 'acq', nodeName: '图像采集', operatorType: 'ImageAcquisition', sourceKey: 'Image' });
    const img1 = makeImg('img_1', 1);
    const img2 = makeImg('img_2', 2);

    emitEvent(turn, { kind: 'tool_call', message: 'run_flow_on_image(s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '' } });
    emitEvent(turn, { kind: 'sandbox_run_completed', message: '试跑 #1', run: makeRun(1, 0, [img1]) });
    emitEvent(turn, { kind: 'vision_image_sent', message: '已看图', image: img1 });
    emitEvent(turn, { kind: 'tool_call', message: 'patch_node_parameters(blob, {})', data: { tool: 'PatchNodeParameters', label: '调整节点参数 · blob', detail: 'blob' } });
    emitEvent(turn, { kind: 'parameter_changed', message: '改参', change: { stepIndex: 1, nodeAlias: 'blob', nodeName: 'Blob', parameterName: 'MinArea', oldValue: '500', newValue: '120', draftRevision: 1 } });
    emitEvent(turn, { kind: 'tool_call', message: 'run_flow_on_image(s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '' } });
    emitEvent(turn, { kind: 'sandbox_run_completed', message: '试跑 #2', run: makeRun(2, 5, [rawAcq, img2]) });
    emitEvent(turn, { kind: 'vision_image_sent', message: '已看图', image: img2 });
    emitEvent(turn, { kind: 'text_delta', message: '【实测结果】已检测到 5 个目标。' });

    const wrapper = mount(AgentMessageCard, {
      props: { turn, canEditProject: true, canUndo: false, applying: false, undoing: false, streaming: true, hasActiveProject: true },
    });

    // 流式运行态：时间线默认展开、仅单处单色标题柔光激活（无跑马灯条/双环）、不重复显示底部快捷图，不渲染未审阅原图
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('data-open')).toBe('true');
    expect(wrapper.findAll('.cv-ai-shimmer-text')).toHaveLength(1);
    expect(wrapper.find('.cv-ai-scan-bar').exists()).toBe(false);
    expect(wrapper.find('[data-testid="agent-latest-result-images"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="agent-image-thumb-img_acq"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="agent-markdown-body"]').text()).toContain('检测到 5 个目标');

    // 完成态（方案 A）：自动平滑折叠，单色柔光立即卸载（0 驻留动画），仅显示最新试跑审阅图与参数汇总表
    emitEvent(turn, { kind: 'done', message: '完成', data: { sessionId: 's1', projectId: null, model: 'gpt-5', commitId: null, flow: null, parameterChanges: turn.parameterChanges, runCount: 2, assistantText: turn.text } });
    await wrapper.setProps({ streaming: false });
    await flushPromises();

    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('data-open')).toBe('false');
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('aria-hidden')).toBe('true');
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('inert')).toBeDefined();
    expect(wrapper.findAll('.cv-ai-shimmer-text')).toHaveLength(0);
    expect(wrapper.find('[data-testid="agent-latest-image-img_2"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="agent-latest-image-img_acq"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="agent-param-changes"]').text()).toContain('MinArea');

    // 点击摘要条平滑展开后，恢复交互可聚焦并隐藏底部重复快捷图
    await wrapper.get('[data-testid="agent-timeline-toggle"]').trigger('click');
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('data-open')).toBe('true');
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('aria-hidden')).toBe('false');
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('inert')).toBeUndefined();
    expect(wrapper.find('[data-testid="agent-latest-result-images"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="agent-image-thumb-img_1"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="agent-image-thumb-img_acq"]').exists()).toBe(false);
    wrapper.unmount();
  });

  it('omits timeline container for pure text replies without tools or reasoning', () => {
    const turn = createAgentV2Turn('assistant', { id: 'a-pure' });
    emitEvent(turn, { kind: 'text_delta', message: '直接回答你的问题。' });
    emitEvent(turn, { kind: 'done', message: '完成', data: { sessionId: 's1', projectId: null, model: 'gpt-5', commitId: null, flow: null, parameterChanges: [], runCount: 0, assistantText: '直接回答你的问题。' } });

    const wrapper = mount(AgentMessageCard, {
      props: { turn, canEditProject: true, canUndo: false, applying: false, undoing: false, streaming: false, hasActiveProject: false },
    });
    expect(wrapper.find('[data-testid="agent-steps-trace"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="agent-markdown-body"]').text()).toBe('直接回答你的问题。');
    wrapper.unmount();
  });

  it('fetches and stores only vision_image_sent images in aiAgent store instead of all sandbox_run_completed outputs', async () => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-img');
    syncApiSessionBinding('tok-img');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    const origCreateUrl = URL.createObjectURL;
    URL.createObjectURL = vi.fn(() => 'blob:reviewed');
    const fetchedImages: string[] = [];
    const unreadImg = makeImg('img_unread', 1, 'ActualOutput', { nodeAlias: 'blur', nodeName: '滤波', operatorType: 'Filtering' });
    const reviewedImg = makeImg('img_reviewed', 1, 'RenderedOverlay');
    const enc = new TextEncoder();
    const events = [
      { event: 'tool_call', data: { kind: 'tool_call', message: 'run_flow_on_image(s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '' } } },
      { event: 'sandbox_run_completed', data: { kind: 'sandbox_run_completed', message: '试跑 #1', run: makeRun(1, 3, [unreadImg, reviewedImg]) } },
      { event: 'vision_image_sent', data: { kind: 'vision_image_sent', message: '已审阅', image: reviewedImg } },
      { event: 'done', data: { kind: 'done', message: '完成', data: { sessionId: 's1', projectId: null, model: 'gpt-5', commitId: null, flow: null, parameterChanges: [], runCount: 1, assistantText: '完成' } } },
    ];
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/images/')) {
        fetchedImages.push(url);
        return Promise.resolve(new Response(new Blob(['png'], { type: 'image/png' }), { status: 200 }));
      }
      if (url.endsWith('/chat/stream')) {
        return Promise.resolve(new Response(new ReadableStream<Uint8Array>({
          start(c) {
            for (const e of events) c.enqueue(enc.encode(`event: ${e.event}\ndata: ${JSON.stringify(e.data)}\n\n`));
            c.close();
          },
        }), { status: 200, headers: { 'Content-Type': 'text/event-stream' } }));
      }
      return Promise.resolve(new Response('{}', { status: 404 }));
    }));
    try {
      const store = useAiAgentStore();
      store.sessionId = 's1';
      store.models = [{ id: 'm1', name: 'M1', model: 'gpt-5', protocol: 'openai_compatible', wireApi: 'chat_completions', isActive: true, supportedByV2: true }];
      store.selectedModelId = 'm1';
      const turn = await store.sendMessage('测试只加载审阅图');
      await flushPromises();
      expect(turn?.images.map((i) => i.imageId)).toEqual(['img_reviewed']);
      expect(fetchedImages).toEqual(['http://localhost:5000/api/ai-v2/sessions/s1/images/img_reviewed']);
    } finally {
      URL.createObjectURL = origCreateUrl;
      vi.restoreAllMocks();
    }
  });
});

afterEach(() => {
  vi.restoreAllMocks();
});
