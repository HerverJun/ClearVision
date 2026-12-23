import { describe, expect, it } from 'vitest';
import { reactive } from 'vue';
import { flushPromises, mount } from '@vue/test-utils';
import AgentMessageCard from '@/components/ai/AgentMessageCard.vue';
import { createAgentV2Turn } from '@/lib/agentV2Format';
import { appendTimelineEvent, resolveTurnPresentation } from '@/lib/agentV2Timeline';
import type { AgentV2ImageArtifact, AgentV2SandboxRun, AgentV2SseEvent } from '@/types/agentV2';

const makeImg = (id: string, runIndex: number, role: 'RenderedOverlay' | 'ActualOutput' = 'RenderedOverlay'): AgentV2ImageArtifact => ({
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
});

const makeRun = (runIndex: number, blobCount: number, img: AgentV2ImageArtifact): AgentV2SandboxRun => ({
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
  images: [img],
});

function emitEvent(turn: ReturnType<typeof createAgentV2Turn>, ev: AgentV2SseEvent, ts = '17:20:01'): void {
  appendTimelineEvent(turn, ev, ts);
  if (ev.kind === 'parameter_changed' && ev.change) turn.parameterChanges.push(ev.change);
  if (ev.kind === 'sandbox_run_completed' && ev.run) {
    turn.runs.push(ev.run);
    for (const img of ev.run.images) {
      turn.images.push({ ...img, sentToModel: false, objectUrl: `blob:mock-${img.imageId}`, loading: false, loadError: false });
    }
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
  it('merges reasoning, intermediate narrative, tool calls, runs with embedded images, param patches, and separates final answer', () => {
    const turn = createAgentV2Turn('assistant', { id: 'a-tl-1' });
    const img1 = makeImg('img_r1', 1);
    const img2 = makeImg('img_r2', 2);
    const midImg = makeImg('img_th1', 1, 'ActualOutput');

    emitEvent(turn, { kind: 'reasoning_delta', message: '先判断孔洞明暗对比，' });
    emitEvent(turn, { kind: 'reasoning_delta', message: '准备构建局部阈值+Blob流程。' });
    emitEvent(turn, { kind: 'text_delta', message: '我先查询算子并搭建初版流程。' });
    emitEvent(turn, { kind: 'tool_call', message: 'set_flow_draft(...)', data: { tool: 'SetFlowDraft', label: '构建视觉流程草稿', detail: '孔洞检测' } });
    emitEvent(turn, { kind: 'flow_draft_updated', message: '草稿已构建 (v1)：3 个算子，2 条连线', data: { draftRevision: 1, operatorCount: 3, connectionCount: 2 } });
    emitEvent(turn, { kind: 'tool_call', message: 'run_flow_on_image(imageId=s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '样本 s1' } });
    emitEvent(turn, { kind: 'sandbox_run_completed', message: '沙盒执行 #1', run: makeRun(1, 0, img1) });
    emitEvent(turn, { kind: 'vision_image_sent', message: '已发送结果图', image: img1 });
    emitEvent(turn, { kind: 'tool_call', message: 'inspect_node_image(th)', data: { tool: 'InspectNodeImage', label: '查看中间节点图像 · th', detail: 'th' } });
    emitEvent(turn, { kind: 'vision_image_sent', message: '已发送中间图', image: midImg });
    emitEvent(turn, { kind: 'text_delta', message: '\n\n' });
    emitEvent(turn, { kind: 'text_delta', message: '第 1 轮 BlobCount=0，调整形态学与最小面积。' });
    emitEvent(turn, { kind: 'tool_call', message: 'patch_node_parameters(blob, {...})', data: { tool: 'PatchNodeParameters', label: '调整节点参数 · blob', detail: 'blob' } });
    emitEvent(turn, { kind: 'parameter_changed', message: '改参', change: { stepIndex: 1, nodeAlias: 'blob', nodeName: 'Blob检测', parameterName: 'MinArea', oldValue: '500', newValue: '120', draftRevision: 1 } });
    emitEvent(turn, { kind: 'tool_call', message: 'run_flow_on_image(imageId=s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '样本 s1' } });
    emitEvent(turn, { kind: 'sandbox_run_completed', message: '沙盒执行 #2', run: makeRun(2, 5, img2) });
    emitEvent(turn, { kind: 'vision_image_sent', message: '已发送结果图', image: img2 });
    emitEvent(turn, { kind: 'text_delta', message: '\n\n' });
    emitEvent(turn, { kind: 'text_delta', message: '【实测结果】第 2 轮共检测到 5 个圆孔。' });
    emitEvent(turn, { kind: 'done', message: '完成', data: { sessionId: 's1', projectId: null, model: 'gpt-5', commitId: null, flow: null, parameterChanges: [], runCount: 2, assistantText: turn.text } });

    const pres = resolveTurnPresentation(turn);
    expect(pres.hasProcess).toBe(true);
    expect(pres.finalAnswerText).toBe('【实测结果】第 2 轮共检测到 5 个圆孔。');
    expect(pres.processItems.map((it) => it.kind)).toEqual([
      'reasoning', 'text', 'tool', 'sandbox_run', 'inspect_image', 'text', 'param_patch', 'sandbox_run',
    ]);
    const run1 = pres.processItems[3];
    const inspect = pres.processItems[4];
    const patch = pres.processItems[6];
    expect(run1?.kind === 'sandbox_run' ? run1.imageIds : []).toEqual(['img_r1']);
    expect(inspect?.kind === 'inspect_image' ? inspect.imageIds : []).toEqual(['img_th1']);
    expect(patch?.kind === 'param_patch' ? patch.changes.length : 0).toBe(1);
    expect(pres.latestKeyImages.map((i) => i.imageId)).toEqual(['img_r2']);
  });

  it('keeps timeline open while streaming, auto-collapses on done (Plan A) with latest image preview & param summary, and unmounts scan bar', async () => {
    const turn = reactive(createAgentV2Turn('assistant', { id: 'a-plan-a', draftRevision: 1 }));
    const img1 = makeImg('img_1', 1);
    const img2 = makeImg('img_2', 2);

    emitEvent(turn, { kind: 'tool_call', message: 'run_flow_on_image(s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '' } });
    emitEvent(turn, { kind: 'sandbox_run_completed', message: '试跑 #1', run: makeRun(1, 0, img1) });
    emitEvent(turn, { kind: 'tool_call', message: 'patch_node_parameters(blob, {})', data: { tool: 'PatchNodeParameters', label: '调整节点参数 · blob', detail: 'blob' } });
    emitEvent(turn, { kind: 'parameter_changed', message: '改参', change: { stepIndex: 1, nodeAlias: 'blob', nodeName: 'Blob', parameterName: 'MinArea', oldValue: '500', newValue: '120', draftRevision: 1 } });
    emitEvent(turn, { kind: 'tool_call', message: 'run_flow_on_image(s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '' } });
    emitEvent(turn, { kind: 'sandbox_run_completed', message: '试跑 #2', run: makeRun(2, 5, img2) });
    emitEvent(turn, { kind: 'vision_image_sent', message: '已看图', image: img2 });
    emitEvent(turn, { kind: 'text_delta', message: '【实测结果】已检测到 5 个目标。' });

    const wrapper = mount(AgentMessageCard, {
      props: { turn, canEditProject: true, canUndo: false, applying: false, undoing: false, streaming: true, hasActiveProject: true },
    });

    // 流式运行态：时间线默认展开、仅单处单色标题柔光激活（无跑马灯条/双环）、不重复显示底部快捷图
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('data-open')).toBe('true');
    expect(wrapper.findAll('.cv-ai-shimmer-text')).toHaveLength(1);
    expect(wrapper.find('.cv-ai-scan-bar').exists()).toBe(false);
    expect(wrapper.find('[data-testid="agent-latest-result-images"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="agent-markdown-body"]').text()).toContain('检测到 5 个目标');

    // 完成态（方案 A）：自动平滑折叠，单色柔光立即卸载（0 驻留动画），显示最新试跑标注预览与参数汇总表
    emitEvent(turn, { kind: 'done', message: '完成', data: { sessionId: 's1', projectId: null, model: 'gpt-5', commitId: null, flow: null, parameterChanges: turn.parameterChanges, runCount: 2, assistantText: turn.text } });
    await wrapper.setProps({ streaming: false });
    await flushPromises();

    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('data-open')).toBe('false');
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('aria-hidden')).toBe('true');
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('inert')).toBeDefined();
    expect(wrapper.findAll('.cv-ai-shimmer-text')).toHaveLength(0);
    expect(wrapper.find('[data-testid="agent-latest-image-img_2"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="agent-param-changes"]').text()).toContain('MinArea');

    // 点击摘要条平滑展开后，恢复交互可聚焦并隐藏底部重复快捷图
    await wrapper.get('[data-testid="agent-timeline-toggle"]').trigger('click');
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('data-open')).toBe('true');
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('aria-hidden')).toBe('false');
    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('inert')).toBeUndefined();
    expect(wrapper.find('[data-testid="agent-latest-result-images"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="agent-image-thumb-img_1"]').exists()).toBe(true);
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
});
