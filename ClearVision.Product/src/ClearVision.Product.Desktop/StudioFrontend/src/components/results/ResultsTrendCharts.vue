<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref } from 'vue';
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
import { BarChart3, ChevronDown, TrendingUp } from 'lucide-vue-next';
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

const chartsExpanded = ref(true);
const themePalette = ref<ChartThemePalette>(readChartThemePalette());
const prefersReducedMotion = ref(false);
let themeRefreshRaf: number | null = null;

function refreshThemePalette(): void {
  themePalette.value = readChartThemePalette();
}

function scheduleThemePaletteRefresh(): void {
  refreshThemePalette();
  void nextTick(() => {
    refreshThemePalette();
    if (typeof window === 'undefined' || typeof window.requestAnimationFrame !== 'function') return;
    if (themeRefreshRaf !== null) window.cancelAnimationFrame(themeRefreshRaf);
    themeRefreshRaf = window.requestAnimationFrame(() => {
      themeRefreshRaf = null;
      refreshThemePalette();
    });
  });
}

onMounted(() => {
  scheduleThemePaletteRefresh();
  if (typeof window !== 'undefined' && typeof window.matchMedia === 'function') {
    prefersReducedMotion.value = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  }
  window.addEventListener('cv:theme-changed', scheduleThemePaletteRefresh);
  window.addEventListener('cv:ui-style-changed', scheduleThemePaletteRefresh);
});

onBeforeUnmount(() => {
  if (themeRefreshRaf !== null && typeof window !== 'undefined' && typeof window.cancelAnimationFrame === 'function') {
    window.cancelAnimationFrame(themeRefreshRaf);
    themeRefreshRaf = null;
  }
  window.removeEventListener('cv:theme-changed', scheduleThemePaletteRefresh);
  window.removeEventListener('cv:ui-style-changed', scheduleThemePaletteRefresh);
});

const hasAnyChartData = computed(
  () => props.trendPoints.length > 0 || props.defectDistribution.length > 0
);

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

const yieldRateText = computed(() => {
  if (props.statistics.validDecisions <= 0) return '--';
  return `${(Math.max(0, Math.min(1, props.statistics.yieldRate || 0)) * 100).toFixed(1)}%`;
});

const topDefectCount = computed(() => Math.min(8, props.defectDistribution.length));
</script>

<template>
  <section
    class="rounded-xl border border-border bg-surface cv-shadow-card overflow-hidden"
    data-testid="results-trend-charts"
  >
    <!-- Quiet header with smooth accordion toggle -->
    <button
      type="button"
      class="flex w-full cursor-pointer items-center justify-between gap-2 px-4 py-2.5 text-left transition-colors hover:bg-toolbar/45"
      :aria-expanded="chartsExpanded"
      data-testid="btn-toggle-results-charts"
      @click="chartsExpanded = !chartsExpanded"
    >
      <span class="flex items-center gap-2 text-xs font-semibold text-fg">
        <TrendingUp class="size-3.5 text-action" />
        <span>趋势与分布</span>
        <span v-if="!hasAnyChartData && !loading" class="font-normal text-fg-subtle">
          · 当前窗口暂无图表数据
        </span>
      </span>
      <ChevronDown
        class="size-4 text-fg-subtle transition-transform duration-200 ease-out"
        :class="chartsExpanded && 'rotate-180'"
      />
    </button>

    <div class="cv-ai-collapse" :data-open="chartsExpanded">
      <div class="cv-ai-collapse-inner">
        <div
          class="grid grid-cols-1 divide-y divide-border/70 border-t border-border/70 xl:grid-cols-12 xl:divide-x xl:divide-y-0"
        >
          <!-- 左：良率趋势与检测量（无内层套框、无冗余半圆仪表） -->
          <div class="xl:col-span-7 px-4 py-3.5">
            <div class="mb-2 flex items-center justify-between gap-2">
              <h2 class="text-xs font-semibold text-fg-muted">良率趋势与检测量</h2>
              <span class="flex items-center gap-1.5 text-[11px] text-fg-subtle tabular-nums">
                <span v-if="trendPoints.length > 0">虚线为 95% 基准</span>
                <template v-if="statistics.validDecisions > 0">
                  <span v-if="trendPoints.length > 0" aria-hidden="true">·</span>
                  <span>良率</span>
                  <span
                    data-testid="chart-yield-rate"
                    class="font-mono font-semibold text-fg-muted"
                  >{{ yieldRateText }}</span>
                </template>
              </span>
            </div>

            <div
              v-if="loading && trendPoints.length === 0"
              class="flex h-[220px] flex-col justify-end gap-3 px-2 pb-2"
            >
              <div class="h-32 w-full rounded-md cv-skeleton" />
              <div class="flex justify-between gap-4">
                <div v-for="i in 5" :key="i" class="h-2.5 w-14 rounded cv-skeleton" />
              </div>
            </div>

            <div
              v-else-if="trendPoints.length === 0"
              class="grid h-[96px] place-items-center text-xs text-fg-subtle"
              data-testid="trend-chart-empty"
            >
              当前时间窗暂无趋势数据点
            </div>

            <div v-else class="h-[244px] w-full" data-testid="trend-chart-canvas">
              <VChart :option="trendOption" autoresize aria-label="良率趋势与检测量图" />
            </div>
          </div>

          <!-- 右：缺陷类型 / 诊断码 Top 8（无内层套框） -->
          <div class="xl:col-span-5 px-4 py-3.5">
            <div class="mb-2 flex items-center justify-between gap-2">
              <h2 class="inline-flex items-center gap-1.5 text-xs font-semibold text-fg-muted">
                <BarChart3 class="size-3.5 text-action" />
                <span>{{ source === 'project' ? '缺陷类型分布' : '诊断码分布' }}</span>
              </h2>
              <span v-if="topDefectCount > 0" class="font-mono text-[11px] text-fg-subtle tabular-nums">
                Top {{ topDefectCount }}
              </span>
            </div>

            <div
              v-if="loading && defectDistribution.length === 0"
              class="space-y-3 py-4"
            >
              <div v-for="i in 4" :key="i" class="h-3.5 w-full rounded cv-skeleton" />
            </div>

            <div
              v-else-if="defectDistribution.length === 0"
              class="grid h-[96px] place-items-center text-xs text-fg-subtle"
              data-testid="defect-chart-empty"
            >
              {{ source === 'project' ? '当前窗口内无缺陷记录' : '当前窗口内无诊断码记录' }}
            </div>

            <div v-else class="h-[244px] w-full" data-testid="defect-chart-bars">
              <VChart
                :option="defectOption"
                autoresize
                :aria-label="source === 'project' ? '缺陷类型分布图' : '诊断码分布图'"
              />
            </div>
          </div>
        </div>
      </div>
    </div>
  </section>
</template>
