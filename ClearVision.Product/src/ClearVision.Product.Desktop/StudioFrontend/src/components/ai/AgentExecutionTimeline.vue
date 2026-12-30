<script setup lang="ts">
import { computed } from 'vue';
import {
  AlertTriangle,
  ArrowRight,
  ChevronRight,
  Eye,
  Play,
  SlidersHorizontal,
  Wrench,
  XCircle,
} from 'lucide-vue-next';
import AgentCommSimCard from '@/components/ai/AgentCommSimCard.vue';
import { formatOutputsSummary, roleLabel } from '@/lib/agentV2Format';
import { handleMarkdownCopyClick, renderSafeMarkdown } from '@/lib/agentV2Markdown';
import '@/styles/ai-markdown.css';
import type {
  AgentV2CommunicationSimulationRecord,
  AgentV2SandboxRun,
  AgentV2TimelineItem,
  AgentV2Turn,
  AgentV2TurnImage,
} from '@/types/agentV2';

const props = defineProps<{
  items: AgentV2TimelineItem[];
  imagesById: Record<string, AgentV2TurnImage>;
  streaming: boolean;
  incomplete: boolean;
  status: AgentV2Turn['status'];
  activeHint: string;
  summaryText: string;
  open: boolean;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  'open-image': [image: AgentV2TurnImage];
}>();

const headerTitle = computed(() => {
  if (props.streaming) return props.activeHint || '正在思考并调试流程…';
  if (props.status === 'error') return '思考与调试过程（执行中断）';
  if (props.status === 'cancelled') return '思考与调试过程（已停止）';
  if (props.incomplete) return '思考与调试过程（尚未完全收口）';
  return '思考与调试过程';
});

function resolveImages(imageIds: string[]): AgentV2TurnImage[] {
  return imageIds
    .map((id) => props.imagesById[id])
    .filter((img): img is AgentV2TurnImage => Boolean(img));
}

function formatRunMetrics(run: AgentV2SandboxRun): string {
  const summary = (run.nodes ?? [])
    .map((node) => {
      const out = formatOutputsSummary(node.outputs);
      return out ? `${node.nodeAlias}(${out})` : '';
    })
    .filter(Boolean)
    .join(' | ');
  return summary || run.errorMessage || '无标量输出';
}

function resolveCommSims(
  item: Extract<AgentV2TimelineItem, { kind: 'sandbox_run' }>
): AgentV2CommunicationSimulationRecord[] {
  return item.communicationSimulations ?? item.run?.communicationSimulations ?? [];
}

function isErrorNode(item: AgentV2TimelineItem): boolean {
  if (item.kind === 'notice') return item.tone === 'error';
  return 'status' in item && item.status === 'error';
}
</script>

<template>
  <!-- Trace group visual rhythm inspired by Aadi "Trace Group" (MIT, https://21st.dev/@aadixc0de/components/trace-group) -->
  <section
    class="min-w-0 rounded-[10px] border border-[var(--cv-hairline)] bg-[var(--cv-surface-subtle)] px-3 py-2"
    data-testid="agent-steps-trace"
  >
    <!-- 紧凑单行轨迹摘要：左侧实时状态点 + 单行标题 + 右侧等宽聚合统计 -->
    <button
      type="button"
      class="group flex w-full cursor-pointer items-center justify-between gap-2 rounded-lg py-0.5 text-left text-xs text-fg-muted transition-colors hover:text-fg focus:outline-none"
      :aria-expanded="open"
      data-testid="agent-timeline-toggle"
      @click="emit('update:open', !open)"
    >
      <span class="flex min-w-0 items-center gap-2">
        <span
          class="size-1.5 shrink-0 rounded-full"
          :class="
            streaming
              ? 'bg-action animate-pulse'
              : status === 'error'
                ? 'bg-ng'
                : status === 'cancelled' || incomplete
                  ? 'bg-warn'
                  : 'bg-ok'
          "
          aria-hidden="true"
        />
        <XCircle v-if="!streaming && status === 'error'" class="size-3.5 shrink-0 text-ng" />
        <AlertTriangle v-else-if="!streaming && (status === 'cancelled' || incomplete)" class="size-3.5 shrink-0 text-warn" />
        <span
          class="truncate font-medium"
          :class="streaming ? 'cv-ai-shimmer-text' : 'text-fg-muted group-hover:text-fg'"
        >
          {{ headerTitle }}
        </span>
      </span>

      <span class="flex shrink-0 items-center gap-1.5">
        <span v-if="summaryText" class="font-mono text-[11px] text-fg-subtle tabular-nums">
          {{ summaryText }}
        </span>
        <ChevronRight
          class="size-3.5 shrink-0 text-fg-subtle transition-transform duration-200 ease-out group-hover:text-fg"
          :class="{ 'rotate-90': open }"
        />
      </span>
    </button>

    <!-- 平滑手风琴展开区：极细单色灰竖线导轨，彻底去重框套娃与彩色杂点 -->
    <div
      class="cv-ai-collapse"
      :data-open="open"
      :aria-hidden="!open"
      :inert="!open ? true : undefined"
      data-testid="agent-timeline-body"
    >
      <div class="cv-ai-collapse-inner">
        <div class="pt-1.5 pb-1 pl-1.5" data-testid="sandbox-run-summary">
          <ol class="grid grid-cols-1 gap-3 border-l border-border/90 pl-4">
            <li
              v-for="item in items"
              :key="item.id"
              class="cv-ai-step-enter relative min-w-0"
              :data-testid="`timeline-item-${item.kind}`"
            >
              <!-- 统一极素净 5px 单色小灰点（仅出错标红） -->
              <span
                class="absolute -left-[19px] top-[7px] size-[5px] rounded-full"
                :class="isErrorNode(item) ? 'bg-ng' : 'bg-border-strong'"
                aria-hidden="true"
              />

              <!-- 1. 深度思考（无框轻排） -->
              <div v-if="item.kind === 'reasoning'" class="min-w-0 space-y-0.5" data-testid="timeline-reasoning">
                <div class="flex items-center justify-between gap-2 text-[11px] text-fg-subtle">
                  <span>思考</span>
                  <span v-if="item.ts" class="font-mono text-[10px] tabular-nums opacity-75">{{ item.ts }}</span>
                </div>
                <p class="whitespace-pre-wrap break-words text-xs leading-relaxed text-fg-subtle">
                  {{ item.text }}
                </p>
              </div>

              <!-- 2. 阶段分析与过渡叙述（无框轻排） -->
              <div v-else-if="item.kind === 'text'" class="min-w-0" data-testid="timeline-narrative">
                <div
                  class="cv-aiv2-markdown cv-aiv2-markdown-compact min-w-0 max-w-full break-words text-xs leading-relaxed text-fg-muted"
                  @click="handleMarkdownCopyClick"
                  v-html="renderSafeMarkdown(item.text)"
                />
              </div>

              <!-- 3. 常规工具调用 / 流程草稿构建 -->
              <div
                v-else-if="item.kind === 'tool'"
                class="flex min-w-0 flex-wrap items-baseline justify-between gap-x-2 gap-y-0.5 text-xs"
              >
                <div class="flex min-w-0 flex-wrap items-center gap-1.5">
                  <Wrench class="size-3 shrink-0 text-fg-subtle" />
                  <span class="font-medium text-fg-muted">{{ item.title }}</span>
                  <span v-if="item.draftRevision" class="font-mono text-[11px] text-fg-subtle">v{{ item.draftRevision }}</span>
                  <span v-if="item.detail" class="min-w-0 break-all font-mono text-[11px] text-fg-subtle">
                    {{ item.detail }}
                  </span>
                </div>
                <span v-if="item.ts" class="shrink-0 font-mono text-[10px] text-fg-subtle tabular-nums opacity-75">{{ item.ts }}</span>
              </div>

              <!-- 4. 单步局部调参（中性素净 diff 条，无红框） -->
              <div v-else-if="item.kind === 'param_patch'" class="min-w-0 space-y-1.5" data-testid="timeline-param-patch">
                <div class="flex items-center justify-between gap-2 text-xs">
                  <span class="inline-flex min-w-0 items-center gap-1.5 font-medium text-fg-muted">
                    <SlidersHorizontal class="size-3 shrink-0 text-fg-subtle" />
                    <span class="truncate">{{ item.title }}</span>
                  </span>
                  <span v-if="item.ts" class="shrink-0 font-mono text-[10px] text-fg-subtle tabular-nums opacity-75">{{ item.ts }}</span>
                </div>
                <div v-if="item.changes.length > 0" class="flex flex-wrap gap-1.5">
                  <div
                    v-for="(ch, cIdx) in item.changes"
                    :key="`${ch.nodeAlias}-${ch.parameterName}-${cIdx}`"
                    class="inline-flex max-w-full flex-wrap items-center gap-1 rounded-full bg-surface/85 px-2.5 py-0.5 font-mono text-[11px] text-fg-muted"
                  >
                    <span class="font-sans text-fg">{{ ch.nodeName || ch.nodeAlias }}</span>
                    <span class="text-fg-subtle">.{{ ch.parameterName }}</span>
                    <span class="text-fg-subtle line-through">{{ ch.oldValue ?? '--' }}</span>
                    <ArrowRight class="size-2.5 shrink-0 text-fg-subtle" />
                    <span class="font-semibold text-fg">{{ ch.newValue ?? '--' }}</span>
                  </div>
                </div>
              </div>

              <!-- 5. 沙盒试跑（中性细行 + 内嵌当次标注图，去红配绿胶囊） -->
              <div v-else-if="item.kind === 'sandbox_run'" class="min-w-0 space-y-2">
                <div class="flex items-center justify-between gap-2 text-xs">
                  <span class="inline-flex min-w-0 items-center gap-1.5 font-medium text-fg-muted">
                    <Play class="size-3 shrink-0 text-fg-subtle" />
                    <span class="truncate">{{ item.title }}</span>
                    <span
                      v-if="item.detail && (!item.run || resolveCommSims(item).length > 0)"
                      class="truncate font-mono text-[11px] font-normal text-fg-subtle"
                      data-testid="sandbox-run-detail"
                    >
                      {{ item.detail }}
                    </span>
                  </span>
                  <span v-if="item.ts" class="shrink-0 font-mono text-[10px] text-fg-subtle tabular-nums opacity-75">{{ item.ts }}</span>
                </div>

                <div
                  v-if="item.run"
                  class="flex min-w-0 max-w-full items-center gap-2 overflow-hidden rounded-xl border px-3 py-1.5 text-xs"
                  :class="item.run.isSuccess ? 'border-[var(--cv-hairline)] bg-surface/75' : 'border-transparent bg-ng-soft/65'"
                  :data-testid="`sandbox-run-row-${item.run.runIndex}`"
                >
                  <span
                    class="size-1.5 shrink-0 rounded-full"
                    :class="item.run.isSuccess ? 'bg-ok' : 'bg-ng'"
                    aria-hidden="true"
                  />
                  <span
                    class="shrink-0 whitespace-nowrap font-mono text-[11px] font-medium"
                    :class="item.run.isSuccess ? 'text-fg' : 'text-ng-soft-fg'"
                  >
                    #{{ item.run.runIndex }} {{ item.run.isSuccess ? '通过' : '失败' }}
                  </span>
                  <span class="shrink-0 whitespace-nowrap font-mono text-[11px] text-fg-subtle tabular-nums">
                    {{ item.run.executionTimeMs }} ms
                  </span>
                  <span class="min-w-0 flex-1 truncate font-mono text-[11px] text-fg-muted" :title="formatRunMetrics(item.run)">
                    {{ formatRunMetrics(item.run) }}
                  </span>
                </div>

                <AgentCommSimCard
                  v-if="resolveCommSims(item).length > 0"
                  :records="resolveCommSims(item)"
                  :run-index="item.run?.runIndex ?? item.runIndex"
                />

                <div
                  v-if="resolveImages(item.imageIds).length > 0"
                  class="grid grid-cols-2 gap-2 sm:grid-cols-3 lg:grid-cols-4"
                >
                  <button
                    v-for="img in resolveImages(item.imageIds)"
                    :key="img.imageId"
                    type="button"
                    class="group flex flex-col overflow-hidden rounded-xl border border-[var(--cv-hairline)] bg-surface text-left transition-colors hover:border-border-strong cursor-pointer"
                    :data-testid="`agent-image-thumb-${img.imageId}`"
                    @click="emit('open-image', img)"
                  >
                    <div class="relative flex aspect-[4/3] w-full items-center justify-center overflow-hidden bg-stage-bg">
                      <img
                        v-if="img.objectUrl"
                        :src="img.objectUrl"
                        :alt="img.nodeName || img.nodeAlias"
                        class="h-full w-full object-contain transition-transform duration-200 ease-out group-hover:scale-[1.02]"
                      />
                      <div v-else-if="img.loading" class="cv-skeleton h-full w-full" />
                      <span v-else class="text-[11px] text-fg-subtle">
                        {{ img.loadError ? '加载失败' : '等待预览' }}
                      </span>
                    </div>
                    <div class="space-y-0.5 px-2 py-1.5">
                      <div class="truncate text-[11px] font-medium text-fg">
                        {{ img.nodeName || img.nodeAlias }}
                      </div>
                      <div class="truncate text-[10px] text-fg-subtle">
                        {{ roleLabel(img.role).text }}{{ img.sentToModel ? ' · 已审阅' : '' }}
                      </div>
                    </div>
                  </button>
                </div>
              </div>

              <!-- 6. 查看中间节点图像 -->
              <div v-else-if="item.kind === 'inspect_image'" class="min-w-0 space-y-1.5">
                <div class="flex items-center justify-between gap-2 text-xs">
                  <span class="inline-flex min-w-0 items-center gap-1.5 font-medium text-fg-muted">
                    <Eye class="size-3 shrink-0 text-fg-subtle" />
                    <span class="truncate">{{ item.title }}</span>
                  </span>
                  <span v-if="item.ts" class="shrink-0 font-mono text-[10px] text-fg-subtle tabular-nums opacity-75">{{ item.ts }}</span>
                </div>
                <div v-if="resolveImages(item.imageIds).length > 0" class="flex flex-wrap gap-2">
                  <button
                    v-for="img in resolveImages(item.imageIds)"
                    :key="img.imageId"
                    type="button"
                    class="group flex w-44 flex-col overflow-hidden rounded-xl border border-[var(--cv-hairline)] bg-surface text-left transition-colors hover:border-border-strong cursor-pointer"
                    :data-testid="`agent-image-thumb-${img.imageId}`"
                    @click="emit('open-image', img)"
                  >
                    <div class="relative flex aspect-[4/3] w-full items-center justify-center overflow-hidden bg-stage-bg">
                      <img
                        v-if="img.objectUrl"
                        :src="img.objectUrl"
                        :alt="img.nodeName || img.nodeAlias"
                        class="h-full w-full object-contain transition-transform duration-200 ease-out group-hover:scale-[1.02]"
                      />
                      <div v-else-if="img.loading" class="cv-skeleton h-full w-full" />
                      <span v-else class="text-[11px] text-fg-subtle">{{ img.loadError ? '加载失败' : '等待预览' }}</span>
                    </div>
                    <div class="flex items-center justify-between gap-1 px-2 py-1 text-[11px]">
                      <span class="truncate font-medium text-fg">{{ img.nodeName || img.nodeAlias }}</span>
                      <span class="shrink-0 font-mono text-[10px] text-fg-subtle">{{ img.width }}×{{ img.height }}</span>
                    </div>
                  </button>
                </div>
              </div>

              <!-- 7. 上下文 / 状态通知 -->
              <div v-else-if="item.kind === 'notice'" class="flex min-w-0 items-baseline justify-between gap-2 text-xs">
                <span
                  class="min-w-0 break-words"
                  :class="item.tone === 'error' ? 'text-ng-soft-fg' : item.tone === 'warn' ? 'text-warn-soft-fg' : 'text-fg-subtle'"
                >
                  {{ item.detail || item.title }}
                </span>
                <span v-if="item.ts" class="shrink-0 font-mono text-[10px] text-fg-subtle tabular-nums opacity-75">{{ item.ts }}</span>
              </div>
            </li>
          </ol>
        </div>
      </div>
    </div>
  </section>
</template>
