<script setup lang="ts">
import { computed } from 'vue';
import { useAnimatedNumber } from '@/lib/useAnimatedNumber';
import type { ResultsStatisticsSummary } from '@/types/results';

const props = defineProps<{
  statistics: ResultsStatisticsSummary;
  loading: boolean;
}>();

const animTotal = useAnimatedNumber(() => props.statistics.total);
const animOk = useAnimatedNumber(() => props.statistics.ok);
const animNg = useAnimatedNumber(() => props.statistics.ng);
const animFailures = useAnimatedNumber(() => props.statistics.executionFailures);
const animInvalid = useAnimatedNumber(() => props.statistics.invalid + props.statistics.undetermined);
const animAvgTime = useAnimatedNumber(() => props.statistics.avgTime);
const animYieldPct = useAnimatedNumber(() =>
  props.statistics.validDecisions > 0 ? Math.max(0, Math.min(1, props.statistics.yieldRate)) * 100 : 0
);

const hasValidDecisions = computed(() => props.statistics.validDecisions > 0);
const yieldDisplay = computed(() => (hasValidDecisions.value ? `${animYieldPct.value.toFixed(1)}%` : '--'));
const yieldRatioPct = computed(() =>
  hasValidDecisions.value ? Math.max(0, Math.min(100, (props.statistics.yieldRate || 0) * 100)) : 0
);
const yieldBarClass = computed(() => {
  if (!hasValidDecisions.value) return 'bg-border-strong/50';
  const rate = props.statistics.yieldRate || 0;
  if (rate >= 0.95) return 'bg-ok';
  return rate >= 0.7 ? 'bg-warn' : 'bg-ng';
});

const okPct = computed(() => {
  const denom = Math.max(1, props.statistics.ok + props.statistics.ng);
  return props.statistics.ok + props.statistics.ng > 0 ? (props.statistics.ok / denom) * 100 : 0;
});
const ngPct = computed(() => {
  const denom = Math.max(1, props.statistics.ok + props.statistics.ng);
  return props.statistics.ok + props.statistics.ng > 0 ? (props.statistics.ng / denom) * 100 : 0;
});
</script>

<template>
  <section
    class="cv-panel-surface relative overflow-hidden rounded-xl border border-border bg-surface"
    data-testid="results-kpi-strip"
  >
    <div
      v-if="loading"
      aria-hidden="true"
      class="cv-results-loading-bar pointer-events-none absolute inset-x-0 top-0 h-[2px] bg-info/15"
    />

    <div class="grid grid-cols-2 divide-y divide-border/70 sm:grid-cols-3 lg:grid-cols-5 lg:divide-y-0 lg:divide-x">
      <!-- 1. 总检测次数 -->
      <div class="px-5 py-4 transition-colors hover:bg-toolbar/45">
        <div class="text-xs font-medium text-fg-subtle">总检测次数</div>
        <div class="mt-1.5 text-[26px] leading-none font-semibold tracking-tight text-fg tabular-nums">
          {{ Math.round(animTotal).toLocaleString() }}
        </div>
      </div>

      <!-- 2. 有效良率 + 动态进度细条 -->
      <div class="px-5 py-4 transition-colors hover:bg-toolbar/45">
        <div class="flex items-center justify-between gap-2">
          <span class="text-xs font-medium text-fg-subtle">有效判定良率</span>
          <span
            v-if="hasValidDecisions"
            class="text-[11px] font-medium"
            :class="statistics.yieldRate >= 0.95 ? 'text-ok-soft-fg' : statistics.yieldRate >= 0.7 ? 'text-warn-soft-fg' : 'text-ng-soft-fg'"
          >
            {{ statistics.yieldRate >= 0.95 ? '达标' : '偏低' }}
          </span>
        </div>
        <div
          class="mt-1.5 text-[26px] leading-none font-semibold tracking-tight tabular-nums"
          :class="hasValidDecisions ? (statistics.yieldRate >= 0.95 ? 'text-ok-soft-fg' : statistics.yieldRate >= 0.7 ? 'text-warn-soft-fg' : 'text-ng-soft-fg') : 'text-fg-subtle'"
        >
          {{ yieldDisplay }}
        </div>
        <div class="mt-2.5 h-[3px] w-full overflow-hidden rounded-full bg-surface-2">
          <div
            class="h-full rounded-full transition-[width] duration-500 ease-out"
            :class="yieldBarClass"
            :style="{ width: `${yieldRatioPct}%` }"
          />
        </div>
      </div>

      <!-- 3. OK / NG + 动态分段占比条 -->
      <div class="px-5 py-4 transition-colors hover:bg-toolbar/45">
        <div class="text-xs font-medium text-fg-subtle">OK / NG</div>
        <div class="mt-1.5 text-[26px] leading-none font-semibold tracking-tight tabular-nums">
          <span class="text-ok-soft-fg">{{ Math.round(animOk).toLocaleString() }}</span>
          <span class="mx-1.5 text-lg font-normal text-fg-subtle/60">/</span>
          <span class="text-ng-soft-fg">{{ Math.round(animNg).toLocaleString() }}</span>
        </div>
        <div class="mt-2.5 flex h-[3px] w-full overflow-hidden rounded-full bg-surface-2">
          <div
            class="h-full bg-ok transition-[width] duration-500 ease-out"
            :style="{ width: `${okPct}%` }"
          />
          <div
            class="h-full bg-ng transition-[width] duration-500 ease-out"
            :style="{ width: `${ngPct}%` }"
          />
        </div>
      </div>

      <!-- 4. 执行失败 / 无效 -->
      <div class="px-5 py-4 transition-colors hover:bg-toolbar/45">
        <div class="text-xs font-medium text-fg-subtle">执行失败 / 无效</div>
        <div class="mt-1.5 text-[26px] leading-none font-semibold tracking-tight tabular-nums">
          <span :class="statistics.executionFailures > 0 ? 'text-warn-soft-fg' : 'text-fg'">
            {{ Math.round(animFailures).toLocaleString() }}
          </span>
          <span class="ml-1 text-sm font-normal text-fg-subtle">
            / {{ Math.round(animInvalid).toLocaleString() }}
          </span>
        </div>
      </div>

      <!-- 5. 平均耗时 -->
      <div class="px-5 py-4 transition-colors hover:bg-toolbar/45">
        <div class="text-xs font-medium text-fg-subtle">平均耗时</div>
        <div class="mt-1.5 text-[26px] leading-none font-semibold tracking-tight text-fg tabular-nums">
          {{ Math.round(animAvgTime) }}
          <span class="ml-0.5 text-sm font-normal text-fg-subtle">ms</span>
        </div>
      </div>
    </div>
  </section>
</template>
