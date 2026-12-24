<script setup lang="ts">
import { computed } from 'vue';
import { Clock, Cpu, MonitorOff, Radio } from 'lucide-vue-next';
import {
  computeStationOnline,
  formatRelativeTime,
  type StationStatus,
} from '@/types/stations';

const props = defineProps<{
  stations: StationStatus[];
  selectedStationId: string | null;
  offlineThresholdSeconds: number;
  nowMs: number;
  loading?: boolean;
  emptyHint?: string;
}>();

const emit = defineEmits<{
  select: [stationId: string];
}>();

const sortedEntries = computed(() =>
  props.stations
    .map((station) => {
      const online = computeStationOnline(station, props.nowMs, props.offlineThresholdSeconds);
      const stats = station.sessionOutcomeStatistics;
      const yieldPct = stats.validDecisions > 0 ? Math.round(stats.yieldRate * 1000) / 10 : null;
      return { station, online, stats, yieldPct };
    })
    .sort((a, b) => {
      if (a.online !== b.online) return a.online ? -1 : 1;
      return a.station.stationId.localeCompare(b.station.stationId);
    })
);

function runtimeBadgeClass(runtimeState: string, online: boolean): string {
  if (!online) return 'border-border bg-toolbar text-fg-subtle';
  const normalized = runtimeState.toLowerCase();
  if (normalized === 'running') return 'border-ok/30 bg-ok-soft text-ok-soft-fg';
  if (normalized === 'faulted') return 'border-ng/30 bg-ng-soft text-ng-soft-fg';
  if (normalized === 'loadingpackage' || normalized === 'stopping' || normalized === 'paused') {
    return 'border-warn/35 bg-warn-soft text-warn-soft-fg';
  }
  return 'border-info/30 bg-info-soft text-info-soft-fg';
}

function runtimeLabel(runtimeState: string, online: boolean): string {
  if (!online) return '离线';
  const map: Record<string, string> = {
    running: '运行中',
    idle: '空闲',
    paused: '已暂停',
    loadingpackage: '加载包中',
    faulted: '故障',
    stopping: '停止中',
    unknown: '未知',
  };
  return map[runtimeState.toLowerCase()] ?? runtimeState;
}

function formatMs(ms: number): string {
  if (!Number.isFinite(ms) || ms <= 0) return '--';
  return ms >= 1000 ? `${(ms / 1000).toFixed(2)} s` : `${Math.round(ms)} ms`;
}
</script>

<template>
  <div
    v-if="loading && stations.length === 0"
    class="grid grid-cols-1 gap-3.5 md:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4"
  >
    <div v-for="idx in 8" :key="idx" class="rounded-lg border border-border bg-surface p-4 space-y-3">
      <div class="h-5 w-1/2 rounded cv-skeleton" />
      <div class="h-2.5 w-full rounded cv-skeleton" />
      <div class="grid grid-cols-3 gap-2">
        <div class="h-7 rounded cv-skeleton" />
        <div class="h-7 rounded cv-skeleton" />
        <div class="h-7 rounded cv-skeleton" />
      </div>
    </div>
  </div>

  <div
    v-else-if="sortedEntries.length === 0"
    class="flex flex-col items-center justify-center py-24 text-center"
    data-testid="stations-empty-state"
  >
    <MonitorOff class="mb-3 size-10 text-fg-subtle/60" />
    <p class="text-base font-semibold text-fg">暂无匹配的工位</p>
    <p class="mt-1.5 max-w-md text-[13px] leading-relaxed text-fg-subtle">
      {{ emptyHint || '尚未检测到已接入的工站，请确认现场工站已启动并完成通讯配置。' }}
    </p>
    <div v-if="$slots['empty-action']" class="mt-4">
      <slot name="empty-action" />
    </div>
  </div>

  <div
    v-else
    class="grid grid-cols-1 gap-3.5 md:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4"
    data-testid="station-fleet-grid"
  >
    <button
      v-for="{ station, online, stats, yieldPct } in sortedEntries"
      :key="station.stationId"
      type="button"
      :data-testid="`station-card-${station.stationId}`"
      class="group flex flex-col justify-between rounded-lg border bg-surface p-4 text-left cv-shadow-card transition-colors duration-100 hover:border-border-strong cursor-pointer"
      :class="
        selectedStationId === station.stationId
          ? 'border-action/65 ring-2 ring-action/12'
          : 'border-border'
      "
      @click="emit('select', station.stationId)"
    >
      <div>
        <div class="flex items-start justify-between gap-2">
          <div class="min-w-0">
            <div class="flex items-center gap-1.5">
              <span
                class="size-2 shrink-0 rounded-full"
                :class="online ? 'bg-ok' : 'bg-fg-subtle/60'"
              />
              <h3 class="truncate text-[15px] font-semibold text-fg" :title="station.stationName || station.stationId">
                {{ station.stationName || station.stationId }}
              </h3>
            </div>
            <p class="mt-0.5 truncate font-mono text-xs text-fg-subtle">
              {{ station.stationId }}
              <span v-if="station.lineName"> · {{ station.lineName }}</span>
            </p>
          </div>

          <span
            class="shrink-0 rounded border px-1.5 py-0.5 text-xs font-semibold"
            :class="runtimeBadgeClass(station.runtimeState || station.state, online)"
            :data-testid="`station-state-${station.stationId}`"
          >
            {{ runtimeLabel(station.runtimeState || station.state, online) }}
          </span>
        </div>

        <!-- 良率条 -->
        <div class="mt-3">
          <div class="mb-1 flex items-center justify-between text-xs tabular-nums">
            <span class="text-fg-muted">会话良率</span>
            <span class="font-mono font-semibold text-fg">
              {{ yieldPct === null ? '--' : `${yieldPct.toFixed(1)}%` }}
            </span>
          </div>
          <div class="h-1.5 w-full overflow-hidden rounded-full bg-surface-2">
            <div
              class="h-full rounded-full transition-all duration-200"
              :class="yieldPct !== null && yieldPct < 95 ? 'bg-warn' : 'bg-ok'"
              :style="{ width: `${yieldPct ?? 0}%` }"
            />
          </div>
        </div>

        <!-- OK / NG / 异常统计 -->
        <div class="mt-2.5 grid grid-cols-3 gap-1.5 text-center font-mono text-xs tabular-nums">
          <div class="rounded border border-border/80 bg-toolbar px-1.5 py-1">
            <span class="font-semibold text-ok-soft-fg">{{ stats.ok }}</span>
            <span class="ml-1 text-xs text-fg-subtle">OK</span>
          </div>
          <div class="rounded border border-border/80 bg-toolbar px-1.5 py-1">
            <span class="font-semibold text-ng-soft-fg">{{ stats.ng }}</span>
            <span class="ml-1 text-xs text-fg-subtle">NG</span>
          </div>
          <div class="rounded border border-border/80 bg-toolbar px-1.5 py-1">
            <span class="font-semibold text-warn-soft-fg">{{ stats.executionFailures }}</span>
            <span class="ml-1 text-xs text-fg-subtle">异常</span>
          </div>
        </div>
      </div>

      <div class="mt-3 flex items-center justify-between gap-2 border-t border-border/70 pt-2.5 text-xs text-fg-subtle">
        <span class="inline-flex items-center gap-1 truncate font-mono tabular-nums">
          <Cpu class="size-3 shrink-0" />
          {{ formatMs(station.averageExecutionTimeMs) }}
        </span>
        <span class="inline-flex shrink-0 items-center gap-1 font-mono tabular-nums" :data-testid="`station-heartbeat-${station.stationId}`">
          <Radio v-if="online" class="size-3 text-ok" />
          <Clock v-else class="size-3" />
          {{ formatRelativeTime(station.lastSeenAtUtc, nowMs) }}
        </span>
      </div>
    </button>
  </div>
</template>
