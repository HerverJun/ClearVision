<script setup lang="ts">
import { computed, ref } from 'vue';
import { TrendingUp, BarChart3 } from 'lucide-vue-next';
import type {
  DefectDistributionItem,
  ResultsDataSource,
  ResultsStatisticsSummary,
  TrendPointItem,
} from '@/types/results';

const props = defineProps<{
  source: ResultsDataSource;
  statistics: ResultsStatisticsSummary;
  trendPoints: TrendPointItem[];
  defectDistribution: DefectDistributionItem[];
  loading: boolean;
}>();

const hoveredTrendIdx = ref<number | null>(null);
const hoveredDefectIdx = ref<number | null>(null);

const CHART_W = 720;
const CHART_H = 250;
const PAD = { top: 20, right: 24, bottom: 38, left: 48 };
const PLOT_W = CHART_W - PAD.left - PAD.right;
const PLOT_H = CHART_H - PAD.top - PAD.bottom;

const GAUGE_ARC_LEN = 125.66; // 半圆弧 r=40, π*r ≈ 125.66

const gaugeState = computed(() => {
  const valid = props.statistics.validDecisions;
  const rate = Math.max(0, Math.min(1, props.statistics.yieldRate || 0));
  if (valid <= 0) {
    return {
      text: '--',
      grade: '暂无有效判定',
      color: 'var(--cv-fg-subtle)',
      offset: GAUGE_ARC_LEN,
    };
  }
  const pct = (rate * 100).toFixed(1) + '%';
  const grade = rate >= 0.95 ? '优秀' : rate >= 0.85 ? '良好' : rate >= 0.7 ? '预警' : '严重';
  const color = rate >= 0.95 ? 'var(--cv-ok)' : rate >= 0.7 ? 'var(--cv-warn)' : 'var(--cv-ng)';
  return { text: pct, grade, color, offset: GAUGE_ARC_LEN * (1 - rate) };
});

function formatShortTime(iso: string): string {
  if (!iso) return '--';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso.slice(0, 16);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

const maxVolume = computed(() => Math.max(1, ...props.trendPoints.map((p) => p.totalCount)));

const plottedPoints = computed(() => {
  const pts = props.trendPoints;
  if (!pts.length) return [];
  const stepX = pts.length > 1 ? PLOT_W / (pts.length - 1) : 0;
  const barW = Math.min(28, Math.max(6, (PLOT_W / Math.max(pts.length, 1)) * 0.56));
  return pts.map((p, i) => {
    const x = pts.length > 1 ? PAD.left + i * stepX : PAD.left + PLOT_W / 2;
    const hasValidYield = p.totalCount > 0 && (p.okCount + p.ngCount > 0 || p.yieldRate > 0);
    const rate = hasValidYield ? Math.max(0, Math.min(1, p.yieldRate || 0)) : 0;
    const y = PAD.top + PLOT_H * (1 - rate);
    const barH = (p.totalCount / maxVolume.value) * (PLOT_H * 0.75);
    const dotColor = rate >= 0.95 ? 'var(--cv-ok)' : rate >= 0.8 ? 'var(--cv-warn)' : 'var(--cv-ng)';
    return {
      ...p,
      idx: i,
      x,
      y,
      barW,
      barH,
      barY: PAD.top + PLOT_H - barH,
      hasValidYield,
      dotColor,
      shortTime: formatShortTime(p.timestamp),
    };
  });
});

const validSegments = computed(() => {
  const segments: Array<typeof plottedPoints.value> = [];
  let current: typeof plottedPoints.value = [];
  for (const pt of plottedPoints.value) {
    if (pt.hasValidYield) {
      current.push(pt);
    } else if (current.length > 0) {
      segments.push(current);
      current = [];
    }
  }
  if (current.length > 0) segments.push(current);
  return segments;
});

const trendLinePath = computed(() =>
  validSegments.value
    .filter((seg) => seg.length >= 2)
    .map((seg) =>
      seg.map((p, i) => `${i === 0 ? 'M' : 'L'} ${p.x.toFixed(1)} ${p.y.toFixed(1)}`).join(' ')
    )
    .join(' ')
);

const trendAreaPath = computed(() => {
  const baseY = (PAD.top + PLOT_H).toFixed(1);
  return validSegments.value
    .filter((seg) => seg.length >= 2)
    .map((seg) => {
      const line = seg
        .map((p, i) => `${i === 0 ? 'M' : 'L'} ${p.x.toFixed(1)} ${p.y.toFixed(1)}`)
        .join(' ');
      return `${line} L ${seg[seg.length - 1]!.x.toFixed(1)} ${baseY} L ${seg[0]!.x.toFixed(1)} ${baseY} Z`;
    })
    .join(' ');
});

const xTicks = computed(() => {
  const pts = plottedPoints.value;
  if (pts.length <= 6) return pts;
  const step = Math.ceil((pts.length - 1) / 5);
  return pts.filter((_, idx) => idx === 0 || idx === pts.length - 1 || idx % step === 0);
});

const activeTrendPoint = computed(() =>
  hoveredTrendIdx.value !== null ? plottedPoints.value[hoveredTrendIdx.value] ?? null : null
);

const tooltipStyle = computed(() => {
  const p = activeTrendPoint.value;
  if (!p) return {};
  const leftPct = Math.min(78, Math.max(4, (p.x / CHART_W) * 100));
  return { left: `${leftPct}%` };
});

const BAR_PALETTE = [
  'var(--cv-ng)',
  'var(--cv-warn)',
  'var(--cv-brand)',
  'var(--cv-info)',
  'var(--cv-ok)',
];

const topDefects = computed(() => {
  const items = props.defectDistribution.slice(0, 8);
  const maxCount = Math.max(1, ...items.map((i) => i.count));
  return items.map((item, idx) => ({
    ...item,
    idx,
    ratio: Math.max(0.03, item.count / maxCount),
    color: BAR_PALETTE[idx % BAR_PALETTE.length]!,
  }));
});

const activeDefect = computed(() =>
  hoveredDefectIdx.value !== null ? topDefects.value[hoveredDefectIdx.value] ?? null : null
);
</script>

<template>
  <section class="grid grid-cols-1 gap-3 xl:grid-cols-12" data-testid="results-trend-charts">
    <!-- 左：纯 SVG 响应式良率趋势与检测量组合图 -->
    <div class="xl:col-span-7 rounded-lg border border-border bg-surface p-3.5 cv-shadow-card flex flex-col">
      <div class="flex items-center justify-between gap-3 mb-2">
        <div class="flex items-center gap-2 min-w-0">
          <TrendingUp class="size-4 text-ok shrink-0" />
          <div>
            <h2 class="text-sm font-semibold text-fg">良率趋势与检测量</h2>
            <p class="text-xs text-fg-subtle">
              折线：有效判定良率（%） · 柱体：时间桶检测总数
            </p>
          </div>
        </div>

        <!-- 半圆弧良率指示器（参照旧版 renderYieldChart） -->
        <div class="flex items-center gap-2.5 shrink-0 rounded-md border border-border bg-toolbar px-3 py-1.5">
          <svg viewBox="0 0 100 56" class="h-10 w-18 overflow-visible" aria-hidden="true">
            <path
              d="M 10 50 A 40 40 0 0 1 90 50"
              fill="none"
              stroke="var(--cv-border-strong)"
              stroke-width="8"
              stroke-linecap="round"
            />
            <path
              d="M 10 50 A 40 40 0 0 1 90 50"
              fill="none"
              :stroke="gaugeState.color"
              stroke-width="8"
              stroke-linecap="round"
              :stroke-dasharray="GAUGE_ARC_LEN"
              :stroke-dashoffset="gaugeState.offset"
              style="transition: stroke-dashoffset 320ms ease"
            />
          </svg>
          <div class="leading-tight tabular-nums">
            <div class="text-sm font-bold text-fg" data-testid="chart-yield-rate">{{ gaugeState.text }}</div>
            <div class="text-xs text-fg-subtle">{{ gaugeState.grade }}</div>
          </div>
        </div>
      </div>

      <div
        class="relative flex-1 min-h-[250px] rounded-md border border-border/70 bg-toolbar/40 p-2"
        @mouseleave="hoveredTrendIdx = null"
      >
        <div
          v-if="loading && trendPoints.length === 0"
          class="flex h-[250px] flex-col justify-end gap-3 p-4"
        >
          <div class="h-36 w-full rounded-md cv-skeleton" />
          <div class="flex justify-between gap-4">
            <div v-for="i in 5" :key="i" class="h-3 w-16 rounded cv-skeleton" />
          </div>
        </div>

        <div
          v-else-if="trendPoints.length === 0"
          class="grid h-[250px] place-items-center text-[13px] text-fg-subtle"
          data-testid="trend-chart-empty"
        >
          当前时间窗暂无趋势数据点
        </div>

        <template v-else>
          <svg
            :viewBox="`0 0 ${CHART_W} ${CHART_H}`"
            class="h-[250px] w-full select-none"
            role="img"
            aria-label="良率趋势与检测量图"
            data-testid="trend-chart-svg"
          >
            <defs>
              <linearGradient id="cv-yield-area-grad" x1="0" y1="0" x2="0" y2="1">
                <stop offset="0%" stop-color="var(--cv-ok)" stop-opacity="0.22" />
                <stop offset="100%" stop-color="var(--cv-ok)" stop-opacity="0.01" />
              </linearGradient>
            </defs>

            <!-- Y 轴网格与百分比刻度 -->
            <g v-for="pct in [0, 25, 50, 75, 100]" :key="pct">
              <line
                :x1="PAD.left"
                :x2="CHART_W - PAD.right"
                :y1="PAD.top + PLOT_H * (1 - pct / 100)"
                :y2="PAD.top + PLOT_H * (1 - pct / 100)"
                stroke="var(--cv-border)"
                stroke-dasharray="3 3"
                stroke-width="1"
              />
              <text
                :x="PAD.left - 6"
                :y="PAD.top + PLOT_H * (1 - pct / 100) + 4"
                text-anchor="end"
                fill="var(--cv-fg-subtle)"
                font-size="12"
              >
                {{ pct }}%
              </text>
            </g>

            <!-- 检测量柱体 -->
            <rect
              v-for="p in plottedPoints"
              :key="`bar-${p.idx}`"
              :x="p.x - p.barW / 2"
              :y="p.barY"
              :width="p.barW"
              :height="Math.max(0, p.barH)"
              rx="2"
              fill="var(--cv-info-soft)"
              stroke="var(--cv-info)"
              stroke-opacity="0.45"
              stroke-width="1"
            />

            <!-- 良率面积与折线 -->
            <path v-if="trendAreaPath" :d="trendAreaPath" fill="url(#cv-yield-area-grad)" />
            <path
              v-if="trendLinePath"
              :d="trendLinePath"
              fill="none"
              stroke="var(--cv-ok)"
              stroke-width="2"
              stroke-linejoin="round"
              stroke-linecap="round"
            />

            <!-- 悬浮参考线 -->
            <line
              v-if="activeTrendPoint"
              :x1="activeTrendPoint.x"
              :x2="activeTrendPoint.x"
              :y1="PAD.top"
              :y2="PAD.top + PLOT_H"
              stroke="var(--cv-border-strong)"
              stroke-dasharray="2 2"
              stroke-width="1"
            />

            <!-- 数据节点与交互热区（空时间桶不画误导性 0% 红点） -->
            <g v-for="p in plottedPoints" :key="`pt-${p.idx}`">
              <circle
                v-if="p.hasValidYield"
                :cx="p.x"
                :cy="p.y"
                :r="hoveredTrendIdx === p.idx ? 5 : 3.4"
                :fill="p.dotColor"
                stroke="var(--cv-surface)"
                stroke-width="1.5"
                data-testid="trend-valid-dot"
              />
              <rect
                :x="p.x - Math.max(12, p.barW / 2 + 4)"
                :y="PAD.top"
                :width="Math.max(24, p.barW + 8)"
                :height="PLOT_H"
                fill="transparent"
                class="cursor-pointer"
                tabindex="0"
                @mouseenter="hoveredTrendIdx = p.idx"
                @focus="hoveredTrendIdx = p.idx"
                @blur="hoveredTrendIdx = null"
              />
            </g>

            <!-- X 轴刻度 -->
            <text
              v-for="tick in xTicks"
              :key="`x-${tick.idx}`"
              :x="tick.x"
              :y="CHART_H - 12"
              text-anchor="middle"
              fill="var(--cv-fg-subtle)"
              font-size="12"
            >
              {{ tick.shortTime }}
            </text>
          </svg>

          <!-- 悬浮 Tooltip -->
          <div
            v-if="activeTrendPoint"
            :style="tooltipStyle"
            class="pointer-events-none absolute top-2 z-20 w-52 rounded-md border border-border-strong bg-surface/95 px-3 py-2.5 text-xs cv-shadow-float tabular-nums"
          >
            <div class="font-semibold text-fg mb-1">{{ activeTrendPoint.shortTime }}</div>
            <div class="grid grid-cols-2 gap-x-2 gap-y-0.5 text-fg-muted">
              <span>总检测数</span>
              <span class="text-right font-medium text-fg">{{ activeTrendPoint.totalCount }}</span>
              <span>良率</span>
              <span
                class="text-right font-semibold"
                :class="activeTrendPoint.hasValidYield ? 'text-ok-soft-fg' : 'text-fg-subtle'"
              >
                {{ activeTrendPoint.hasValidYield ? `${(activeTrendPoint.yieldRate * 100).toFixed(1)}%` : '--' }}
              </span>
              <span>OK / NG</span>
              <span class="text-right">
                <span class="text-ok-soft-fg">{{ activeTrendPoint.okCount }}</span>
                /
                <span class="text-ng-soft-fg">{{ activeTrendPoint.ngCount }}</span>
              </span>
              <span>失败 / 缺陷</span>
              <span class="text-right text-fg">{{ activeTrendPoint.failureCount }} / {{ activeTrendPoint.defectCount }}</span>
            </div>
          </div>
        </template>
      </div>
    </div>

    <!-- 右：纯 SVG 缺陷类型 / 诊断码分布水平条图 -->
    <div class="xl:col-span-5 rounded-lg border border-border bg-surface p-3.5 cv-shadow-card flex flex-col">
      <div class="flex items-center justify-between gap-2 mb-2">
        <div class="flex items-center gap-2">
          <BarChart3 class="size-4 text-brand shrink-0" />
          <div>
            <h2 class="text-sm font-semibold text-fg">
              {{ source === 'project' ? '缺陷类型分布' : '诊断码分布' }}
            </h2>
            <p class="text-xs text-fg-subtle">
              Top {{ Math.min(8, defectDistribution.length) }} 分布占比（纯 SVG）
            </p>
          </div>
        </div>
        <span
          v-if="activeDefect"
          class="rounded border border-border bg-toolbar px-2 py-0.5 text-xs text-fg tabular-nums truncate max-w-[220px]"
        >
          {{ activeDefect.label }}：{{ activeDefect.count }} ({{ activeDefect.percentage.toFixed(1) }}%)
        </span>
      </div>

      <div
        class="flex-1 min-h-[250px] rounded-md border border-border/70 bg-toolbar/40 p-3 flex flex-col justify-center"
        @mouseleave="hoveredDefectIdx = null"
      >
        <div
          v-if="loading && topDefects.length === 0"
          class="space-y-3 px-2"
        >
          <div v-for="i in 5" :key="i" class="h-4 w-full rounded cv-skeleton" />
        </div>

        <div
          v-else-if="topDefects.length === 0"
          class="text-center text-[13px] text-fg-subtle"
          data-testid="defect-chart-empty"
        >
          {{ source === 'project' ? '当前窗口内无缺陷记录' : '当前窗口内无诊断码记录' }}
        </div>

        <div v-else class="grid gap-2.5" data-testid="defect-chart-bars">
          <div
            v-for="item in topDefects"
            :key="item.label"
            class="grid grid-cols-[minmax(90px,130px)_1fr_88px] items-center gap-2.5 rounded px-1.5 py-1 transition-colors cursor-default"
            :class="hoveredDefectIdx === item.idx ? 'bg-surface-hover' : ''"
            @mouseenter="hoveredDefectIdx = item.idx"
          >
            <span class="truncate text-[13px] text-fg" :title="item.label">{{ item.label }}</span>
            <svg viewBox="0 0 200 12" class="h-3.5 w-full" preserveAspectRatio="none" aria-hidden="true">
              <rect x="0" y="1" width="200" height="10" rx="3" fill="var(--cv-surface-2)" />
              <rect
                x="0"
                y="1"
                :width="Math.max(4, item.ratio * 200)"
                height="10"
                rx="3"
                :fill="item.color"
              />
            </svg>
            <span class="text-right text-xs text-fg-muted tabular-nums">
              <strong class="font-semibold text-fg">{{ item.count }}</strong>
              ({{ item.percentage.toFixed(0) }}%)
            </span>
          </div>
        </div>
      </div>
    </div>
  </section>
</template>
