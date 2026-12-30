<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import {
  AlertTriangle,
  ArrowRight,
  CheckCircle2,
  ExternalLink,
  Image as ImageIcon,
  Layers,
  Loader2,
  Play,
  RefreshCw,
  ShieldAlert,
  Undo2,
} from 'lucide-vue-next';
import AgentCommSimCard from '@/components/ai/AgentCommSimCard.vue';
import AgentExecutionTimeline from '@/components/ai/AgentExecutionTimeline.vue';
import UiButton from '@/components/ui/UiButton.vue';
import { roleLabel } from '@/lib/agentV2Format';
import { handleMarkdownCopyClick, renderSafeMarkdown } from '@/lib/agentV2Markdown';
import '@/styles/ai-markdown.css';
import { formatCommunicationSimSummary, resolveTurnPresentation } from '@/lib/agentV2Timeline';
import type { AgentV2Attachment, AgentV2LightboxImage, AgentV2Turn, AgentV2TurnImage } from '@/types/agentV2';

const props = withDefaults(defineProps<{
  turn: AgentV2Turn;
  isLatestAssistant?: boolean;
  canEditProject: boolean;
  canUndo: boolean;
  applying: boolean;
  undoing: boolean;
  streaming: boolean;
  attachmentBusy?: boolean;
  selectedModelId?: string;
  hasActiveProject: boolean;
  currentProjectId?: string | null;
}>(), {
  isLatestAssistant: true,
});

const emit = defineEmits<{
  retry: [turnId: string];
  continue: [turnId: string];
  apply: [turnId: string];
  undo: [turnId: string];
  'goto-canvas': [projectId: string | null];
  'open-lightbox': [image: AgentV2LightboxImage];
}>();

const isStreamingTurn = computed(() => props.turn.status === 'streaming');
const isLatestAssistantTurn = computed(() => props.isLatestAssistant);
const isIncompleteDone = computed(
  () => props.turn.status === 'done' && Boolean(props.turn.completionStatus && props.turn.completionStatus !== 'completed')
);
const isActiveIncompleteDone = computed(() => isIncompleteDone.value && isLatestAssistantTurn.value);
const isSupersededIncomplete = computed(() => isIncompleteDone.value && !isLatestAssistantTurn.value);

// 方案 A：运行中或异常/未完成时展开实时展示，正常完成或已被后续轮次接续后自动平滑折叠为摘要条
const timelineOpen = ref(props.turn.status !== 'done' || isActiveIncompleteDone.value);
const userToggledTimeline = ref(false);

watch(
  () => [props.turn.status, isActiveIncompleteDone.value] as const,
  ([nextStatus, nextActiveIncomplete], prev) => {
    const prevStatus = prev?.[0];
    const prevActiveIncomplete = prev?.[1];
    if (nextStatus === 'streaming') {
      timelineOpen.value = true;
      userToggledTimeline.value = false;
      return;
    }
    if (
      nextStatus === 'done' &&
      !nextActiveIncomplete &&
      (prevStatus === 'streaming' || prevActiveIncomplete) &&
      !userToggledTimeline.value
    ) {
      timelineOpen.value = false;
      return;
    }
    if ((nextStatus === 'error' || nextStatus === 'cancelled' || nextActiveIncomplete) && !userToggledTimeline.value) {
      timelineOpen.value = true;
    }
  }
);

function handleTimelineToggle(nextOpen: boolean): void {
  timelineOpen.value = nextOpen;
  userToggledTimeline.value = true;
}

const presentation = computed(() => resolveTurnPresentation(props.turn));

const imagesById = computed<Record<string, AgentV2TurnImage>>(() => {
  const map: Record<string, AgentV2TurnImage> = {};
  for (const img of props.turn.images) {
    map[img.imageId] = img;
  }
  return map;
});

const statusLabel = computed(() => {
  if (props.turn.status === 'streaming') return 'Agent 正在视觉调试';
  if (props.turn.status === 'error') return '运行中断';
  if (props.turn.status === 'cancelled') return '已停止';
  const suffix = props.turn.modelName ? ` · ${props.turn.modelName}` : '';
  if (isSupersededIncomplete.value) return `已继续调试${suffix}`;
  if (props.turn.completionStatus === 'max_iterations_reached') return `达到步数上限${suffix}`;
  if (props.turn.completionStatus === 'incomplete_unverified') return `未完成验证${suffix}`;
  return `已完成${suffix}`;
});

const statusDotClass = computed(() => {
  if (props.turn.status === 'error') return 'bg-ng';
  if (props.turn.status === 'cancelled' || isActiveIncompleteDone.value) return 'bg-warn';
  if (props.turn.status === 'streaming') return 'bg-action animate-pulse';
  if (isSupersededIncomplete.value) return 'bg-fg-subtle';
  return 'bg-ok';
});

const latestCommSimRun = computed(() => {
  const lastRun = props.turn.runs[props.turn.runs.length - 1];
  return lastRun?.communicationSimulations?.length ? lastRun : null;
});

const progressSummary = computed(() => {
  const parts: string[] = [];
  const stepCount = presentation.value.processItems.length || props.turn.steps.length;
  if (stepCount > 0) parts.push(`步骤 ${stepCount}`);
  if (props.turn.runs.length > 0) parts.push(`试跑 ${props.turn.runs.length} 次`);
  const commSummary = formatCommunicationSimSummary(latestCommSimRun.value?.communicationSimulations);
  if (commSummary) parts.push(commSummary);
  if (props.turn.parameterChanges.length > 0) parts.push(`调参 ${props.turn.parameterChanges.length} 项`);
  if (props.turn.images.length > 0) parts.push(`图像 ${props.turn.images.length} 张`);
  return parts.join(' · ') || (isStreamingTurn.value ? '准备中' : '');
});

const renderedFinalMarkdown = computed(() => renderSafeMarkdown(presentation.value.finalAnswerText));

const showCollapsedImagePreview = computed(
  () => presentation.value.latestKeyImages.length > 0 && (!presentation.value.hasProcess || !timelineOpen.value)
);

const showCollapsedCommSim = computed(
  () => Boolean(latestCommSimRun.value) && (!presentation.value.hasProcess || !timelineOpen.value)
);

const flowOperatorCount = computed(() =>
  Array.isArray(props.turn.flow?.operators) ? props.turn.flow.operators.length : 0
);
const flowConnectionCount = computed(() =>
  Array.isArray(props.turn.flow?.connections) ? props.turn.flow.connections.length : 0
);
const hasApplicableFlow = computed(() => Boolean(props.turn.flow && flowOperatorCount.value > 0));
const isCrossProjectFlow = computed(() =>
  Boolean(props.turn.sourceProjectId && props.currentProjectId && props.turn.sourceProjectId !== props.currentProjectId)
);

const activeParamChanges = computed(() => {
  const rev = props.turn.draftRevision ?? 0;
  if (rev <= 0) return props.turn.parameterChanges;
  const hasRevisionTag = props.turn.parameterChanges.some((ch) => typeof ch.draftRevision === 'number' && ch.draftRevision > 0);
  if (!hasRevisionTag) return props.turn.parameterChanges;
  return props.turn.parameterChanges.filter((ch) => (ch.draftRevision ?? 0) === rev);
});

const supersededParamChanges = computed(() => {
  const rev = props.turn.draftRevision ?? 0;
  if (rev <= 0) return [];
  return props.turn.parameterChanges.filter((ch) => typeof ch.draftRevision === 'number' && ch.draftRevision > 0 && ch.draftRevision < rev);
});

const effectiveParameters = computed(() => props.turn.effectiveParameters ?? []);
const lintWarnings = computed(() => props.turn.lintWarnings ?? []);

const skippedSideEffectSummary = computed(() => {
  const names = new Set<string>();
  for (const run of props.turn.runs) {
    for (const node of run.skippedSideEffectNodes ?? []) {
      if (node) names.add(node);
    }
  }
  return Array.from(names);
});

function openTurnImage(img: AgentV2TurnImage): void {
  if (!img.objectUrl) return;
  const badge = roleLabel(img.role);
  const title = `#${img.runIndex} ${img.nodeName || img.nodeAlias} (${img.operatorType})`;
  const meta = `${badge.text} · ${img.width}×${img.height}${img.note ? ` · ${img.note}` : ''}`;
  emit('open-lightbox', { src: img.objectUrl, title, meta });
}

const userAttachments = computed<AgentV2Attachment[]>(() => {
  if (Array.isArray(props.turn.attachments) && props.turn.attachments.length > 0) {
    return props.turn.attachments;
  }
  return props.turn.attachment ? [props.turn.attachment] : [];
});

function openUserAttachment(att: AgentV2Attachment): void {
  if (!att?.previewUrl) return;
  emit('open-lightbox', {
    src: att.previewUrl,
    title: att.fileName,
    meta: `样本原图 · ${att.width}×${att.height}`,
  });
}
</script>

<template>
  <!-- User Message (Apple Messages Bubble) -->
  <article
    v-if="turn.role === 'user'"
    class="cv-ai-step-enter cv-mac-msg-user flex justify-end"
    :data-testid="`turn-user-${turn.id}`"
  >
    <div class="max-w-[76%] space-y-2 rounded-[18px] rounded-br-[5px] bg-action [background-image:linear-gradient(180deg,rgba(255,255,255,0.14)_0%,transparent_100%)] px-4 py-2.5 text-action-fg shadow-[inset_0_0.5px_0_rgba(255,255,255,0.32),0_4px_14px_-4px_rgba(0,0,0,0.18)]">
      <div v-if="userAttachments.length > 0" class="flex flex-wrap gap-1.5" data-testid="user-turn-attachments">
        <button
          v-for="(att, idx) in userAttachments"
          :key="`${att.imageId}-${idx}`"
          type="button"
          class="inline-flex max-w-full cursor-pointer items-center gap-2 rounded-xl bg-white/18 px-2.5 py-1.5 text-left text-xs text-white transition-colors hover:bg-white/25"
          @click="openUserAttachment(att)"
        >
          <span v-if="userAttachments.length > 1" class="font-mono text-[10px] opacity-80">#{{ idx + 1 }}</span>
          <img
            v-if="att.previewUrl"
            :src="att.previewUrl"
            :alt="att.fileName"
            class="size-7 shrink-0 rounded-lg object-cover"
          />
          <ImageIcon v-else class="size-4 shrink-0 opacity-80" />
          <span class="truncate">{{ att.fileName }} ({{ att.width }}×{{ att.height }})</span>
        </button>
      </div>
      <p class="whitespace-pre-wrap break-words text-[14px] leading-relaxed text-action-fg">{{ turn.text }}</p>
    </div>
  </article>

  <!-- Assistant Message (Frameless Apple Editorial Stream — Zero Outer Card) -->
  <article
    v-else
    class="cv-ai-step-enter cv-mac-msg-assistant min-w-0 space-y-3.5 py-1"
    :data-testid="`turn-assistant-${turn.id}`"
  >
    <!-- 1. 极简元信息栏 -->
    <div class="flex items-center justify-between gap-2 text-[11px] text-fg-subtle">
      <div class="flex min-w-0 items-center gap-1.5">
        <span class="size-1.5 shrink-0 rounded-full" :class="statusDotClass" />
        <span class="truncate font-medium text-fg-muted">{{ statusLabel }}</span>
      </div>
      <span
        v-if="progressSummary && !presentation.hasProcess"
        class="shrink-0 font-mono tabular-nums"
      >
        {{ progressSummary }}
      </span>
    </div>

    <!-- 2. 分层内嵌式思维链与调试时间线 -->
    <AgentExecutionTimeline
      v-if="presentation.hasProcess"
      :items="presentation.processItems"
      :images-by-id="imagesById"
      :streaming="isStreamingTurn"
      :incomplete="isActiveIncompleteDone"
      :status="turn.status"
      :active-hint="presentation.activeStatusHint"
      :summary-text="progressSummary"
      :open="timelineOpen"
      @update:open="handleTimelineToggle"
      @open-image="openTurnImage"
    />

    <!-- 副作用节点跳过安全提示 -->
    <div
      v-if="skippedSideEffectSummary.length > 0"
      class="flex items-start gap-2 rounded-xl border border-transparent bg-warn-soft px-3.5 py-2.5 text-xs text-warn-soft-fg"
      data-testid="skipped-side-effect-notice"
    >
      <ShieldAlert class="mt-0.5 size-3.5 shrink-0" />
      <span>
        沙盒试跑已自动跳过副作用节点（未触发真实外部通讯/落盘）：
        <strong class="font-mono">{{ skippedSideEffectSummary.join('、') }}</strong>
      </span>
    </div>

    <!-- 3. 最终正式回复 -->
    <div v-if="presentation.finalAnswerText" class="min-w-0">
      <div
        class="cv-aiv2-markdown min-w-0 max-w-full break-words text-[14px] leading-[1.68] text-fg"
        data-testid="agent-markdown-body"
        @click="handleMarkdownCopyClick"
        v-html="renderedFinalMarkdown"
      />
    </div>
    <div
      v-else-if="isStreamingTurn && !presentation.hasProcess"
      class="text-xs"
    >
      <span class="cv-ai-shimmer-text font-medium">{{ presentation.activeStatusHint || '正在分析样本图并调用视觉算子工具…' }}</span>
    </div>

    <!-- 方案 A 配套：折叠态最新试跑标注图快捷预览（素净中性排版，无红配绿药丸） -->
    <div
      v-if="showCollapsedImagePreview"
      class="cv-ai-step-enter space-y-1.5 pt-1"
      data-testid="agent-latest-result-images"
    >
      <div class="flex flex-wrap items-center justify-between gap-2 text-xs">
        <span class="font-medium text-fg-muted">
          最终试跑标注图（#{{ presentation.latestKeyImages[0]?.runIndex }}）
        </span>
        <button
          v-if="presentation.hasProcess && turn.images.length > presentation.latestKeyImages.length"
          type="button"
          class="cursor-pointer text-[11px] text-fg-subtle transition-colors hover:text-fg"
          @click="handleTimelineToggle(true)"
        >
          展开过程查看全部 {{ turn.images.length }} 张
        </button>
      </div>
      <div class="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
        <button
          v-for="img in presentation.latestKeyImages"
          :key="img.imageId"
          type="button"
          class="group flex items-center gap-3.5 overflow-hidden rounded-2xl bg-toolbar/75 p-2 text-left transition-colors hover:bg-surface-2 cursor-pointer"
          :data-testid="`agent-latest-image-${img.imageId}`"
          @click="openTurnImage(img)"
        >
          <div class="relative flex h-22 w-32 shrink-0 items-center justify-center overflow-hidden rounded-xl bg-stage-bg">
            <img
              v-if="img.objectUrl"
              :src="img.objectUrl"
              :alt="img.nodeName || img.nodeAlias"
              class="h-full w-full object-contain transition-transform duration-200 ease-out group-hover:scale-[1.03]"
            />
            <div v-else-if="img.loading" class="cv-skeleton h-full w-full" />
            <span v-else class="text-[11px] text-fg-subtle">{{ img.loadError ? '加载失败' : '等待预览' }}</span>
          </div>
          <div class="min-w-0 flex-1 space-y-1">
            <div class="truncate text-xs font-medium text-fg">#{{ img.runIndex }} {{ img.nodeName || img.nodeAlias }}</div>
            <div class="truncate text-[11px] text-fg-muted">
              {{ roleLabel(img.role).text }}{{ img.sentToModel ? ' · 模型已审阅' : '' }}
            </div>
            <div class="font-mono text-[11px] text-fg-subtle tabular-nums">{{ img.width }}×{{ img.height }} · 点击放大</div>
          </div>
        </button>
      </div>
    </div>

    <!-- 折叠态最新试跑通讯预演 / 虚拟设备联调明细 -->
    <div
      v-if="showCollapsedCommSim && latestCommSimRun?.communicationSimulations"
      data-testid="agent-latest-comm-sim"
    >
      <AgentCommSimCard
        :records="latestCommSimRun.communicationSimulations"
        :run-index="latestCommSimRun.runIndex"
        show-header
      />
    </div>

    <!-- 4. 保留：参数调整汇总明细（中性克制排版） -->
    <div v-if="turn.parameterChanges.length > 0" class="min-w-0 space-y-1.5" data-testid="agent-param-changes">
      <div class="text-xs font-medium text-fg-muted">
        {{ supersededParamChanges.length > 0 ? `当前版本参数调整汇总（v${turn.draftRevision}）` : '参数调整汇总明细' }}
      </div>
      <div v-if="activeParamChanges.length > 0" class="overflow-x-auto rounded-xl border border-[var(--cv-hairline)]">
        <table class="w-full border-collapse text-left text-xs">
          <thead class="border-b border-[var(--cv-hairline)] bg-toolbar/55 text-fg-subtle">
            <tr>
              <th class="px-3 py-2 font-medium">节点</th>
              <th class="px-3 py-2 font-medium">参数</th>
              <th class="px-3 py-2 font-medium">变更前后</th>
            </tr>
          </thead>
          <tbody class="divide-y divide-[var(--cv-hairline)]">
            <tr v-for="(ch, idx) in activeParamChanges" :key="`${ch.nodeAlias}-${ch.parameterName}-${idx}`">
              <td class="px-3 py-2 font-medium text-fg break-all">{{ ch.nodeName || ch.nodeAlias }}</td>
              <td class="px-3 py-2 font-mono text-fg-muted break-all">{{ ch.parameterName }}</td>
              <td class="px-3 py-2 font-mono break-all">
                <span class="text-fg-subtle line-through">{{ ch.oldValue ?? '--' }}</span>
                <ArrowRight class="mx-1 inline size-3 text-fg-subtle" />
                <span class="font-semibold text-fg">{{ ch.newValue ?? '--' }}</span>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="rounded-xl border border-transparent bg-warn-soft/55 px-3 py-2 text-xs text-warn-soft-fg">
        以下早期调参发生在流程重建之前，已由最新版本草稿（v{{ turn.draftRevision }}）覆盖，实际生效参数以下方草稿摘要为准。
      </div>
      <details
        v-if="supersededParamChanges.length > 0"
        class="rounded-xl border border-[var(--cv-hairline)] bg-toolbar/45 text-xs"
        data-testid="agent-superseded-param-changes"
      >
        <summary class="cursor-pointer px-3 py-2 text-fg-muted select-none hover:text-fg">
          已被流程重建覆盖的历史调参（{{ supersededParamChanges.length }} 项）
        </summary>
        <div class="overflow-x-auto border-t border-[var(--cv-hairline)]">
          <table class="w-full border-collapse text-left text-xs opacity-75">
            <tbody class="divide-y divide-[var(--cv-hairline)]">
              <tr v-for="(ch, idx) in supersededParamChanges" :key="`old-${ch.nodeAlias}-${ch.parameterName}-${idx}`">
                <td class="px-3 py-1.5 text-fg-muted break-all">v{{ ch.draftRevision }} · {{ ch.nodeName || ch.nodeAlias }}</td>
                <td class="px-3 py-1.5 font-mono text-fg-subtle break-all">{{ ch.parameterName }}</td>
                <td class="px-3 py-1.5 font-mono text-fg-subtle break-all">{{ ch.oldValue ?? '--' }} → {{ ch.newValue ?? '--' }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </details>
    </div>

    <!-- Incomplete / Max-Iterations Notice + Continue -->
    <div
      v-if="isActiveIncompleteDone"
      class="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-transparent bg-warn-soft px-3.5 py-2.5 text-xs text-warn-soft-fg"
      data-testid="agent-completion-notice"
    >
      <div class="flex min-w-0 items-start gap-2">
        <AlertTriangle class="mt-0.5 size-3.5 shrink-0" />
        <span class="break-words">{{ turn.completionNotice || '本轮尚未完全收口或包含未试跑验证的草稿改动，建议继续调试。' }}</span>
      </div>
      <UiButton
        variant="secondary"
        size="xs"
        class="rounded-full px-3"
        :disabled="streaming || Boolean(attachmentBusy)"
        data-testid="btn-continue-turn"
        @click="emit('continue', turn.id)"
      >
        <Play class="size-3" />
        <span>继续调试</span>
      </UiButton>
    </div>

    <!-- Error / Interrupted Banner + Explicit Retry -->
    <div
      v-if="turn.errorMessage || turn.retryable"
      class="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-transparent px-3.5 py-2.5 text-xs"
      :class="turn.status === 'error' ? 'bg-ng-soft text-ng-soft-fg' : 'bg-warn-soft text-warn-soft-fg'"
      data-testid="agent-turn-error-banner"
    >
      <div class="flex min-w-0 items-start gap-2">
        <AlertTriangle class="mt-0.5 size-3.5 shrink-0" />
        <span class="break-words">{{ turn.errorMessage || '当前轮次已中断，已保留上述工具与试跑步骤。' }}</span>
      </div>
      <UiButton
        v-if="turn.retryable"
        variant="secondary"
        size="xs"
        class="rounded-full px-3"
        :disabled="streaming || Boolean(attachmentBusy)"
        data-testid="btn-retry-turn"
        @click="emit('retry', turn.id)"
      >
        <RefreshCw class="size-3" />
        <span>{{ turn.modelId && selectedModelId && turn.modelId !== selectedModelId ? '用当前模型重试' : '重试' }}</span>
      </UiButton>
    </div>

    <!-- Apply / Undo / Go To Canvas Action Bar (Grouped Inset Strip) -->
    <div
      v-if="hasApplicableFlow"
      class="space-y-3 rounded-[10px] border border-[var(--cv-hairline)] bg-[var(--cv-surface-subtle)] p-3.5"
      data-testid="agent-flow-action-bar"
    >
      <div class="flex flex-wrap items-center justify-between gap-3">
        <div class="flex min-w-0 items-center gap-3">
          <div class="grid size-9 shrink-0 place-items-center rounded-xl bg-action-soft text-action" aria-hidden="true">
            <Layers class="size-4.5" />
          </div>
          <div class="min-w-0">
            <div class="text-[13px] font-semibold tracking-[-0.01em] text-fg">可应用视觉流程草稿</div>
            <div class="text-xs text-fg-muted tabular-nums">
              {{ flowOperatorCount }} 个算子 · {{ flowConnectionCount }} 条连线
              <span v-if="isCrossProjectFlow" class="ml-1.5 text-warn-soft-fg">（生成于另一工程，应用将覆盖当前打开的工程）</span>
              <span v-if="!canEditProject" class="ml-1.5 text-warn-soft-fg">（当前为只读账号，仅支持查看）</span>
            </div>
          </div>
        </div>

        <div class="flex flex-wrap items-center gap-1.5">
          <UiButton
            variant="primary"
            size="xs"
            class="h-7 rounded-[7px] px-3 text-[12px]"
            :disabled="!canEditProject || applying || undoing || streaming || canUndo"
            data-testid="btn-apply-flow"
            @click="emit('apply', turn.id)"
          >
            <Loader2 v-if="applying" class="size-3 animate-spin" />
            <CheckCircle2 v-else-if="canUndo" class="size-3" />
            <span>{{ canUndo ? '已应用到工程' : hasActiveProject ? '应用到工程' : '新建工程并应用' }}</span>
          </UiButton>

          <UiButton
            v-if="canUndo || turn.appliedProjectId"
            variant="secondary"
            size="xs"
            class="h-7 rounded-[7px] px-2.5 text-[12px]"
            :disabled="!canEditProject || !canUndo || undoing || applying || streaming"
            :title="canUndo ? '还原到应用前的流程快照' : '工程已有后续保存或切换，无法一键撤销'"
            data-testid="btn-undo-flow"
            @click="emit('undo', turn.id)"
          >
            <Loader2 v-if="undoing" class="size-3 animate-spin" />
            <Undo2 v-else class="size-3" />
            <span>撤销本次应用</span>
          </UiButton>

          <UiButton
            v-if="turn.appliedProjectId || hasActiveProject"
            variant="ghost"
            size="xs"
            class="h-7 rounded-[7px] px-2.5 text-[12px]"
            data-testid="btn-goto-canvas"
            @click="emit('goto-canvas', turn.appliedProjectId)"
          >
            <ExternalLink class="size-3" />
            <span>去画布查看</span>
          </UiButton>
        </div>
      </div>

      <div v-if="effectiveParameters.length > 0" class="flex flex-wrap items-center gap-1.5 border-t border-[var(--cv-hairline)] pt-2.5 text-[11px]" data-testid="agent-effective-params">
        <span class="font-medium text-fg-muted">最终生效参数：</span>
        <span
          v-for="(item, idx) in effectiveParameters.slice(0, 8)"
          :key="`eff-${item.nodeAlias}-${item.parameterName}-${idx}`"
          class="rounded-full border border-[var(--cv-hairline)] bg-surface px-2 py-0.5 font-mono text-fg"
        >
          {{ item.nodeAlias }}.{{ item.parameterName }}={{ item.value ?? '--' }}
        </span>
        <span v-if="effectiveParameters.length > 8" class="text-fg-subtle">等共 {{ effectiveParameters.length }} 项</span>
      </div>

      <div v-if="lintWarnings.length > 0" class="space-y-0.5 border-t border-[var(--cv-hairline)] pt-2 text-[11px] text-warn-soft-fg" data-testid="agent-lint-warnings">
        <div v-for="(w, idx) in lintWarnings.slice(0, 3)" :key="`lint-${idx}`" class="break-words">⚠ {{ w }}</div>
      </div>
    </div>
  </article>
</template>
