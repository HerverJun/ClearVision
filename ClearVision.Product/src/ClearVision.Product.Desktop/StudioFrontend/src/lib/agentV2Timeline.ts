import type {
  AgentV2CommunicationSimulationRecord,
  AgentV2ImageArtifact,
  AgentV2SseEvent,
  AgentV2TimelineItem,
  AgentV2Turn,
  AgentV2TurnImage,
} from '@/types/agentV2';

let timelineSeq = 0;
const nextTimelineId = (prefix: string): string => `${prefix}_${++timelineSeq}`;

interface ParsedToolMeta {
  toolName: string;
  title: string;
  detail: string;
}

const TOOL_LABEL_MAP: Record<string, string> = {
  GetCurrentFlow: '读取当前画布流程',
  SearchOperators: '检索可用视觉算子',
  GetOperatorSpec: '查询算子端口与参数规格',
  SetFlowDraft: '构建视觉流程草稿',
  PatchNodeParameters: '调整节点参数',
  RunFlowOnImage: '沙盒试跑当前流程',
  InspectNodeImage: '查看中间节点图像',
};

function parseToolMeta(event: Extract<AgentV2SseEvent, { kind: 'tool_call' }>): ParsedToolMeta {
  const data = (event.data && typeof event.data === 'object' ? event.data : null) as
    | { tool?: unknown; label?: unknown; detail?: unknown }
    | null;
  const rawMessage = String(event.message ?? '').trim();

  if (data && typeof data.tool === 'string' && data.tool.trim()) {
    const toolName = data.tool.trim();
    const title = typeof data.label === 'string' && data.label.trim()
      ? data.label.trim()
      : (TOOL_LABEL_MAP[toolName] ?? toolName);
    const detail = typeof data.detail === 'string' ? data.detail.trim() : '';
    return { toolName, title, detail };
  }

  // 兼容旧格式或测试中仅带 message 的 tool_call 字符串
  const match = rawMessage.match(/^([a-zA-Z0-9_]+)\((.*)\)$/);
  const fnRaw = (match?.[1] ?? '').toLowerCase();
  const args = (match?.[2] ?? '').trim();
  const normalizedMap: Record<string, string> = {
    get_current_flow: 'GetCurrentFlow',
    getcurrentflow: 'GetCurrentFlow',
    search_operators: 'SearchOperators',
    searchoperators: 'SearchOperators',
    get_operator_spec: 'GetOperatorSpec',
    getoperatorspec: 'GetOperatorSpec',
    set_flow_draft: 'SetFlowDraft',
    setflowdraft: 'SetFlowDraft',
    patch_node_parameters: 'PatchNodeParameters',
    patchnodeparameters: 'PatchNodeParameters',
    run_flow_on_image: 'RunFlowOnImage',
    runflowonimage: 'RunFlowOnImage',
    inspect_node_image: 'InspectNodeImage',
    inspectnodeimage: 'InspectNodeImage',
  };
  const toolName = normalizedMap[fnRaw] ?? (match?.[1] || 'ToolCall');
  const title = TOOL_LABEL_MAP[toolName] ?? (rawMessage || '调用视觉工具');
  const detail = args === '...' ? '' : args;
  return { toolName, title, detail };
}

function settleRunningItems(items: AgentV2TimelineItem[], nextStatus: 'done' | 'error' = 'done'): void {
  for (const item of items) {
    if ('status' in item && item.status === 'running') {
      item.status = nextStatus;
    }
  }
}

export function formatCommunicationSimSummary(sims?: AgentV2CommunicationSimulationRecord[]): string {
  if (!Array.isArray(sims) || sims.length === 0) return '';
  const hasVirtual = sims.some((s) => s.mode === 'VirtualLive');
  const hasNonVirtual = sims.some((s) => s.mode !== 'VirtualLive');
  const label = hasVirtual && !hasNonVirtual ? '虚拟设备联调' : hasVirtual ? '通讯预演/联调' : '通讯预演';
  return `含 ${sims.length} 条${label}`;
}

function pushUniqueId(ids: string[], id: string): void {
  if (id && !ids.includes(id)) {
    ids.push(id);
  }
}

function isRawInputImage(img: Pick<AgentV2ImageArtifact, 'role' | 'operatorType' | 'sourceKey'>): boolean {
  const role = String(img.role ?? '').trim().toLowerCase();
  const opType = String(img.operatorType ?? '').trim().toLowerCase();
  const sourceKey = String(img.sourceKey ?? '').trim().toLowerCase();
  return role === 'input' || opType === 'imageacquisition' || sourceKey === 'originalimage';
}

function matchesInspectTarget(
  item: Extract<AgentV2TimelineItem, { kind: 'inspect_image' }>,
  img: AgentV2ImageArtifact
): boolean {
  const needles = [img.nodeAlias, img.nodeName]
    .map((s) => String(s ?? '').trim().toLowerCase())
    .filter(Boolean);
  if (needles.length === 0) return false;
  const haystack = `${item.detail} ${item.title}`.toLowerCase();
  return needles.some((needle) => haystack.includes(needle));
}

function findLastMatching<T extends AgentV2TimelineItem>(
  items: AgentV2TimelineItem[],
  predicate: (item: AgentV2TimelineItem) => item is T,
  stopAt?: (item: AgentV2TimelineItem) => boolean
): T | null {
  for (let i = items.length - 1; i >= 0; i -= 1) {
    const cur = items[i]!;
    if (predicate(cur)) return cur;
    if (stopAt?.(cur)) return null;
  }
  return null;
}

/**
 * 将流式 SSE 事件按真实因果时序聚合进 turn.timeline：
 * - 连续的 reasoning_delta / text_delta 自动合并为段落；
 * - tool_call 与其结果事件（flow_draft_updated / parameter_changed / sandbox_run_completed / vision_image_sent）精准合并为同一步骤节点。
 */
export function appendTimelineEvent(turn: AgentV2Turn, event: AgentV2SseEvent, ts: string): void {
  if (!Array.isArray(turn.timeline)) {
    turn.timeline = [];
  }
  const items = turn.timeline;

  switch (event.kind) {
    case 'reasoning_delta': {
      if (!event.message) return;
      settleRunningItems(items);
      const last = items[items.length - 1];
      if (last?.kind === 'reasoning') {
        last.text += event.message;
        last.ts = ts;
      } else {
        items.push({ id: nextTimelineId('reason'), kind: 'reasoning', text: event.message, ts });
      }
      return;
    }

    case 'text_delta': {
      if (!event.message) return;
      const last = items[items.length - 1];
      if (last?.kind === 'text') {
        last.text += event.message;
        last.ts = ts;
        return;
      }
      // 工具结束后后端为拼接旧 textBuilder 可能先发纯换行分隔符；在新块起点跳过前导空行
      const leadingTrimmed = event.message.replace(/^\s*\n+/, '');
      if (!leadingTrimmed) return;
      settleRunningItems(items);
      items.push({ id: nextTimelineId('text'), kind: 'text', text: leadingTrimmed, ts });
      return;
    }

    case 'canvas_synced':
    case 'user_image_attached': {
      if (!event.message) return;
      items.push({
        id: nextTimelineId('ctx'),
        kind: 'notice',
        tone: 'info',
        title: event.kind === 'user_image_attached' ? '已载入样本原图' : '已同步工程上下文',
        detail: event.message,
        ts,
      });
      return;
    }

    case 'tool_call': {
      settleRunningItems(items);
      const meta = parseToolMeta(event);
      if (meta.toolName === 'RunFlowOnImage') {
        items.push({
          id: nextTimelineId('run'),
          kind: 'sandbox_run',
          title: meta.title,
          detail: meta.detail,
          imageIds: [],
          status: 'running',
          ts,
        });
      } else if (meta.toolName === 'PatchNodeParameters') {
        items.push({
          id: nextTimelineId('patch'),
          kind: 'param_patch',
          title: meta.title,
          detail: meta.detail,
          changes: [],
          status: 'running',
          ts,
        });
      } else if (meta.toolName === 'InspectNodeImage') {
        items.push({
          id: nextTimelineId('inspect'),
          kind: 'inspect_image',
          title: meta.title,
          detail: meta.detail,
          imageIds: [],
          status: 'running',
          ts,
        });
      } else {
        items.push({
          id: nextTimelineId('tool'),
          kind: 'tool',
          toolName: meta.toolName,
          title: meta.title,
          detail: meta.detail,
          status: 'running',
          ts,
        });
      }
      return;
    }

    case 'flow_draft_updated': {
      const payload = (event.data && typeof event.data === 'object' ? event.data : null) as
        | { draftRevision?: unknown; operatorCount?: unknown; connectionCount?: unknown }
        | null;
      const draftRevision = typeof payload?.draftRevision === 'number' ? payload.draftRevision : undefined;
      const operatorCount = typeof payload?.operatorCount === 'number' ? payload.operatorCount : undefined;
      const connectionCount = typeof payload?.connectionCount === 'number' ? payload.connectionCount : undefined;

      const target = findLastMatching(
        items,
        (it): it is Extract<AgentV2TimelineItem, { kind: 'tool' }> =>
          it.kind === 'tool' && it.toolName === 'SetFlowDraft' && it.status === 'running',
        (it) => it.kind === 'sandbox_run' || it.kind === 'text'
      );
      if (target) {
        target.status = 'done';
        target.detail = event.message || target.detail;
        target.draftRevision = draftRevision;
        target.operatorCount = operatorCount;
        target.connectionCount = connectionCount;
        target.ts = ts;
      } else {
        settleRunningItems(items);
        items.push({
          id: nextTimelineId('draft'),
          kind: 'tool',
          toolName: 'SetFlowDraft',
          title: '构建视觉流程草稿',
          detail: event.message || '流程草稿已更新',
          status: 'done',
          draftRevision,
          operatorCount,
          connectionCount,
          ts,
        });
      }
      return;
    }

    case 'parameter_changed': {
      if (!event.change) return;
      const target = findLastMatching(
        items,
        (it): it is Extract<AgentV2TimelineItem, { kind: 'param_patch' }> => it.kind === 'param_patch',
        (it) => it.kind === 'sandbox_run' || it.kind === 'text' || it.kind === 'reasoning'
      );
      if (target) {
        target.changes.push(event.change);
        target.status = 'done';
        target.ts = ts;
      } else {
        settleRunningItems(items);
        items.push({
          id: nextTimelineId('patch'),
          kind: 'param_patch',
          title: `调整节点参数 · ${event.change.nodeName || event.change.nodeAlias}`,
          detail: '',
          changes: [event.change],
          status: 'done',
          ts,
        });
      }
      return;
    }

    case 'sandbox_run_completed': {
      const run = event.run;
      if (!run) return;
      const commSims = Array.isArray(run.communicationSimulations) && run.communicationSimulations.length > 0
        ? run.communicationSimulations
        : undefined;
      const commSummary = formatCommunicationSimSummary(commSims);
      const target = findLastMatching(
        items,
        (it): it is Extract<AgentV2TimelineItem, { kind: 'sandbox_run' }> =>
          it.kind === 'sandbox_run' && !it.run,
        (it) => it.kind === 'text' || it.kind === 'reasoning'
      );
      if (target) {
        target.run = run;
        target.runIndex = run.runIndex;
        target.title = `沙盒试跑 #${run.runIndex}`;
        if (commSummary) target.detail = commSummary;
        target.communicationSimulations = commSims;
        target.status = run.isSuccess ? 'done' : 'error';
        target.ts = ts;
      } else {
        settleRunningItems(items);
        items.push({
          id: nextTimelineId('run'),
          kind: 'sandbox_run',
          title: `沙盒试跑 #${run.runIndex}`,
          detail: commSummary,
          runIndex: run.runIndex,
          run,
          communicationSimulations: commSims,
          imageIds: [],
          status: run.isSuccess ? 'done' : 'error',
          ts,
        });
      }
      return;
    }

    case 'vision_image_sent': {
      const img = event.image;
      if (!img?.imageId) return;

      // 仅在最近一次 sandbox_run（或 text/reasoning）之后收集尚未挂图的 inspect_image，
      // 防止早期试跑已完成的历史 inspect_image 在无间隔文本时吞掉新一轮试跑的结果图
      const pendingInspects: Array<Extract<AgentV2TimelineItem, { kind: 'inspect_image' }>> = [];
      let hasEmptyCurrentSandboxRun = false;
      for (let i = items.length - 1; i >= 0; i -= 1) {
        const cur = items[i]!;
        if (cur.kind === 'text' || cur.kind === 'reasoning' || cur.kind === 'param_patch') break;
        if (cur.kind === 'sandbox_run') {
          if ((cur.runIndex === img.runIndex || cur.runIndex === undefined) && cur.imageIds.length === 0) {
            hasEmptyCurrentSandboxRun = true;
          }
          break;
        }
        if (cur.kind === 'inspect_image' && cur.imageIds.length === 0) {
          pendingInspects.push(cur);
        }
      }
      pendingInspects.reverse();

      // 1. 优先精准匹配尚未挂图的同节点 inspect_image（支持单轮连续多次 InspectNodeImage）
      const namedInspect = pendingInspects.find((it) => matchesInspectTarget(it, img));
      if (namedInspect) {
        pushUniqueId(namedInspect.imageIds, img.imageId);
        namedInspect.status = 'done';
        namedInspect.ts = ts;
        return;
      }

      // 2. 若当前试跑并无待挂图的 sandbox_run，则归并到首个待挂图 inspect_image（兼容简写/省略节点名）
      if (!hasEmptyCurrentSandboxRun && pendingInspects.length > 0) {
        const fallbackInspect = pendingInspects[0]!;
        pushUniqueId(fallbackInspect.imageIds, img.imageId);
        fallbackInspect.status = 'done';
        fallbackInspect.ts = ts;
        return;
      }

      // 3. 归并到对应 runIndex 的 sandbox_run（RunFlowOnImage 自动回传的关键结果图）
      const matchedRun = findLastMatching(
        items,
        (it): it is Extract<AgentV2TimelineItem, { kind: 'sandbox_run' }> =>
          it.kind === 'sandbox_run' && (it.runIndex === img.runIndex || it.runIndex === undefined)
      );
      if (matchedRun) {
        pushUniqueId(matchedRun.imageIds, img.imageId);
        return;
      }

      // 4. 兜底：独立展示看图节点
      settleRunningItems(items);
      items.push({
        id: nextTimelineId('inspect'),
        kind: 'inspect_image',
        title: `视觉模型审阅 · ${img.nodeName || img.nodeAlias}`,
        detail: img.note || '',
        imageIds: [img.imageId],
        status: 'done',
        ts,
      });
      return;
    }

    case 'done': {
      settleRunningItems(items, 'done');
      return;
    }

    case 'cancelled': {
      settleRunningItems(items, 'done');
      items.push({
        id: nextTimelineId('cancel'),
        kind: 'notice',
        tone: 'warn',
        title: '已停止当前生成',
        detail: event.message || '已停止当前生成。',
        ts,
      });
      return;
    }

    case 'error': {
      settleRunningItems(items, 'error');
      items.push({
        id: nextTimelineId('err'),
        kind: 'notice',
        tone: 'error',
        title: '执行中断',
        detail: event.message || '发生未知错误',
        ts,
      });
      return;
    }
  }
}

export interface AgentV2TurnPresentation {
  processItems: AgentV2TimelineItem[];
  finalAnswerText: string;
  hasProcess: boolean;
  latestKeyImages: AgentV2TurnImage[];
  activeStatusHint: string;
}

function buildFallbackProcessItems(turn: AgentV2Turn): AgentV2TimelineItem[] {
  const fallback: AgentV2TimelineItem[] = [];
  for (let i = 0; i < turn.steps.length; i += 1) {
    const step = turn.steps[i]!;
    if (step.kind === 'sandbox_run_completed' || step.kind === 'parameter_changed') continue;
    fallback.push({
      id: `legacy_step_${i}`,
      kind: 'tool',
      toolName: step.kind,
      title: step.message,
      detail: '',
      status: 'done',
      ts: step.ts,
    });
  }
  for (const run of turn.runs) {
    const imgIds = turn.images
      .filter((im) => im.runIndex === run.runIndex && im.sentToModel && !isRawInputImage(im))
      .map((im) => im.imageId);
    const commSims = Array.isArray(run.communicationSimulations) && run.communicationSimulations.length > 0
      ? run.communicationSimulations
      : undefined;
    fallback.push({
      id: `legacy_run_${run.runIndex}`,
      kind: 'sandbox_run',
      title: `沙盒试跑 #${run.runIndex}`,
      detail: formatCommunicationSimSummary(commSims),
      runIndex: run.runIndex,
      run,
      communicationSimulations: commSims,
      imageIds: imgIds,
      status: run.isSuccess ? 'done' : 'error',
      ts: '',
    });
  }
  return fallback;
}

function pickLatestKeyImages(images: AgentV2TurnImage[]): AgentV2TurnImage[] {
  const reviewed = images.filter((im) => im.sentToModel && !isRawInputImage(im));
  if (reviewed.length === 0) return [];
  const maxRun = Math.max(...reviewed.map((im) => im.runIndex ?? 0));
  const candidates = reviewed.filter((im) => (im.runIndex ?? 0) === maxRun);
  const score = (im: AgentV2TurnImage): number => {
    const role = String(im.role ?? '').toLowerCase();
    return (role === 'renderedoverlay' ? 4 : role === 'actualoutput' ? 2 : 0) + (im.sentToModel ? 2 : 0);
  };
  return [...candidates].sort((a, b) => score(b) - score(a)).slice(0, 2);
}

function deriveActiveStatusHint(processItems: AgentV2TimelineItem[], isStreaming: boolean, hasFinalText: boolean): string {
  if (!isStreaming) return '';
  if (hasFinalText) return '正在汇总实测结论与生效参数…';
  const last = processItems[processItems.length - 1];
  if (!last) return '正在分析样本图与任务目标…';
  switch (last.kind) {
    case 'reasoning':
      return '正在深入推理视觉方案…';
    case 'text':
      return '正在分析当前阶段结果…';
    case 'sandbox_run':
      return last.status === 'running' ? '正在无副作用沙盒中试跑流程…' : `已完成试跑 #${last.runIndex ?? ''}，正在分析结果图…`;
    case 'param_patch':
      return last.status === 'running' ? '正在微调算子参数…' : '参数已调整，准备下一步验证…';
    case 'inspect_image':
      return '正在审阅节点输出图像…';
    case 'tool':
      return last.status === 'running' ? `正在${last.title}…` : '正在推进下一步调试…';
    default:
      return '正在思考并调用视觉工具…';
  }
}

/**
 * 根据时间线因果顺序分离「过程思维链」与「最终正式回答」，并自动兼容未填充 timeline 的历史/测试对象。
 */
export function resolveTurnPresentation(turn: AgentV2Turn): AgentV2TurnPresentation {
  const isStreaming = turn.status === 'streaming';
  const latestKeyImages = pickLatestKeyImages(turn.images);
  const raw = Array.isArray(turn.timeline) ? turn.timeline : [];

  if (raw.length === 0) {
    const fallbackItems = buildFallbackProcessItems(turn);
    return {
      processItems: fallbackItems,
      finalAnswerText: turn.text,
      hasProcess: fallbackItems.length > 0,
      latestKeyImages,
      activeStatusHint: deriveActiveStatusHint(fallbackItems, isStreaming, Boolean(turn.text)),
    };
  }

  let lastNonTextIdx = -1;
  for (let i = raw.length - 1; i >= 0; i -= 1) {
    if (raw[i]!.kind !== 'text') {
      lastNonTextIdx = i;
      break;
    }
  }

  // 纯文本问答（无任何工具、思考或系统过程节点）
  if (lastNonTextIdx < 0) {
    const combined = raw.map((it) => (it.kind === 'text' ? it.text : '')).join('\n\n').trim();
    return {
      processItems: [],
      finalAnswerText: combined || turn.text,
      hasProcess: false,
      latestKeyImages,
      activeStatusHint: isStreaming ? '正在生成回复…' : '',
    };
  }

  const processItems = raw.slice(0, lastNonTextIdx + 1);
  const trailingText = raw
    .slice(lastNonTextIdx + 1)
    .map((it) => (it.kind === 'text' ? it.text : ''))
    .join('\n\n')
    .trim();

  // 如果流式未发任何 text_delta（仅 done.assistantText 兜底），将其作为最终回答
  const hasAnyTextBlock = raw.some((it) => it.kind === 'text');
  const finalAnswerText = trailingText || (!hasAnyTextBlock ? turn.text : '');

  return {
    processItems,
    finalAnswerText,
    hasProcess: processItems.length > 0,
    latestKeyImages,
    activeStatusHint: deriveActiveStatusHint(processItems, isStreaming, Boolean(finalAnswerText)),
  };
}
