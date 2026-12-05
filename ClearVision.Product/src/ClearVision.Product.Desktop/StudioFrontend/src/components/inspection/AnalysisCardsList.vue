<script setup lang="ts">
import { computed, ref } from 'vue';
import { Activity, AlertCircle, CheckCircle2, Clock, History, Layers, XCircle } from 'lucide-vue-next';
import {
  normalizeCanonicalOutcome,
  type CanonicalStatistics,
} from '@legacy/features/inspection/canonicalOutcome.mjs';
import {
  buildResultCardsFromOutputData,
  inferPortDataType,
  normalizeAnalysisCard,
  summarizeResultField,
  type ResultCard,
} from '@legacy/features/results/portDataTypeRenderer.mjs';
import { formatDurationMs } from '@/lib/utils';
import type { InspectionEventLogItem, InspectionResultRecord } from '@/types/inspection';

const props = defineProps<{
  result: InspectionResultRecord | null;
  recentResults: InspectionResultRecord[];
  eventLogs: InspectionEventLogItem[];
  stats: CanonicalStatistics;
}>();

const emit = defineEmits<{
  'select-result': [resultId: string];
}>();

const activeTab = ref<'analysis' | 'recent' | 'events'>('analysis');

const currentOutcome = computed(() =>
  props.result ? normalizeCanonicalOutcome(props.result as unknown as Record<string, unknown>) : null
);

const analysisCards = computed<ResultCard[]>(() => {
  const res = props.result;
  if (!res) return [];
  const fallbackStatus = currentOutcome.value?.label ?? res.status ?? 'INFO';
  if (res.analysisData?.cards?.length) {
    return [...res.analysisData.cards]
      .sort((a, b) => Number(b.priority ?? 0) - Number(a.priority ?? 0))
      .slice(0, 24)
      .map((card) => normalizeAnalysisCard(card, fallbackStatus));
  }
  if (res.outputData && Object.keys(res.outputData).length > 0) {
    return buildResultCardsFromOutputData(res.outputData, { status: fallbackStatus });
  }
  return [];
});

const yieldPercentText = computed(() =>
  props.stats.validDecisions > 0 ? `${(props.stats.yieldRate * 100).toFixed(1)}%` : '--'
);

function toneBadgeClass(tone: string): string {
  switch (tone) {
    case 'ok':
      return 'border-ok/35 bg-ok-soft text-ok-soft-fg';
    case 'ng':
    case 'error':
    case 'invalid':
      return 'border-ng/35 bg-ng-soft text-ng-soft-fg';
    case 'warning':
      return 'border-warn/35 bg-warn-soft text-warn-soft-fg';
    default:
      return 'border-border bg-surface-2 text-fg-muted';
  }
}

function cardStatusClass(status?: string): string {
  const s = String(status ?? '').trim().toLowerCase();
  if (s === 'ok' || s === 'pass' || s === 'passed') return 'border-ok/30 bg-ok-soft text-ok-soft-fg';
  if (s === 'ng' || s === 'error' || s === 'failed') return 'border-ng/30 bg-ng-soft text-ng-soft-fg';
  return 'border-info/30 bg-info-soft text-info-soft-fg';
}

function formatTime(iso?: string | null): string {
  if (!iso) return '--';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleTimeString('zh-CN', { hour12: false });
}

function formatConfidence(score: number | null | undefined): string {
  if (typeof score !== 'number' || !Number.isFinite(score)) return '--';
  const pct = score <= 1 ? score * 100 : score;
  return `${pct.toFixed(1)}%`;
}
</script>

<template>
  <aside
    class="flex h-full min-h-0 flex-col overflow-hidden rounded-lg border border-border bg-surface"
    data-testid="analysis-cards-list"
  >
    <!-- Session Statistics Strip -->
    <div class="grid shrink-0 grid-cols-4 gap-1 border-b border-border bg-toolbar/70 px-3 py-2 text-center tabular-nums">
      <div class="rounded border border-border/70 bg-surface px-1.5 py-1">
        <div class="text-[10px] text-fg-subtle">总数</div>
        <div class="font-mono text-xs font-semibold text-fg">{{ stats.total }}</div>
      </div>
      <div class="rounded border border-border/70 bg-surface px-1.5 py-1">
        <div class="text-[10px] text-fg-subtle">OK</div>
        <div class="font-mono text-xs font-semibold text-ok-soft-fg">{{ stats.ok }}</div>
      </div>
      <div class="rounded border border-border/70 bg-surface px-1.5 py-1">
        <div class="text-[10px] text-fg-subtle">NG</div>
        <div class="font-mono text-xs font-semibold text-ng-soft-fg">{{ stats.ng }}</div>
      </div>
      <div class="rounded border border-border/70 bg-surface px-1.5 py-1">
        <div class="text-[10px] text-fg-subtle">良率</div>
        <div class="font-mono text-xs font-semibold text-fg">{{ yieldPercentText }}</div>
      </div>
    </div>

    <!-- Current Result Outcome Summary -->
    <div class="shrink-0 border-b border-border px-3 py-2.5">
      <div v-if="result && currentOutcome" class="space-y-2">
        <div class="flex items-center justify-between gap-2">
          <span
            class="inline-flex items-center gap-1.5 rounded-md border px-2.5 py-1 text-sm font-bold"
            :class="toneBadgeClass(currentOutcome.tone)"
            data-testid="result-outcome-badge"
          >
            <CheckCircle2 v-if="currentOutcome.category === 'ok'" class="size-4" />
            <XCircle v-else-if="currentOutcome.category === 'ng' || currentOutcome.category === 'failed'" class="size-4" />
            <AlertCircle v-else class="size-4" />
            {{ currentOutcome.label }}
          </span>
          <div class="flex items-center gap-2 font-mono text-[11px] tabular-nums text-fg-muted">
            <span class="inline-flex items-center gap-1">
              <Clock class="size-3 text-fg-subtle" />
              {{ formatDurationMs(result.processingTimeMs) }}
            </span>
            <span>{{ formatTime(result.timestamp) }}</span>
          </div>
        </div>

        <div class="flex flex-wrap items-center gap-1.5 text-[11px] text-fg-muted">
          <span class="rounded border border-border bg-toolbar px-1.5 py-0.5 tabular-nums">
            缺陷 <strong class="font-mono text-fg">{{ result.defectCount }}</strong>
          </span>
          <span v-if="result.decisionSource" class="rounded border border-border bg-toolbar px-1.5 py-0.5">
            判定源: {{ result.decisionSource }}
          </span>
          <span v-if="result.reasonCode" class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono">
            {{ result.reasonCode }}
          </span>
        </div>

        <div
          v-if="result.errorMessage"
          class="rounded border border-ng/30 bg-ng-soft px-2 py-1.5 text-[11px] text-ng-soft-fg break-all"
        >
          {{ result.errorMessage }}
        </div>
      </div>

      <div v-else class="py-2 text-center text-xs text-fg-subtle">
        等待检测结果，运行后展示 OK/NG 判定与结构化分析卡片
      </div>
    </div>

    <!-- Section Tabs -->
    <div class="grid shrink-0 grid-cols-3 border-b border-border bg-toolbar/60 text-xs">
      <button
        type="button"
        data-testid="tab-analysis"
        class="inline-flex h-8 items-center justify-center gap-1 border-b-2 font-medium transition-colors cursor-pointer"
        :class="activeTab === 'analysis' ? 'border-action text-action-soft-fg bg-surface' : 'border-transparent text-fg-muted hover:text-fg'"
        @click="activeTab = 'analysis'"
      >
        <Layers class="size-3.5" /><span>输出卡片</span>
      </button>
      <button
        type="button"
        data-testid="tab-recent"
        class="inline-flex h-8 items-center justify-center gap-1 border-b-2 font-medium transition-colors cursor-pointer"
        :class="activeTab === 'recent' ? 'border-action text-action-soft-fg bg-surface' : 'border-transparent text-fg-muted hover:text-fg'"
        @click="activeTab = 'recent'"
      >
        <History class="size-3.5" /><span>最近({{ recentResults.length }})</span>
      </button>
      <button
        type="button"
        data-testid="tab-events"
        class="inline-flex h-8 items-center justify-center gap-1 border-b-2 font-medium transition-colors cursor-pointer"
        :class="activeTab === 'events' ? 'border-action text-action-soft-fg bg-surface' : 'border-transparent text-fg-muted hover:text-fg'"
        @click="activeTab = 'events'"
      >
        <Activity class="size-3.5" /><span>状态日志({{ eventLogs.length }})</span>
      </button>
    </div>

    <!-- Scrollable Tab Content -->
    <div class="flex-1 min-h-0 overflow-y-auto p-3 space-y-2.5">
      <!-- Tab 1: Defects + Analysis Cards -->
      <template v-if="activeTab === 'analysis'">
        <div v-if="result && result.defects.length > 0" class="rounded-md border border-ng/30 bg-surface p-2.5 space-y-1.5">
          <div class="flex items-center justify-between text-xs font-semibold text-ng-soft-fg">
            <span>检出缺陷 ({{ result.defects.length }})</span>
          </div>
          <div class="divide-y divide-border/70">
            <div v-for="defect in result.defects.slice(0, 12)" :key="defect.id" class="py-1.5 text-[11px] space-y-0.5">
              <div class="flex items-center justify-between gap-2">
                <span class="font-semibold text-fg">{{ defect.type }}</span>
                <span class="font-mono tabular-nums text-fg-muted">{{ formatConfidence(defect.confidenceScore) }}</span>
              </div>
              <div class="font-mono text-[10px] text-fg-subtle tabular-nums">
                x {{ defect.x }}, y {{ defect.y }}, w {{ defect.width }}, h {{ defect.height }}
              </div>
              <p v-if="defect.description" class="text-fg-muted">{{ defect.description }}</p>
            </div>
          </div>
        </div>

        <template v-if="analysisCards.length > 0">
          <article
            v-for="card in analysisCards"
            :key="card.id"
            class="rounded-md border border-border bg-surface overflow-hidden"
            data-testid="analysis-card-item"
          >
            <div class="flex items-center justify-between gap-2 border-b border-border bg-toolbar/50 px-2.5 py-1.5">
              <span class="truncate text-xs font-semibold text-fg">{{ card.title }}</span>
              <span
                class="shrink-0 rounded border px-1.5 py-0.25 text-[10px] font-medium"
                :class="cardStatusClass(card.status)"
              >
                {{ card.status || 'INFO' }}
              </span>
            </div>
            <div class="divide-y divide-border/60 px-2.5 py-1">
              <div
                v-for="field in card.fields.slice(0, 16)"
                :key="field.key"
                class="flex items-start justify-between gap-2 py-1 text-[11px]"
              >
                <span class="text-fg-muted shrink-0" :title="`${field.key} (${inferPortDataType(field.key, field.value, field.dataType)})`">
                  {{ field.label || field.key }}
                </span>
                <span class="font-mono font-medium tabular-nums text-fg text-right break-all">
                  {{ summarizeResultField(field) }}
                </span>
              </div>
              <div v-if="card.fields.length === 0" class="py-1.5 text-[11px] text-fg-subtle">无字段</div>
              <div v-if="card.fields.length > 16" class="py-1 text-[10px] text-fg-subtle">
                +{{ card.fields.length - 16 }} 项已折叠
              </div>
            </div>
          </article>
        </template>

        <div v-else-if="result && result.defects.length === 0" class="py-8 text-center text-xs text-fg-subtle">
          本次检测无结构化分析输出
        </div>
      </template>

      <!-- Tab 2: Recent Results Stream -->
      <template v-else-if="activeTab === 'recent'">
        <div v-if="recentResults.length === 0" class="py-8 text-center text-xs text-fg-subtle">
          暂无最近检测结果
        </div>
        <div v-else class="space-y-1.5">
          <button
            v-for="item in recentResults"
            :key="item.id || item.timestamp"
            type="button"
            data-testid="recent-result-item"
            class="flex w-full items-center justify-between gap-2 rounded-md border px-2.5 py-2 text-left transition-colors cursor-pointer"
            :class="result?.id && item.id === result.id ? 'border-action/60 bg-action-soft/40' : 'border-border bg-surface hover:bg-toolbar'"
            @click="item.id && emit('select-result', item.id)"
          >
            <div class="flex items-center gap-2 min-w-0">
              <span
                class="shrink-0 rounded border px-1.5 py-0.5 text-[10px] font-semibold"
                :class="toneBadgeClass(item.outcomeTone)"
              >
                {{ item.outcomeLabel }}
              </span>
              <div class="min-w-0">
                <div class="truncate font-mono text-[11px] text-fg">{{ formatTime(item.timestamp) }}</div>
                <div class="text-[10px] text-fg-subtle tabular-nums">
                  耗时 {{ formatDurationMs(item.processingTimeMs) }} · 缺陷 {{ item.defectCount }}
                </div>
              </div>
            </div>
            <span v-if="item.id" class="shrink-0 font-mono text-[10px] text-fg-subtle">{{ item.id.slice(0, 8) }}</span>
          </button>
        </div>
      </template>

      <!-- Tab 3: Verbatim SSE stateChanged / faulted Event Log (No Stop-Reason Inference) -->
      <template v-else>
        <div v-if="eventLogs.length === 0" class="py-8 text-center text-xs text-fg-subtle">
          暂无状态或故障事件记录
        </div>
        <div v-else class="space-y-1.5" data-testid="sse-event-log-list">
          <div
            v-for="evt in eventLogs"
            :key="evt.id"
            class="rounded-md border px-2.5 py-2 text-[11px] space-y-1"
            :class="evt.eventType === 'faulted' || evt.newState === 'Faulted' ? 'border-ng/35 bg-ng-soft/60' : 'border-border bg-toolbar/50'"
            data-testid="sse-event-log-item"
          >
            <div class="flex items-center justify-between gap-2">
              <span class="font-mono font-semibold text-fg">
                {{ evt.eventType }}
                <template v-if="evt.newState"> · {{ evt.oldState ? `${evt.oldState} -> ${evt.newState}` : evt.newState }}</template>
              </span>
              <span class="shrink-0 font-mono text-[10px] tabular-nums text-fg-subtle">{{ formatTime(evt.timestamp) }}</span>
            </div>
            <div v-if="evt.errorMessage" class="text-ng-soft-fg break-all">{{ evt.errorMessage }}</div>
            <div v-if="evt.isSnapshot" class="text-[10px] text-fg-subtle">连接初始快照</div>
          </div>
        </div>
      </template>
    </div>
  </aside>
</template>
