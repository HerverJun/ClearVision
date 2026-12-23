<script setup lang="ts">
import { computed } from 'vue';
import {
  AlertTriangle,
  ArrowRight,
  CheckCircle2,
  ChevronRight,
  ExternalLink,
  Eye,
  Image as ImageIcon,
  Loader2,
  Play,
  RefreshCw,
  ShieldAlert,
  Sparkles,
  Undo2,
  Wrench,
} from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import { formatOutputsSummary, renderSafeMarkdown, roleLabel } from '@/lib/agentV2Format';
import type { AgentV2LightboxImage, AgentV2Turn, AgentV2TurnImage } from '@/types/agentV2';

const props = defineProps<{
  turn: AgentV2Turn;
  canEditProject: boolean;
  canUndo: boolean;
  applying: boolean;
  undoing: boolean;
  streaming: boolean;
  attachmentBusy?: boolean;
  selectedModelId?: string;
  hasActiveProject: boolean;
  currentProjectId?: string | null;
}>();

const emit = defineEmits<{
  retry: [turnId: string];
  continue: [turnId: string];
  apply: [turnId: string];
  undo: [turnId: string];
  'goto-canvas': [projectId: string | null];
  'open-lightbox': [image: AgentV2LightboxImage];
}>();

const isStreamingTurn = computed(() => props.turn.status === 'streaming');
const isIncompleteDone = computed(
  () => props.turn.status === 'done' && Boolean(props.turn.completionStatus && props.turn.completionStatus !== 'completed')
);

const statusLabel = computed(() => {
  if (props.turn.status === 'streaming') return 'Agent 正在思考并执行工具...';
  if (props.turn.status === 'error') return '运行中断';
  if (props.turn.status === 'cancelled') return '已停止';
  const suffix = props.turn.modelName ? ` · ${props.turn.modelName}` : '';
  if (props.turn.completionStatus === 'max_iterations_reached') return `达到步数上限${suffix}`;
  if (props.turn.completionStatus === 'incomplete_unverified') return `未完成验证${suffix}`;
  return `已完成${suffix}`;
});

const statusDotClass = computed(() => {
  if (props.turn.status === 'streaming') return 'bg-info animate-pulse';
  if (props.turn.status === 'error') return 'bg-ng';
  if (props.turn.status === 'cancelled' || isIncompleteDone.value) return 'bg-warn';
  return 'bg-ok';
});

const progressSummary = computed(() => {
  const parts: string[] = [];
  if (props.turn.steps.length > 0) parts.push(`步骤 ${props.turn.steps.length}`);
  if (props.turn.runs.length > 0) parts.push(`试跑 ${props.turn.runs.length} 次`);
  if (props.turn.parameterChanges.length > 0) parts.push(`调参 ${props.turn.parameterChanges.length} 项`);
  if (props.turn.images.length > 0) parts.push(`图像 ${props.turn.images.length} 张`);
  return parts.join(' · ') || (isStreamingTurn.value ? '准备中' : '');
});

const renderedMarkdown = computed(() => renderSafeMarkdown(props.turn.text));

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

function formatRunMetrics(run: AgentV2Turn['runs'][number]): string {
  const summary = (run.nodes ?? [])
    .map((node) => {
      const out = formatOutputsSummary(node.outputs);
      return out ? `${node.nodeAlias}(${out})` : '';
    })
    .filter(Boolean)
    .join(' | ');
  return summary || run.errorMessage || '无标量输出';
}

function roleBadgeClass(role?: string | null): string {
  const tone = roleLabel(role).tone;
  if (tone === 'overlay') return 'border-action/30 bg-action-soft text-action-soft-fg';
  if (tone === 'output') return 'border-info/30 bg-info-soft text-info-soft-fg';
  return 'border-border bg-toolbar text-fg-muted';
}

function openTurnImage(img: AgentV2TurnImage): void {
  if (!img.objectUrl) return;
  const badge = roleLabel(img.role);
  const title = `#${img.runIndex} ${img.nodeName || img.nodeAlias} (${img.operatorType})`;
  const meta = `${badge.text} · ${img.width}×${img.height}${img.note ? ` · ${img.note}` : ''}`;
  emit('open-lightbox', { src: img.objectUrl, title, meta });
}

function openUserAttachment(): void {
  const att = props.turn.attachment;
  if (!att?.previewUrl) return;
  emit('open-lightbox', {
    src: att.previewUrl,
    title: att.fileName,
    meta: `样本原图 · ${att.width}×${att.height}`,
  });
}
</script>

<template>
  <!-- User Message -->
  <article
    v-if="turn.role === 'user'"
    class="flex justify-end"
    :data-testid="`turn-user-${turn.id}`"
  >
    <div class="max-w-[78%] space-y-2 rounded-lg border border-action/25 bg-action-soft/65 px-3.5 py-2.5 text-fg">
      <button
        v-if="turn.attachment"
        type="button"
        class="inline-flex max-w-full cursor-pointer items-center gap-2 rounded-md border border-border bg-surface/90 px-2 py-1 text-left text-xs text-fg-muted transition-colors hover:border-border-strong hover:text-fg"
        @click="openUserAttachment"
      >
        <img
          v-if="turn.attachment.previewUrl"
          :src="turn.attachment.previewUrl"
          :alt="turn.attachment.fileName"
          class="size-7 shrink-0 rounded object-cover"
        />
        <ImageIcon v-else class="size-4 shrink-0 text-fg-subtle" />
        <span class="truncate">{{ turn.attachment.fileName }} ({{ turn.attachment.width }}×{{ turn.attachment.height }})</span>
      </button>
      <p class="whitespace-pre-wrap break-words text-[13px] leading-relaxed text-fg">{{ turn.text }}</p>
    </div>
  </article>

  <!-- Assistant Message -->
  <article
    v-else
    class="min-w-0 overflow-hidden rounded-lg border border-border bg-surface p-3.5 cv-shadow-card space-y-3"
    :data-testid="`turn-assistant-${turn.id}`"
  >
    <!-- Header Status -->
    <div class="flex items-center justify-between gap-2 text-xs">
      <div class="flex items-center gap-2 min-w-0">
        <span class="size-2 shrink-0 rounded-full" :class="statusDotClass" />
        <span class="truncate font-medium text-fg">{{ statusLabel }}</span>
      </div>
      <span v-if="progressSummary" class="shrink-0 font-mono text-xs text-fg-subtle tabular-nums">{{ progressSummary }}</span>
    </div>

    <!-- Collapsible Execution Steps -->
    <details
      v-if="turn.steps.length > 0"
      :open="isStreamingTurn || turn.steps.length <= 5"
      class="group rounded-md border border-border bg-toolbar/50"
      data-testid="agent-steps-trace"
    >
      <summary class="flex cursor-pointer list-none items-center justify-between gap-2 px-3 py-2 text-xs font-medium text-fg-muted select-none hover:text-fg">
        <span class="inline-flex items-center gap-1.5">
          <ChevronRight class="size-3.5 transition-transform group-open:rotate-90" />
          <Wrench class="size-3.5 text-info" />
          <span>工具调用与执行轨迹（{{ turn.steps.length }}）</span>
        </span>
        <span class="font-mono text-xs text-fg-subtle">{{ progressSummary }}</span>
      </summary>
      <ul class="divide-y divide-border/60 border-t border-border px-3 py-1.5 text-xs">
        <li
          v-for="(step, idx) in turn.steps"
          :key="`${step.kind}-${idx}`"
          class="flex items-start justify-between gap-2 py-1"
        >
          <span class="min-w-0 break-all font-mono text-fg-muted">{{ step.message }}</span>
          <span class="shrink-0 font-mono text-xs text-fg-subtle tabular-nums">{{ step.ts }}</span>
        </li>
      </ul>
    </details>

    <!-- Skipped Side-Effect Nodes Notice -->
    <div
      v-if="skippedSideEffectSummary.length > 0"
      class="flex items-start gap-2 rounded-md border border-warn/35 bg-warn-soft px-3 py-2 text-xs text-warn-soft-fg"
      data-testid="skipped-side-effect-notice"
    >
      <ShieldAlert class="mt-0.5 size-3.5 shrink-0" />
      <span>
        沙盒试跑已自动跳过副作用节点（未触发真实外部通讯/落盘）：
        <strong class="font-mono">{{ skippedSideEffectSummary.join('、') }}</strong>
      </span>
    </div>

    <!-- Sandbox Run Cards -->
    <div v-if="turn.runs.length > 0" class="min-w-0 space-y-1.5" data-testid="sandbox-run-summary">
      <div class="text-xs font-semibold text-fg-muted">沙盒试跑摘要</div>
      <div class="grid min-w-0 grid-cols-1 gap-1.5">
        <div
          v-for="run in turn.runs"
          :key="run.runIndex"
          class="flex min-w-0 max-w-full items-center gap-2 overflow-hidden rounded-md border px-2.5 py-1.5 text-xs"
          :class="run.isSuccess ? 'border-ok/30 bg-ok-soft/50' : 'border-ng/30 bg-ng-soft/50'"
          :data-testid="`sandbox-run-row-${run.runIndex}`"
        >
          <span
            class="shrink-0 whitespace-nowrap rounded px-1.5 py-0.5 font-mono text-xs font-semibold"
            :class="run.isSuccess ? 'bg-ok-soft text-ok-soft-fg' : 'bg-ng-soft text-ng-soft-fg'"
          >
            #{{ run.runIndex }} {{ run.isSuccess ? '成功' : '失败' }}
          </span>
          <span class="shrink-0 whitespace-nowrap font-mono text-fg-subtle tabular-nums">{{ run.executionTimeMs }} ms</span>
          <span class="min-w-0 flex-1 truncate font-mono text-fg" :title="formatRunMetrics(run)">{{ formatRunMetrics(run) }}</span>
        </div>
      </div>
    </div>

    <!-- Parameter Change Table -->
    <div v-if="turn.parameterChanges.length > 0" class="min-w-0 space-y-1.5" data-testid="agent-param-changes">
      <div class="text-xs font-semibold text-fg-muted">
        {{ supersededParamChanges.length > 0 ? `当前版本参数调整明细（v${turn.draftRevision}）` : '参数调整明细' }}
      </div>
      <div v-if="activeParamChanges.length > 0" class="overflow-x-auto rounded-md border border-border">
        <table class="w-full border-collapse text-left text-xs">
          <thead class="border-b border-border bg-toolbar/60 text-fg-subtle">
            <tr>
              <th class="px-2.5 py-1.5">节点</th>
              <th class="px-2.5 py-1.5">参数</th>
              <th class="px-2.5 py-1.5">变更前后</th>
            </tr>
          </thead>
          <tbody class="divide-y divide-border/60">
            <tr v-for="(ch, idx) in activeParamChanges" :key="`${ch.nodeAlias}-${ch.parameterName}-${idx}`">
              <td class="px-2.5 py-1.5 font-medium text-fg break-all">{{ ch.nodeName || ch.nodeAlias }}</td>
              <td class="px-2.5 py-1.5 font-mono text-fg-muted break-all">{{ ch.parameterName }}</td>
              <td class="px-2.5 py-1.5 font-mono break-all">
                <span class="text-fg-subtle line-through">{{ ch.oldValue ?? '--' }}</span>
                <ArrowRight class="mx-1 inline size-3 text-fg-subtle" />
                <span class="font-semibold text-action-soft-fg">{{ ch.newValue ?? '--' }}</span>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="rounded-md border border-warn/30 bg-warn-soft/50 px-2.5 py-1.5 text-xs text-warn-soft-fg">
        以下早期调参发生在流程重建之前，已由最新版本草稿（v{{ turn.draftRevision }}）覆盖，实际生效参数以下方草稿摘要为准。
      </div>
      <details
        v-if="supersededParamChanges.length > 0"
        class="rounded-md border border-border bg-toolbar/40 text-xs"
        data-testid="agent-superseded-param-changes"
      >
        <summary class="cursor-pointer px-2.5 py-1.5 text-fg-muted select-none hover:text-fg">
          已被流程重建覆盖的历史调参（{{ supersededParamChanges.length }} 项）
        </summary>
        <div class="overflow-x-auto border-t border-border">
          <table class="w-full border-collapse text-left text-xs opacity-75">
            <tbody class="divide-y divide-border/60">
              <tr v-for="(ch, idx) in supersededParamChanges" :key="`old-${ch.nodeAlias}-${ch.parameterName}-${idx}`">
                <td class="px-2.5 py-1 text-fg-muted break-all">v{{ ch.draftRevision }} · {{ ch.nodeName || ch.nodeAlias }}</td>
                <td class="px-2.5 py-1 font-mono text-fg-subtle break-all">{{ ch.parameterName }}</td>
                <td class="px-2.5 py-1 font-mono text-fg-subtle break-all">{{ ch.oldValue ?? '--' }} → {{ ch.newValue ?? '--' }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </details>
    </div>

    <!-- Annotated Sandbox Images Gallery -->
    <div v-if="turn.images.length > 0" class="space-y-1.5">
      <div class="text-xs font-semibold text-fg-muted">试跑标注结果图（点击放大）</div>
      <div class="grid grid-cols-2 gap-2 sm:grid-cols-3 lg:grid-cols-4">
        <button
          v-for="img in turn.images"
          :key="img.imageId"
          type="button"
          class="group flex flex-col overflow-hidden rounded-md border border-border bg-toolbar/40 text-left transition-colors hover:border-action/50 cursor-pointer"
          :data-testid="`agent-image-thumb-${img.imageId}`"
          @click="openTurnImage(img)"
        >
          <div class="relative flex aspect-[4/3] w-full items-center justify-center overflow-hidden bg-[#101216]">
            <img
              v-if="img.objectUrl"
              :src="img.objectUrl"
              :alt="img.nodeName || img.nodeAlias"
              class="h-full w-full object-contain transition-transform duration-150 group-hover:scale-[1.03]"
            />
            <span v-else class="text-xs text-fg-subtle">
              {{ img.loadError ? '加载失败' : '加载中...' }}
            </span>
          </div>
          <div class="space-y-1 p-2">
            <div class="flex flex-wrap items-center gap-1">
              <span class="rounded border px-1.5 py-0.5 text-xs" :class="roleBadgeClass(img.role)">
                {{ roleLabel(img.role).text }}
              </span>
              <span
                v-if="img.sentToModel"
                class="inline-flex items-center gap-0.5 rounded border border-ok/30 bg-ok-soft px-1.5 py-0.5 text-xs text-ok-soft-fg"
              >
                <Eye class="size-2.5" />
                模型已看
              </span>
            </div>
            <div class="truncate text-xs font-medium text-fg">
              #{{ img.runIndex }} {{ img.nodeName || img.nodeAlias }}
            </div>
            <div class="font-mono text-xs text-fg-subtle tabular-nums">{{ img.width }}×{{ img.height }}</div>
          </div>
        </button>
      </div>
    </div>

    <!-- Safe Markdown Body -->
    <div
      v-if="turn.text"
      class="cv-aiv2-markdown min-w-0 max-w-full break-words text-[13px] leading-relaxed text-fg"
      data-testid="agent-markdown-body"
      v-html="renderedMarkdown"
    />
    <div v-else-if="isStreamingTurn" class="inline-flex items-center gap-1.5 text-xs text-fg-subtle">
      <Loader2 class="size-3.5 animate-spin text-info" />
      <span>正在分析样本图并调用视觉算子工具...</span>
    </div>

    <!-- Incomplete / Max-Iterations Notice + Continue -->
    <div
      v-if="isIncompleteDone"
      class="flex flex-wrap items-center justify-between gap-2 rounded-md border border-warn/35 bg-warn-soft px-3 py-2 text-xs text-warn-soft-fg"
      data-testid="agent-completion-notice"
    >
      <div class="flex min-w-0 items-start gap-2">
        <AlertTriangle class="mt-0.5 size-3.5 shrink-0" />
        <span class="break-words">{{ turn.completionNotice || '本轮尚未完全收口或包含未试跑验证的草稿改动，建议继续调试。' }}</span>
      </div>
      <UiButton
        variant="secondary"
        size="xs"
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
      class="flex flex-wrap items-center justify-between gap-2 rounded-md border px-3 py-2 text-xs"
      :class="turn.status === 'error' ? 'border-ng/35 bg-ng-soft text-ng-soft-fg' : 'border-warn/35 bg-warn-soft text-warn-soft-fg'"
      data-testid="agent-turn-error-banner"
    >
      <div class="flex items-start gap-2 min-w-0">
        <AlertTriangle class="mt-0.5 size-3.5 shrink-0" />
        <span class="break-words">{{ turn.errorMessage || '当前轮次已中断，已保留上述工具与试跑步骤。' }}</span>
      </div>
      <UiButton
        v-if="turn.retryable"
        variant="secondary"
        size="xs"
        :disabled="streaming || Boolean(attachmentBusy)"
        data-testid="btn-retry-turn"
        @click="emit('retry', turn.id)"
      >
        <RefreshCw class="size-3" />
        <span>{{ turn.modelId && selectedModelId && turn.modelId !== selectedModelId ? '用当前模型重试' : '重试' }}</span>
      </UiButton>
    </div>

    <!-- Apply / Undo / Go To Canvas Action Bar -->
    <div
      v-if="hasApplicableFlow"
      class="space-y-2 rounded-md border border-action/25 bg-toolbar/60 px-3 py-2.5"
      data-testid="agent-flow-action-bar"
    >
      <div class="flex flex-wrap items-center justify-between gap-2.5">
        <div class="flex min-w-0 items-center gap-2">
          <Sparkles class="size-4 shrink-0 text-action" />
          <div class="min-w-0">
            <div class="text-xs font-semibold text-fg">可应用视觉流程草稿</div>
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
            data-testid="btn-goto-canvas"
            @click="emit('goto-canvas', turn.appliedProjectId)"
          >
            <ExternalLink class="size-3" />
            <span>去画布查看</span>
          </UiButton>
        </div>
      </div>

      <div v-if="effectiveParameters.length > 0" class="flex flex-wrap items-center gap-1.5 border-t border-border/70 pt-2 text-[11px]" data-testid="agent-effective-params">
        <span class="font-medium text-fg-muted">最终生效参数：</span>
        <span
          v-for="(item, idx) in effectiveParameters.slice(0, 8)"
          :key="`eff-${item.nodeAlias}-${item.parameterName}-${idx}`"
          class="rounded border border-border bg-surface px-1.5 py-0.5 font-mono text-fg"
        >
          {{ item.nodeAlias }}.{{ item.parameterName }}={{ item.value ?? '--' }}
        </span>
        <span v-if="effectiveParameters.length > 8" class="text-fg-subtle">等共 {{ effectiveParameters.length }} 项</span>
      </div>

      <div v-if="lintWarnings.length > 0" class="space-y-0.5 border-t border-border/70 pt-1.5 text-[11px] text-warn-soft-fg" data-testid="agent-lint-warnings">
        <div v-for="(w, idx) in lintWarnings.slice(0, 3)" :key="`lint-${idx}`" class="break-words">⚠ {{ w }}</div>
      </div>
    </div>
  </article>
</template>

<style scoped>
.cv-aiv2-markdown {
  overflow-wrap: anywhere;
  word-break: break-word;
}
.cv-aiv2-markdown :deep(.cv-aiv2-md-p) {
  margin: 0 0 0.45rem;
  overflow-wrap: anywhere;
}
.cv-aiv2-markdown :deep(.cv-aiv2-md-p:last-child) {
  margin-bottom: 0;
}
.cv-aiv2-markdown :deep(.cv-aiv2-md-heading) {
  margin: 0.6rem 0 0.3rem;
  font-weight: 600;
  color: var(--cv-fg);
  overflow-wrap: anywhere;
}
.cv-aiv2-markdown :deep(.cv-aiv2-md-list) {
  margin: 0.25rem 0 0.5rem;
  padding-left: 1.25rem;
  overflow-wrap: anywhere;
}
.cv-aiv2-markdown :deep(.cv-aiv2-inline-code) {
  border-radius: 4px;
  background: var(--cv-surface-2);
  padding: 0.08rem 0.35rem;
  font-family: var(--cv-font-mono);
  font-size: 0.9em;
  overflow-wrap: anywhere;
  word-break: break-word;
}
.cv-aiv2-markdown :deep(.cv-aiv2-code-block) {
  margin: 0.45rem 0;
  max-width: 100%;
  overflow-x: auto;
  border-radius: 6px;
  border: 1px solid var(--cv-border);
  background: var(--cv-toolbar);
  padding: 0.7rem 0.9rem;
  font-family: var(--cv-font-mono);
  font-size: 13px;
  line-height: 1.55;
}
.cv-aiv2-markdown :deep(.cv-aiv2-code-lang) {
  display: block;
  margin-bottom: 0.3rem;
  font-size: 12px;
  color: var(--cv-fg-subtle);
  text-transform: uppercase;
}
</style>
