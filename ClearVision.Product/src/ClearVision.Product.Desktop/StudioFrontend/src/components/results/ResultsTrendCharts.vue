<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { use } from 'echarts/core';
import { CanvasRenderer } from 'echarts/renderers';
import { BarChart, LineChart } from 'echarts/charts';
import {
  DataZoomComponent,
  GridComponent,
  LegendComponent,
  MarkLineComponent,
  TooltipComponent,
} from 'echarts/components';
import VChart from 'vue-echarts';
import 'vue-echarts/style.css';
import { BarChart3, TrendingUp } from 'lucide-vue-next';
import {
  buildDefectChartOption,
  buildTrendChartOption,
  readChartThemePalette,
  type ChartThemePalette,
} from '@/lib/resultsChartOptions';
import type {
  DefectDistributionItem,
  ResultsDataSource,
  ResultsStatisticsSummary,
  TrendPointItem,
} from '@/types/results';

use([
  CanvasRenderer,
  LineChart,
  BarChart,
  GridComponent,
  TooltipComponent,
  LegendComponent,
  DataZoomComponent,
  MarkLineComponent,
]);

const props = defineProps<{
  source: ResultsDataSource;
  statistics: ResultsStatisticsSummary;
  trendPoints: TrendPointItem[];
  defectDistribution: DefectDistributionItem[];
  loading: boolean;
}>();

const GAUGE_ARC_LEN = 125.66; // 半圆弧 r=40, π*r ≈ 125.66

const themePalette = ref<ChartThemePalette>(readChartThemePalette());
const prefersReducedMotion = ref(false);

function refreshThemePalette(): void {
  themePalette.value = readChartThemePalette();
}

onMounted(() => {
  refreshThemePalette();
  if (typeof window !== 'undefined' && typeof window.matchMedia === 'function') {
    prefersReducedMotion.value = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  }
  window.addEventListener('cv:theme-changed', refreshThemePalette);
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:theme-changed', refreshThemePalette);
});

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

const trendOption = computed(() =>
  buildTrendChartOption(props.trendPoints, themePalette.value, prefersReducedMotion.value)
);

const defectOption = computed(() =>
  buildDefectChartOption(
    props.defectDistribution,
    props.source,
    themePalette.value,
    prefersReducedMotion.value
  )
);

const topDefectCount = computed(() => Math.min(8, props.defectDistribution.length));
</script>

<template>
  <section class="grid grid-cols-1 gap-3 xl:grid-cols-12" data-testid="results-trend-charts">
    <!-- 左：ECharts 良率趋势与检测量双轴组合图 -->
    <div class="xl:col-span-7 rounded-lg border border-border bg-surface p-3.5 cv-shadow-card flex flex-col">
      <div class="flex items-center justify-between gap-3 mb-2">
        <div class="flex items-center gap-2 min-w-0">
          <TrendingUp class="size-4 text-ok shrink-0" />
          <div>
            <h2 class="text-sm font-semibold text-fg">良率趋势与检测量</h2>
            <p class="text-xs text-fg-subtle">
              折线：有效判定良率（%，虚线为 95% 基准） · 柱体：时间桶检测总数
            </p>
          </div>
        </div>

        <!-- 轻量半圆弧良率指示器 -->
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

      <div class="relative flex-1 min-h-[256px] rounded-md border border-border/70 bg-toolbar/40 p-2">
        <div
          v-if="loading && trendPoints.length === 0"
          class="flex h-[252px] flex-col justify-end gap-3 p-4"
        >
          <div class="h-36 w-full rounded-md cv-skeleton" />
          <div class="flex justify-between gap-4">
            <div v-for="i in 5" :key="i" class="h-3 w-16 rounded cv-skeleton" />
          </div>
        </div>

        <div
          v-else-if="trendPoints.length === 0"
          class="grid h-[252px] place-items-center text-[13px] text-fg-subtle"
          data-testid="trend-chart-empty"
        >
          当前时间窗暂无趋势数据点
        </div>

        <div v-else class="h-[252px] w-full" data-testid="trend-chart-canvas">
          <VChart
            :option="trendOption"
            autoresize
            aria-label="良率趋势与检测量图"
          />
        </div>
      </div>
    </div>

    <!-- 右：ECharts 缺陷类型 / 诊断码 Top 8 水平分布图 -->
    <div class="xl:col-span-5 rounded-lg border border-border bg-surface p-3.5 cv-shadow-card flex flex-col">
      <div class="flex items-center justify-between gap-2 mb-2">
        <div class="flex items-center gap-2">
          <BarChart3 class="size-4 text-brand shrink-0" />
          <div>
            <h2 class="text-sm font-semibold text-fg">
              {{ source === 'project' ? '缺陷类型分布' : '诊断码分布' }}
            </h2>
            <p class="text-xs text-fg-subtle">
              Top {{ topDefectCount }} 分布统计（悬停查看完整名称与占比）
            </p>
          </div>
        </div>
      </div>

      <div class="flex-1 min-h-[256px] rounded-md border border-border/70 bg-toolbar/40 p-2 flex flex-col justify-center">
        <div
          v-if="loading && defectDistribution.length === 0"
          class="space-y-3 px-3 py-2"
        >
          <div v-for="i in 5" :key="i" class="h-4 w-full rounded cv-skeleton" />
        </div>

        <div
          v-else-if="defectDistribution.length === 0"
          class="grid h-[252px] place-items-center text-[13px] text-fg-subtle"
          data-testid="defect-chart-empty"
        >
          {{ source === 'project' ? '当前窗口内无缺陷记录' : '当前窗口内无诊断码记录' }}
        </div>

        <div v-else class="h-[252px] w-full" data-testid="defect-chart-bars">
          <VChart
            :option="defectOption"
            autoresize
            :aria-label="source === 'project' ? '缺陷类型分布图' : '诊断码分布图'"
          />
        </div>
      </div>
    </div>
  </section>
</template>
