<script setup lang="ts">
import { computed } from 'vue';
import {
  AlertTriangle,
  ArrowRight,
  Brain,
  CheckCircle2,
  ChevronRight,
  Eye,
  Info,
  Play,
  SlidersHorizontal,
  Wrench,
  XCircle,
} from 'lucide-vue-next';
import { formatOutputsSummary, renderSafeMarkdown, roleLabel } from '@/lib/agentV2Format';
import type {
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
  if (props.streaming) return props.activeHint || '正在思考并调用视觉工具…';
  if (props.status === 'error') return '思考与调试过程（执行中断）';
  if (props.status === 'cancelled') return '思考与调试过程（已停止）';
  if (props.incomplete) return '思考与调试过程（尚未完全收口）';
  return '已完成思考与调试';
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

function roleBadgeClass(role?: string | null): string {
  const tone = roleLabel(role).tone;
  if (tone === 'overlay') return 'border-action/30 bg-action-soft text-action-soft-fg';
  if (tone === 'output') return 'border-info/30 bg-info-soft text-info-soft-fg';
  return 'border-border bg-toolbar text-fg-muted';
}

function isItemRunning(item: AgentV2TimelineItem, idx: number): boolean {
  if (!props.streaming) return false;
  if ('status' in item) return item.status === 'running';
  return idx === props.items.length - 1;
}

function nodeDotClass(item: AgentV2TimelineItem, idx: number): string {
  if (isItemRunning(item, idx)) return 'bg-info border-info';
  if (item.kind === 'notice') {
    if (item.tone === 'error') return 'bg-ng border-ng';
    if (item.tone === 'warn') return 'bg-warn border-warn';
    return 'bg-border-strong border-border-strong';
  }
  if ('status' in item && item.status === 'error') return 'bg-ng border-ng';
  if (item.kind === 'sandbox_run') return 'bg-ok border-ok';
  if (item.kind === 'param_patch') return 'bg-action border-action';
  if (item.kind === 'reasoning' || item.kind === 'text') return 'bg-info/70 border-info/70';
  return 'bg-info border-info';
}
</script>

<template>
  <section
    class="min-w-0 overflow-hidden rounded-lg border border-border bg-toolbar/45"
    data-testid="agent-steps-trace"
  >
    <!-- 仅在流式运行态挂载的极细光学线扫光轨，完成后立即卸载，0 后台开销 -->
    <div v-if="streaming" class="cv-ai-scan-bar" aria-hidden="true" />

    <!-- 丝滑折叠触发头（替代生硬跳变的原生 <details>） -->
    <button
      type="button"
      class="flex w-full cursor-pointer items-center justify-between gap-2.5 px-3 py-2 text-left text-xs transition-colors hover:bg-surface-hover/55 focus:outline-none"
      :aria-expanded="open"
      data-testid="agent-timeline-toggle"
      @click="emit('update:open', !open)"
    >
      <span class="flex min-w-0 items-center gap-2">
        <span v-if="streaming" class="cv-ai-aperture shrink-0" aria-hidden="true">
          <span class="cv-ai-aperture-ring" />
          <span class="cv-ai-aperture-core" />
        </span>
        <XCircle v-else-if="status === 'error'" class="size-3.5 shrink-0 text-ng" />
        <AlertTriangle v-else-if="status === 'cancelled' || incomplete" class="size-3.5 shrink-0 text-warn" />
        <CheckCircle2 v-else class="size-3.5 shrink-0 text-ok" />

        <span
          class="truncate font-medium"
          :class="streaming ? 'cv-ai-shimmer-text' : 'text-fg'"
        >
          {{ headerTitle }}
        </span>
      </span>

      <span class="flex shrink-0 items-center gap-2 text-fg-subtle">
        <span v-if="summaryText" class="hidden font-mono text-[11px] tabular-nums sm:inline">{{ summaryText }}</span>
        <span class="inline-flex items-center gap-0.5 text-[11px] font-medium text-fg-muted">
          <span>{{ open ? '收起' : '展开' }}</span>
          <ChevronRight
            class="size-3.5 transition-transform duration-200 ease-out"
            :class="{ 'rotate-90': open }"
          />
        </span>
      </span>
    </button>

    <!-- 平滑 grid-template-rows 手风琴内容区（收起时设为 inert 与 aria-hidden，移出键盘 Tab 序与辅助技术树） -->
    <div
      class="cv-ai-collapse"
      :data-open="open"
      :aria-hidden="!open"
      :inert="!open ? true : undefined"
      data-testid="agent-timeline-body"
    >
      <div class="cv-ai-collapse-inner">
        <div
          class="border-t border-border/80 px-3.5 py-3"
          data-testid="sandbox-run-summary"
        >
          <ol class="grid grid-cols-1 gap-2.5 border-l border-border-strong/70 pl-4">
            <li
              v-for="(item, idx) in items"
              :key="item.id"
              class="cv-ai-step-enter relative min-w-0"
              :data-testid="`timeline-item-${item.kind}`"
            >
              <!-- 左侧精密导轨圆点（活跃步骤带柔和单环呼吸，完成后静默） -->
              <span
                class="absolute -left-[21px] top-1.5 flex size-2.5 items-center justify-center"
                aria-hidden="true"
              >
                <span
                  v-if="isItemRunning(item, idx)"
                  class="cv-ai-node-ring absolute inset-0 rounded-full bg-info/45"
                />
                <span
                  class="relative size-2 rounded-full border"
                  :class="nodeDotClass(item, idx)"
                />
              </span>

              <!-- 1. 原生深度思考块 (TextReasoningContent) -->
              <div
                v-if="item.kind === 'reasoning'"
                class="min-w-0 space-y-1 rounded-md border border-info/20 bg-info-soft/35 px-2.5 py-2"
                data-testid="timeline-reasoning"
              >
                <div class="flex items-center justify-between gap-2 text-[11px] font-medium text-info-soft-fg">
                  <span class="inline-flex items-center gap-1">
                    <Brain class="size-3 shrink-0" />
                    <span>深度思考</span>
                  </span>
                  <span v-if="item.ts" class="font-mono text-[10px] opacity-75 tabular-nums">{{ item.ts }}</span>
                </div>
                <p class="whitespace-pre-wrap break-words text-xs leading-relaxed text-fg-muted">
                  {{ item.text }}
                </p>
              </div>

              <!-- 2. 阶段思考与过渡分析 (工具之间的过程叙述) -->
              <div
                v-else-if="item.kind === 'text'"
                class="min-w-0 space-y-1 rounded-md bg-surface/75 px-2.5 py-2 border border-border/65"
                data-testid="timeline-narrative"
              >
                <div class="flex items-center justify-between gap-2 text-[11px] text-fg-subtle">
                  <span class="font-medium text-fg-muted">分析与决策</span>
                  <span v-if="item.ts" class="font-mono text-[10px] tabular-nums">{{ item.ts }}</span>
                </div>
                <div
                  class="cv-aiv2-markdown cv-aiv2-markdown-compact min-w-0 max-w-full break-words text-xs leading-relaxed text-fg-muted"
                  v-html="renderSafeMarkdown(item.text)"
                />
              </div>

              <!-- 3. 常规工具调用 / 流程草稿构建 -->
              <div
                v-else-if="item.kind === 'tool'"
                class="flex min-w-0 flex-wrap items-baseline justify-between gap-x-2 gap-y-1 text-xs"
              >
                <div class="flex min-w-0 flex-wrap items-center gap-1.5">
                  <Wrench class="size-3 shrink-0 text-info" />
                  <span class="font-medium text-fg" :class="{ 'cv-ai-shimmer-text': isItemRunning(item, idx) }">
                    {{ item.title }}
                  </span>
                  <span
                    v-if="item.draftRevision"
                    class="rounded border border-info/30 bg-info-soft px-1.5 py-0.5 font-mono text-[11px] text-info-soft-fg"
                  >
                    v{{ item.draftRevision }}
                  </span>
                  <span
                    v-if="item.detail"
                    class="min-w-0 break-all font-mono text-[11px] text-fg-subtle"
                  >
                    {{ item.detail }}
                  </span>
                </div>
                <span v-if="item.ts" class="shrink-0 font-mono text-[10px] text-fg-subtle tabular-nums">{{ item.ts }}</span>
              </div>

              <!-- 4. 单步局部调参（内嵌本次参数变更旧值 -> 新值） -->
              <div
                v-else-if="item.kind === 'param_patch'"
                class="min-w-0 space-y-1.5"
                data-testid="timeline-param-patch"
              >
                <div class="flex items-center justify-between gap-2 text-xs">
                  <span class="inline-flex min-w-0 items-center gap-1.5 font-medium text-fg">
                    <SlidersHorizontal class="size-3 shrink-0 text-action" />
                    <span class="truncate" :class="{ 'cv-ai-shimmer-text': isItemRunning(item, idx) }">{{ item.title }}</span>
                  </span>
                  <span v-if="item.ts" class="shrink-0 font-mono text-[10px] text-fg-subtle tabular-nums">{{ item.ts }}</span>
                </div>
                <div v-if="item.changes.length > 0" class="flex flex-wrap gap-1.5">
                  <div
                    v-for="(ch, cIdx) in item.changes"
                    :key="`${ch.nodeAlias}-${ch.parameterName}-${cIdx}`"
                    class="inline-flex max-w-full flex-wrap items-center gap-1 rounded border border-action/25 bg-surface px-2 py-1 font-mono text-[11px]"
                  >
                    <span class="font-sans font-medium text-fg">{{ ch.nodeName || ch.nodeAlias }}</span>
                    <span class="text-fg-muted">.{{ ch.parameterName }}</span>
                    <span class="text-fg-subtle line-through">{{ ch.oldValue ?? '--' }}</span>
                    <ArrowRight class="size-2.5 shrink-0 text-fg-subtle" />
                    <span class="font-semibold text-action-soft-fg">{{ ch.newValue ?? '--' }}</span>
                  </div>
                </div>
              </div>

              <!-- 5. 沙盒试跑（内嵌耗时、指标与本次产出的标注结果图） -->
              <div v-else-if="item.kind === 'sandbox_run'" class="min-w-0 space-y-2">
                <div class="flex items-center justify-between gap-2 text-xs">
                  <span class="inline-flex min-w-0 items-center gap-1.5 font-medium text-fg">
                    <Play class="size-3 shrink-0 text-ok" />
                    <span class="truncate" :class="{ 'cv-ai-shimmer-text': isItemRunning(item, idx) }">{{ item.title }}</span>
                    <span v-if="!item.run && item.detail" class="truncate font-mono text-[11px] font-normal text-fg-subtle">
                      {{ item.detail }}
                    </span>
                  </span>
                  <span v-if="item.ts" class="shrink-0 font-mono text-[10px] text-fg-subtle tabular-nums">{{ item.ts }}</span>
                </div>

                <!-- 试跑摘要行（保留 overflow-hidden 与 sandbox-run-row-N 契约） -->
                <div
                  v-if="item.run"
                  class="flex min-w-0 max-w-full items-center gap-2 overflow-hidden rounded-md border px-2.5 py-1.5 text-xs"
                  :class="item.run.isSuccess ? 'border-ok/30 bg-ok-soft/45' : 'border-ng/30 bg-ng-soft/45'"
                  :data-testid="`sandbox-run-row-${item.run.runIndex}`"
                >
                  <span
                    class="shrink-0 whitespace-nowrap rounded px-1.5 py-0.5 font-mono text-[11px] font-semibold"
                    :class="item.run.isSuccess ? 'bg-ok-soft text-ok-soft-fg' : 'bg-ng-soft text-ng-soft-fg'"
                  >
                    #{{ item.run.runIndex }} {{ item.run.isSuccess ? '成功' : '失败' }}
                  </span>
                  <span class="shrink-0 whitespace-nowrap font-mono text-[11px] text-fg-subtle tabular-nums">
                    {{ item.run.executionTimeMs }} ms
                  </span>
                  <span class="min-w-0 flex-1 truncate font-mono text-[11px] text-fg" :title="formatRunMetrics(item.run)">
                    {{ formatRunMetrics(item.run) }}
                  </span>
                </div>

                <!-- 内嵌本轮试跑产出的标注图缩略图 -->
                <div
                  v-if="resolveImages(item.imageIds).length > 0"
                  class="grid grid-cols-2 gap-2 sm:grid-cols-3 lg:grid-cols-4"
                >
                  <button
                    v-for="img in resolveImages(item.imageIds)"
                    :key="img.imageId"
                    type="button"
                    class="group flex flex-col overflow-hidden rounded-md border border-border bg-surface text-left transition-colors hover:border-action/50 cursor-pointer"
                    :data-testid="`agent-image-thumb-${img.imageId}`"
                    @click="emit('open-image', img)"
                  >
                    <div class="relative flex aspect-[4/3] w-full items-center justify-center overflow-hidden bg-[#101216]">
                      <img
                        v-if="img.objectUrl"
                        :src="img.objectUrl"
                        :alt="img.nodeName || img.nodeAlias"
                        class="h-full w-full object-contain transition-transform duration-200 ease-out group-hover:scale-[1.03]"
                      />
                      <div v-else-if="img.loading" class="cv-skeleton h-full w-full" />
                      <span v-else class="text-[11px] text-fg-subtle">
                        {{ img.loadError ? '加载失败' : '等待预览' }}
                      </span>
                    </div>
                    <div class="space-y-1 p-1.5">
                      <div class="flex flex-wrap items-center gap-1">
                        <span class="rounded border px-1 py-0.5 text-[10px] leading-none" :class="roleBadgeClass(img.role)">
                          {{ roleLabel(img.role).text }}
                        </span>
                        <span
                          v-if="img.sentToModel"
                          class="inline-flex items-center gap-0.5 rounded border border-ok/30 bg-ok-soft px-1 py-0.5 text-[10px] leading-none text-ok-soft-fg"
                        >
                          <Eye class="size-2.5" />
                          模型已看
                        </span>
                      </div>
                      <div class="truncate text-[11px] font-medium text-fg">
                        {{ img.nodeName || img.nodeAlias }}
                      </div>
                    </div>
                  </button>
                </div>
              </div>

              <!-- 6. 主动查看中间节点图像 -->
              <div v-else-if="item.kind === 'inspect_image'" class="min-w-0 space-y-1.5">
                <div class="flex items-center justify-between gap-2 text-xs">
                  <span class="inline-flex min-w-0 items-center gap-1.5 font-medium text-fg">
                    <Eye class="size-3 shrink-0 text-info" />
                    <span class="truncate" :class="{ 'cv-ai-shimmer-text': isItemRunning(item, idx) }">{{ item.title }}</span>
                  </span>
                  <span v-if="item.ts" class="shrink-0 font-mono text-[10px] text-fg-subtle tabular-nums">{{ item.ts }}</span>
                </div>
                <div v-if="resolveImages(item.imageIds).length > 0" class="flex flex-wrap gap-2">
                  <button
                    v-for="img in resolveImages(item.imageIds)"
                    :key="img.imageId"
                    type="button"
                    class="group flex w-44 flex-col overflow-hidden rounded-md border border-border bg-surface text-left transition-colors hover:border-info/50 cursor-pointer"
                    :data-testid="`agent-image-thumb-${img.imageId}`"
                    @click="emit('open-image', img)"
                  >
                    <div class="relative flex aspect-[4/3] w-full items-center justify-center overflow-hidden bg-[#101216]">
                      <img
                        v-if="img.objectUrl"
                        :src="img.objectUrl"
                        :alt="img.nodeName || img.nodeAlias"
                        class="h-full w-full object-contain transition-transform duration-200 ease-out group-hover:scale-[1.03]"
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

              <!-- 7. 上下文同步 / 附带样本 / 状态通知 -->
              <div
                v-else-if="item.kind === 'notice'"
                class="flex min-w-0 items-baseline justify-between gap-2 text-xs"
              >
                <span class="inline-flex min-w-0 items-center gap-1.5">
                  <Info class="size-3 shrink-0" :class="item.tone === 'error' ? 'text-ng' : item.tone === 'warn' ? 'text-warn' : 'text-fg-subtle'" />
                  <span class="min-w-0 break-words text-fg-muted">{{ item.detail || item.title }}</span>
                </span>
                <span v-if="item.ts" class="shrink-0 font-mono text-[10px] text-fg-subtle tabular-nums">{{ item.ts }}</span>
              </div>
            </li>
          </ol>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.cv-aiv2-markdown-compact {
  overflow-wrap: anywhere;
  word-break: break-word;
}
.cv-aiv2-markdown-compact :deep(.cv-aiv2-md-p) {
  margin: 0 0 0.3rem;
}
.cv-aiv2-markdown-compact :deep(.cv-aiv2-md-p:last-child) {
  margin-bottom: 0;
}
.cv-aiv2-markdown-compact :deep(.cv-aiv2-md-list) {
  margin: 0.2rem 0 0.3rem;
  padding-left: 1.1rem;
}
.cv-aiv2-markdown-compact :deep(.cv-aiv2-inline-code) {
  border-radius: 3px;
  background: var(--cv-surface-2);
  padding: 0.05rem 0.28rem;
  font-family: var(--cv-font-mono);
  font-size: 0.9em;
}
</style>
