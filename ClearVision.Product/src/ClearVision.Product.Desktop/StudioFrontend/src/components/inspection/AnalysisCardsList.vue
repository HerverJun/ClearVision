<script setup lang="ts">
import { computed, ref } from 'vue';
import { Activity, AlertCircle, CheckCircle2, Clock, History, Layers, XCircle } from 'lucide-vue-next';
import {
  normalizeCanonicalOutcome,
  type CanonicalStatistics,
} from '@/engine/features/inspection/canonicalOutcome.mjs';
import {
  buildResultCardsFromOutputData,
  inferPortDataType,
  normalizeAnalysisCard,
  summarizeResultField,
  type ResultCard,
} from '@/engine/features/results/portDataTypeRenderer.mjs';
import { formatDurationMs } from '@/lib/utils';
import UiTabs, { type UiTabItem } from '@/components/ui/UiTabs.vue';
import {
  resolveProtectionStopOutputMeta,
  translateInspectionStatus,
  type InspectionEventLogItem,
  type InspectionResultRecord,
} from '@/types/inspection';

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

const sectionTabs = computed<UiTabItem[]>(() => [
  { value: 'analysis', label: '输出卡片', icon: Layers, testId: 'tab-analysis' },
  { value: 'recent', label: '最近', count: props.recentResults.length, icon: History, testId: 'tab-recent' },
  { value: 'events', label: '状态日志', count: props.eventLogs.length, icon: Activity, testId: 'tab-events' },
]);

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
      return 'border-transparent bg-ok-soft text-ok-soft-fg';
    case 'ng':
    case 'error':
    case 'invalid':
      return 'border-transparent bg-ng-soft text-ng-soft-fg';
    case 'warning':
      return 'border-transparent bg-warn-soft text-warn-soft-fg';
    default:
      return 'border-transparent bg-toolbar text-fg-muted';
  }
}

function cardStatusClass(status?: string): string {
  const s = String(status ?? '').trim().toLowerCase();
  if (s === 'ok' || s === 'pass' || s === 'passed') return 'border-transparent bg-ok-soft text-ok-soft-fg';
  if (s === 'ng' || s === 'error' || s === 'failed') return 'border-transparent bg-ng-soft text-ng-soft-fg';
  return 'border-transparent bg-action-soft text-action-soft-fg';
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

function getStopOutputMeta(evt: InspectionEventLogItem) {
  return resolveProtectionStopOutputMeta(evt.protectionStopOutputStatus, evt.protectionStopOutputMessage);
}
</script>

<template>
  <aside
    class="flex h-full min-h-0 flex-col overflow-hidden bg-bg"
    data-testid="analysis-cards-list"
  >
    <!-- Session Statistics Strip (unified hairline divide-x) -->
    <div class="grid shrink-0 grid-cols-[repeat(3,minmax(0,0.85fr))_minmax(0,1.45fr)] divide-x divide-[var(--cv-hairline)] border-b border-[var(--cv-hairline)] text-center tabular-nums">
      <div class="min-w-0 px-1 py-2.5" :title="`总数: ${stats.total}`">
        <div class="truncate text-[11px] text-fg-subtle">总数</div>
        <div class="mt-0.5 truncate font-sans text-[15px] font-semibold tracking-[-0.02em] leading-tight text-fg tabular-nums">{{ stats.total }}</div>
      </div>
      <div class="min-w-0 px-1 py-2.5" :title="`OK: ${stats.ok}`">
        <div class="truncate text-[11px] text-fg-subtle">OK</div>
        <div class="mt-0.5 truncate font-sans text-[15px] font-semibold tracking-[-0.02em] leading-tight text-ok-soft-fg tabular-nums">{{ stats.ok }}</div>
      </div>
      <div class="min-w-0 px-1 py-2.5" :title="`NG: ${stats.ng}`">
        <div class="truncate text-[11px] text-fg-subtle">NG</div>
        <div class="mt-0.5 truncate font-sans text-[15px] font-semibold tracking-[-0.02em] leading-tight text-ng-soft-fg tabular-nums">{{ stats.ng }}</div>
      </div>
      <div class="min-w-0 px-1 py-2.5" :title="`良率: ${yieldPercentText}`">
        <div class="truncate text-[11px] text-fg-subtle">良率</div>
        <div class="mt-0.5 truncate font-sans text-[15px] font-semibold tracking-[-0.02em] leading-tight text-fg tabular-nums">{{ yieldPercentText }}</div>
      </div>
    </div>

    <!-- Current Result Outcome Summary -->
    <div class="shrink-0 border-b border-[var(--cv-hairline)] px-3.5 py-3">
      <div v-if="result && currentOutcome" class="space-y-2.5">
        <div class="flex items-center justify-between gap-2">
          <span
            class="inline-flex items-center gap-1.5 rounded-full border border-transparent px-3.5 py-1.5 text-base font-semibold tracking-tight"
            :class="toneBadgeClass(currentOutcome.tone)"
            data-testid="result-outcome-badge"
          >
            <CheckCircle2 v-if="currentOutcome.category === 'ok'" class="size-4.5" />
            <XCircle v-else-if="currentOutcome.category === 'ng' || currentOutcome.category === 'failed'" class="size-4.5" />
            <AlertCircle v-else class="size-4.5" />
            {{ currentOutcome.label }}
          </span>
          <div class="flex items-center gap-2 font-mono text-xs tabular-nums text-fg-muted">
            <span class="inline-flex items-center gap-1">
              <Clock class="size-3.5 text-fg-subtle" />
              {{ formatDurationMs(result.processingTimeMs) }}
            </span>
            <span>{{ formatTime(result.timestamp) }}</span>
          </div>
        </div>

        <div class="flex flex-wrap items-center gap-1.5 text-xs text-fg-muted">
          <span class="inline-flex items-center gap-1 rounded-full bg-toolbar px-2.5 py-0.5 tabular-nums">
            缺陷 <strong class="font-mono text-fg">{{ result.defectCount }}</strong>
          </span>
          <span v-if="result.decisionSource" class="rounded-full bg-toolbar px-2.5 py-0.5">
            判定源: {{ result.decisionSource }}
          </span>
          <span v-if="result.reasonCode" class="rounded-full bg-toolbar px-2.5 py-0.5 font-mono">
            {{ result.reasonCode }}
          </span>
        </div>

        <div
          v-if="result.errorMessage"
          class="rounded-xl bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg break-all"
        >
          {{ result.errorMessage }}
        </div>
      </div>

      <div v-else class="py-3 text-center text-[13px] text-fg-subtle">
        等待检测结果，运行后展示判定与分析卡片
      </div>
    </div>

    <!-- Section Tabs (Apple Capsule Segmented Control) -->
    <div class="shrink-0 border-b border-[var(--cv-hairline)] px-2.5 py-2">
      <UiTabs
        :model-value="activeTab"
        :items="sectionTabs"
        variant="segmented"
        aria-label="结果分析视图"
        full-width
        list-class="text-xs"
        @update:model-value="(v) => (activeTab = v as 'analysis' | 'recent' | 'events')"
      />
    </div>

    <!-- Scrollable Tab Content -->
    <div class="flex-1 min-h-0 overflow-y-auto p-3 space-y-2.5">
      <!-- Tab 1: Defects + Analysis Cards -->
      <template v-if="activeTab === 'analysis'">
        <div v-if="result && result.defects.length > 0" class="rounded-xl bg-ng-soft/55 p-3 space-y-1.5">
          <div class="flex items-center justify-between text-xs font-semibold text-ng-soft-fg">
            <span>检出缺陷 ({{ result.defects.length }})</span>
          </div>
          <div class="divide-y divide-[var(--cv-hairline)]">
            <div v-for="defect in result.defects.slice(0, 12)" :key="defect.id" class="py-1.5 text-xs space-y-0.5">
              <div class="flex items-center justify-between gap-2">
                <span class="font-semibold text-fg">{{ defect.type }}</span>
                <span class="font-mono tabular-nums text-fg-muted">{{ formatConfidence(defect.confidenceScore) }}</span>
              </div>
              <div class="font-mono text-xs text-fg-subtle tabular-nums">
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
            class="rounded-xl bg-toolbar/55 overflow-hidden"
            data-testid="analysis-card-item"
          >
            <div class="flex items-center justify-between gap-2 border-b border-[var(--cv-hairline)] px-3.5 py-2.5">
              <span class="truncate text-[13px] font-semibold text-fg">{{ card.title }}</span>
              <span
                class="shrink-0 rounded-full border px-2 py-0.5 text-[11px] font-medium"
                :class="cardStatusClass(card.status)"
              >
                {{ card.status || 'INFO' }}
              </span>
            </div>
            <div class="divide-y divide-[var(--cv-hairline)] px-3.5 py-1">
              <div
                v-for="field in card.fields.slice(0, 16)"
                :key="field.key"
                class="flex items-start justify-between gap-2 py-1.5 text-[13px]"
              >
                <span class="text-fg-muted shrink-0" :title="`${field.key} (${inferPortDataType(field.key, field.value, field.dataType)})`">
                  {{ field.label || field.key }}
                </span>
                <span class="font-mono font-medium tabular-nums text-fg text-right break-all">
                  {{ summarizeResultField(field) }}
                </span>
              </div>
              <div v-if="card.fields.length === 0" class="py-1.5 text-xs text-fg-subtle">无字段</div>
              <div v-if="card.fields.length > 16" class="py-1 text-xs text-fg-subtle">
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
            class="flex w-full items-center justify-between gap-2 rounded-xl px-3 py-2.5 text-left transition-colors cursor-pointer"
            :class="result?.id && item.id === result.id ? 'bg-action-soft/65 ring-1 ring-action/35' : 'bg-toolbar/55 hover:bg-toolbar'"
            @click="item.id && emit('select-result', item.id)"
          >
            <div class="flex items-center gap-2 min-w-0">
              <span
                class="shrink-0 rounded-full border px-2 py-0.5 text-[11px] font-semibold"
                :class="toneBadgeClass(item.outcomeTone)"
              >
                {{ item.outcomeLabel }}
              </span>
              <div class="min-w-0">
                <div class="truncate font-mono text-xs text-fg">{{ formatTime(item.timestamp) }}</div>
                <div class="text-xs text-fg-subtle tabular-nums">
                  耗时 {{ formatDurationMs(item.processingTimeMs) }} · 缺陷 {{ item.defectCount }}
                </div>
              </div>
            </div>
          </button>
        </div>
      </template>

      <!-- Tab 3: Chinese Translated Runtime State & Fault Event Log -->
      <template v-else>
        <div v-if="eventLogs.length === 0" class="py-8 text-center text-xs text-fg-subtle">
          暂无状态或故障事件记录
        </div>
        <div v-else class="space-y-1.5" data-testid="sse-event-log-list">
          <div
            v-for="evt in eventLogs"
            :key="evt.id"
            class="rounded-xl px-3 py-2.5 text-xs space-y-1"
            :class="evt.eventType === 'faulted' || evt.newState === 'Faulted' ? 'bg-ng-soft/65' : 'bg-toolbar/55'"
            data-testid="sse-event-log-item"
          >
            <div class="flex items-center justify-between gap-2">
              <span class="font-medium text-fg">
                {{ evt.eventType === 'faulted' ? '运行故障' : '状态变更' }}
                <template v-if="evt.newState">
                  · {{ evt.oldState ? `${translateInspectionStatus(evt.oldState)} → ${translateInspectionStatus(evt.newState)}` : translateInspectionStatus(evt.newState) }}
                </template>
              </span>
              <span class="shrink-0 font-mono text-xs tabular-nums text-fg-subtle">{{ formatTime(evt.timestamp) }}</span>
            </div>
            <div v-if="evt.stopReasonMessage || evt.errorMessage" class="text-ng-soft-fg break-all">
              {{ evt.stopReasonMessage || evt.errorMessage }}
            </div>
            <div
              v-if="getStopOutputMeta(evt)"
              class="text-[11px] break-all"
              :class="getStopOutputMeta(evt)?.tone === 'danger' ? 'font-semibold text-ng' : 'text-fg-muted'"
              data-testid="sse-event-stop-output"
            >
              {{ getStopOutputMeta(evt)?.label }}：{{ getStopOutputMeta(evt)?.detail }}
            </div>
            <div v-if="evt.isSnapshot" class="text-xs text-fg-subtle">连接初始快照</div>
          </div>
        </div>
      </template>
    </div>
  </aside>
</template>
