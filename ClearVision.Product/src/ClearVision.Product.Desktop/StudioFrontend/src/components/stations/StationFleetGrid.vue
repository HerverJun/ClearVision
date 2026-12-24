<script setup lang="ts">
import { computed } from 'vue';
import { AlertTriangle, Clock, Cpu, MonitorOff, Package, Radio } from 'lucide-vue-next';
import {
  computeStationOnline,
  formatRelativeTime,
  getStationAlertHint,
  getStationCardSeverity,
  getStationRuntimeStateLabel,
  type StationCardSeverity,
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

const SEVERITY_ORDER: Readonly<Record<StationCardSeverity, number>> = {
  critical: 0,
  warning: 1,
  running: 2,
  idle: 3,
  offline: 4,
};

const sortedEntries = computed(() =>
  props.stations
    .map((station) => {
      const online = computeStationOnline(station, props.nowMs, props.offlineThresholdSeconds);
      const severity = getStationCardSeverity(station, online);
      const alertHint = getStationAlertHint(station, online);
      const stats = station.sessionOutcomeStatistics;
      const yieldPct = stats.validDecisions > 0 ? Math.round(stats.yieldRate * 1000) / 10 : null;
      return { station, online, severity, alertHint, stats, yieldPct };
    })
    .sort((a, b) => {
      if (SEVERITY_ORDER[a.severity] !== SEVERITY_ORDER[b.severity]) {
        return SEVERITY_ORDER[a.severity] - SEVERITY_ORDER[b.severity];
      }
      return a.station.stationId.localeCompare(b.station.stationId);
    })
);

const gridLayoutClass = computed(() =>
  sortedEntries.value.length <= 4
    ? 'grid-cols-1 lg:grid-cols-2 2xl:grid-cols-4'
    : 'grid-cols-1 md:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4'
);

function dotClass(severity: StationCardSeverity): string {
  if (severity === 'critical') return 'bg-ng';
  if (severity === 'warning') return 'bg-warn';
  if (severity === 'running') return 'bg-ok';
  if (severity === 'idle') return 'bg-info';
  return 'bg-fg-subtle/50';
}

function accentBarClass(severity: StationCardSeverity): string {
  if (severity === 'critical') return 'bg-ng';
  if (severity === 'warning') return 'bg-warn';
  return '';
}

function badgeClass(severity: StationCardSeverity): string {
  if (severity === 'critical') return 'border-ng/30 bg-ng-soft text-ng-soft-fg';
  if (severity === 'warning') return 'border-warn/35 bg-warn-soft text-warn-soft-fg';
  if (severity === 'running') return 'border-ok/30 bg-ok-soft text-ok-soft-fg';
  if (severity === 'idle') return 'border-info/30 bg-info-soft text-info-soft-fg';
  return 'border-border bg-toolbar text-fg-subtle';
}

function badgeLabel(station: StationStatus, online: boolean, severity: StationCardSeverity): string {
  if (!online) return '离线';
  if (severity === 'warning' && String(station.runtimeState ?? '').toLowerCase() === 'running') {
    return '告警';
  }
  return getStationRuntimeStateLabel(station.runtimeState || station.state);
}

function heartbeatIconClass(severity: StationCardSeverity): string {
  if (severity === 'critical') return 'text-ng';
  if (severity === 'warning') return 'text-warn';
  if (severity === 'running') return 'text-ok';
  if (severity === 'idle') return 'text-info';
  return 'text-fg-subtle';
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
    <div v-for="idx in 4" :key="idx" class="rounded-xl border border-border bg-surface p-4 space-y-3">
      <div class="h-5 w-1/2 rounded cv-skeleton" />
      <div class="h-2 w-full rounded cv-skeleton" />
      <div class="h-6 w-2/3 rounded cv-skeleton" />
    </div>
  </div>

  <div
    v-else-if="sortedEntries.length === 0"
    class="relative flex min-h-[340px] flex-col items-center justify-center overflow-hidden rounded-xl border border-border bg-surface px-6 py-16 text-center cv-shadow-card"
    data-testid="stations-empty-state"
  >
    <div class="cv-optical-grid pointer-events-none absolute inset-0 opacity-55" aria-hidden="true" />
    <div class="relative z-10 flex flex-col items-center">
      <div class="mb-3 grid size-11 place-items-center rounded-xl border border-border bg-toolbar text-fg-subtle">
        <MonitorOff class="size-5" />
      </div>
      <p class="text-sm font-semibold text-fg">暂无匹配的工位</p>
      <p class="mt-1.5 max-w-sm text-xs leading-relaxed text-fg-subtle">
        {{ emptyHint || '尚未检测到已接入的工站，请确认现场工站已启动并完成通讯配置。' }}
      </p>
      <div v-if="$slots['empty-action']" class="mt-4">
        <slot name="empty-action" />
      </div>
    </div>
  </div>

  <div
    v-else
    class="grid gap-3.5"
    :class="gridLayoutClass"
    data-testid="station-fleet-grid"
  >
    <button
      v-for="{ station, online, severity, alertHint, stats, yieldPct } in sortedEntries"
      :key="station.stationId"
      type="button"
      :data-testid="`station-card-${station.stationId}`"
      class="group relative flex flex-col justify-between overflow-hidden rounded-xl border bg-surface p-4 text-left cv-shadow-card transition-colors duration-150 hover:border-border-strong cursor-pointer"
      :class="[
        selectedStationId === station.stationId
          ? 'border-action/65 ring-2 ring-action/12'
          : 'border-border',
        !online && 'opacity-85',
      ]"
      @click="emit('select', station.stationId)"
    >
      <!-- Left semantic emphasis strip for faulted/warning stations -->
      <span
        v-if="accentBarClass(severity)"
        class="pointer-events-none absolute top-0 bottom-0 left-0 w-[3px]"
        :class="accentBarClass(severity)"
        aria-hidden="true"
      />

      <div>
        <div class="flex items-start justify-between gap-2.5">
          <div class="min-w-0">
            <div class="flex items-center gap-2">
              <span
                class="size-2 shrink-0 rounded-full"
                :class="[dotClass(severity), severity === 'running' && 'animate-pulse']"
              />
              <h3 class="truncate text-sm font-semibold text-fg" :title="station.stationName || station.stationId">
                {{ station.stationName || station.stationId }}
              </h3>
            </div>
            <p class="mt-0.5 truncate pl-4 font-mono text-[11px] text-fg-subtle">
              {{ station.stationId }}
              <span v-if="station.lineName"> · {{ station.lineName }}</span>
            </p>
          </div>

          <span
            class="shrink-0 rounded-md border px-2 py-0.5 text-[11px] font-semibold"
            :class="badgeClass(severity)"
            :data-testid="`station-state-${station.stationId}`"
          >
            {{ badgeLabel(station, online, severity) }}
          </span>
        </div>

        <!-- Inline alert reason when warning or critical -->
        <div
          v-if="alertHint"
          class="mt-2.5 flex items-center gap-1.5 rounded-md px-2 py-1 text-[11px] font-medium"
          :class="severity === 'critical' ? 'bg-ng-soft/80 text-ng-soft-fg' : 'bg-warn-soft/80 text-warn-soft-fg'"
          :data-testid="`station-alert-${station.stationId}`"
        >
          <AlertTriangle class="size-3 shrink-0" />
          <span class="truncate">{{ alertHint }}</span>
        </div>

        <!-- 会话良率条 -->
        <div class="mt-3">
          <div class="mb-1 flex items-center justify-between text-xs tabular-nums">
            <span class="text-fg-muted">会话良率</span>
            <span
              class="font-mono font-semibold"
              :class="
                yieldPct === null
                  ? 'text-fg-subtle'
                  : yieldPct < 90
                    ? 'text-ng-soft-fg'
                    : yieldPct < 95
                      ? 'text-warn-soft-fg'
                      : 'text-ok-soft-fg'
              "
            >
              {{ yieldPct === null ? '--' : `${yieldPct.toFixed(1)}%` }}
            </span>
          </div>
          <div class="h-1.5 w-full overflow-hidden rounded-full bg-surface-2">
            <div
              class="h-full rounded-full transition-all duration-300 ease-out"
              :class="yieldPct === null ? 'bg-transparent' : yieldPct < 90 ? 'bg-ng' : yieldPct < 95 ? 'bg-warn' : 'bg-ok'"
              :style="{ width: `${yieldPct ?? 0}%` }"
            />
          </div>
        </div>

        <!-- Unified divider stats (no nested boxes) -->
        <div class="mt-3 grid grid-cols-3 divide-x divide-border/70 text-center font-mono text-xs tabular-nums">
          <div class="pr-2">
            <span class="font-semibold text-ok-soft-fg">{{ stats.ok }}</span>
            <span class="ml-1 text-[11px] text-fg-subtle">OK</span>
          </div>
          <div class="px-2">
            <span class="font-semibold text-ng-soft-fg">{{ stats.ng }}</span>
            <span class="ml-1 text-[11px] text-fg-subtle">NG</span>
          </div>
          <div class="pl-2">
            <span class="font-semibold" :class="stats.executionFailures > 0 ? 'text-warn-soft-fg' : 'text-fg-muted'">
              {{ stats.executionFailures }}
            </span>
            <span class="ml-1 text-[11px] text-fg-subtle">异常</span>
          </div>
        </div>
      </div>

      <div class="mt-3 flex items-center justify-between gap-2 border-t border-border/60 pt-2.5 text-[11px] text-fg-subtle">
        <div class="flex min-w-0 items-center gap-3">
          <span class="inline-flex shrink-0 items-center gap-1 font-mono tabular-nums">
            <Cpu class="size-3 shrink-0" />
            {{ formatMs(station.averageExecutionTimeMs) }}
          </span>
          <span v-if="station.packageName" class="inline-flex min-w-0 items-center gap-1 truncate">
            <Package class="size-3 shrink-0" />
            <span class="truncate">{{ station.packageName }}</span>
          </span>
        </div>
        <span
          class="inline-flex shrink-0 items-center gap-1 font-mono tabular-nums"
          :data-testid="`station-heartbeat-${station.stationId}`"
        >
          <Radio v-if="online" class="size-3" :class="heartbeatIconClass(severity)" />
          <Clock v-else class="size-3 text-fg-subtle" />
          {{ formatRelativeTime(station.lastSeenAtUtc, nowMs) }}
        </span>
      </div>
    </button>
  </div>
</template>
