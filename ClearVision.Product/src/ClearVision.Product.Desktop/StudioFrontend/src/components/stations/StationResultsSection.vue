<script setup lang="ts">
import { computed } from 'vue';
import { Activity, Cpu, HardDrive, Layers, MemoryStick, Server } from 'lucide-vue-next';
import {
  formatRelativeTime,
  getStationOnlineStateLabel,
  getStationRuntimeStateLabel,
  type StationHealthRecord,
  type StationResultRecord,
  type StationStatus,
} from '@/types/stations';

const props = defineProps<{
  station: StationStatus | null;
  health: StationHealthRecord[];
  results: StationResultRecord[];
  canReadSensitive: boolean;
  nowMs: number;
  loading?: boolean;
}>();

const latestHealth = computed<StationHealthRecord | null>(() => props.health[0] ?? null);

function formatDurationMs(value: number | undefined): string {
  const n = Number(value ?? 0);
  if (!Number.isFinite(n) || n <= 0) return '0 ms';
  return n >= 1000 ? `${(n / 1000).toFixed(2)} s` : `${Math.round(n)} ms`;
}

function formatBytes(bytes: number | undefined): string {
  const n = Number(bytes ?? 0);
  if (!Number.isFinite(n) || n <= 0) return '0 B';
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
  return `${(n / (1024 * 1024)).toFixed(1)} MB`;
}

function formatDisk(freeMb?: number, totalMb?: number): string {
  if (!totalMb || totalMb <= 0) return freeMb ? `${Math.round(freeMb)} MB` : '--';
  const freeGb = (Number(freeMb ?? 0) / 1024).toFixed(1);
  const totalGb = (Number(totalMb) / 1024).toFixed(1);
  return `${freeGb} / ${totalGb} GB`;
}

function formatTime(iso: string | null | undefined): string {
  if (!iso) return '--';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleString('zh-CN', { hour12: false });
}

function outcomeToneClass(category: string): string {
  if (category === 'ok') return 'border-ok/30 bg-ok-soft text-ok-soft-fg';
  if (category === 'ng' || category === 'failed' || category === 'timedOut') {
    return 'border-ng/30 bg-ng-soft text-ng-soft-fg';
  }
  if (category === 'invalid' || category === 'undetermined') {
    return 'border-warn/35 bg-warn-soft text-warn-soft-fg';
  }
  return 'border-border bg-toolbar text-fg-muted';
}
</script>

<template>
  <div class="grid gap-3.5" data-testid="station-results-section">
    <!-- 健康指标概览：一体细线网格 -->
    <section class="overflow-hidden rounded-xl border border-border bg-surface">
      <div class="flex items-center justify-between gap-2 border-b border-border/70 px-3.5 py-2.5">
        <div class="flex items-center gap-1.5 text-xs font-semibold text-fg">
          <Activity class="size-3.5 text-info" />
          <span>运行健康指标</span>
        </div>
        <span class="font-mono text-[11px] text-fg-subtle">
          {{ latestHealth ? formatRelativeTime(latestHealth.createdAtUtc, nowMs) : '暂无采样' }}
        </span>
      </div>

      <div class="grid grid-cols-2 divide-y divide-border/70 sm:grid-cols-3 sm:divide-x">
        <div class="px-3.5 py-2.5">
          <div class="text-[11px] text-fg-subtle">运行态</div>
          <div class="mt-0.5 text-xs font-semibold text-fg">
            {{ getStationRuntimeStateLabel(latestHealth?.runtimeState || station?.runtimeState) }}
          </div>
        </div>
        <div class="px-3.5 py-2.5">
          <div class="text-[11px] text-fg-subtle">健康态</div>
          <div class="mt-0.5 text-xs font-semibold text-fg">
            {{ getStationOnlineStateLabel(latestHealth?.healthState || station?.onlineState) }}
          </div>
        </div>
        <div class="col-span-2 px-3.5 py-2.5 sm:col-span-1">
          <div class="text-[11px] text-fg-subtle">平均节拍</div>
          <div class="mt-0.5 font-mono text-xs font-semibold tabular-nums text-fg">
            {{ formatDurationMs(station?.averageExecutionTimeMs) }}
          </div>
        </div>

        <template v-if="canReadSensitive">
          <div class="border-t border-border/70 px-3.5 py-2.5">
            <div class="flex items-center gap-1 text-[11px] text-fg-subtle">
              <Cpu class="size-3" /> CPU / 内存
            </div>
            <div class="mt-0.5 font-mono text-xs font-semibold tabular-nums text-fg">
              {{ latestHealth?.cpuUsagePercent != null ? `${latestHealth.cpuUsagePercent.toFixed(1)}%` : '--' }}
              · {{ latestHealth?.workingSetMb ?? station?.workingSetMb ?? 0 }} MB
            </div>
          </div>
          <div class="border-t border-border/70 px-3.5 py-2.5">
            <div class="flex items-center gap-1 text-[11px] text-fg-subtle">
              <HardDrive class="size-3" /> 磁盘剩余
            </div>
            <div class="mt-0.5 font-mono text-xs font-semibold tabular-nums text-fg">
              {{ formatDisk(latestHealth?.diskFreeMb ?? station?.diskFreeMb, latestHealth?.diskTotalMb ?? station?.diskTotalMb) }}
            </div>
          </div>
          <div class="col-span-2 border-t border-border/70 px-3.5 py-2.5 sm:col-span-1">
            <div class="flex items-center gap-1 text-[11px] text-fg-subtle">
              <Layers class="size-3" /> 待传积压
            </div>
            <div class="mt-0.5 font-mono text-xs font-semibold tabular-nums text-fg">
              {{ latestHealth?.spoolPendingCount ?? station?.spoolPendingCount ?? 0 }} 条 ·
              {{ formatBytes(latestHealth?.spoolBytes ?? station?.spoolBytes) }}
            </div>
          </div>
        </template>
      </div>

      <div
        v-if="canReadSensitive && (latestHealth?.cameraStatusSummary || latestHealth?.plcStatusSummary || latestHealth?.lastErrorCode)"
        class="grid gap-1 border-t border-border/70 bg-toolbar/50 px-3.5 py-2.5 text-xs text-fg-muted"
      >
        <div v-if="latestHealth?.cameraStatusSummary" class="flex items-center gap-1.5">
          <Server class="size-3 shrink-0 text-fg-subtle" />
          <span class="text-fg-subtle">相机：</span>
          <span class="truncate text-fg">{{ latestHealth.cameraStatusSummary }}</span>
        </div>
        <div v-if="latestHealth?.plcStatusSummary" class="flex items-center gap-1.5">
          <MemoryStick class="size-3 shrink-0 text-fg-subtle" />
          <span class="text-fg-subtle">PLC：</span>
          <span class="truncate text-fg">{{ latestHealth.plcStatusSummary }}</span>
        </div>
        <div v-if="latestHealth?.lastErrorCode || latestHealth?.lastErrorMessage" class="text-ng-soft-fg">
          最近异常：{{ latestHealth.lastErrorCode || '--' }} {{ latestHealth.lastErrorMessage || '' }}
        </div>
      </div>

      <div v-if="health.length > 0" class="border-t border-border/70 px-3.5 py-2.5">
        <div class="mb-1.5 text-[11px] font-medium text-fg-subtle">近期健康采样（{{ health.length }}）</div>
        <div class="max-h-32 overflow-y-auto divide-y divide-border/60">
          <div
            v-for="item in health.slice(0, 8)"
            :key="`${item.sequenceId}-${item.createdAtUtc}`"
            class="flex items-center justify-between gap-2 py-1.5 text-xs"
          >
            <div class="flex min-w-0 items-center gap-2">
              <span class="font-mono text-fg-subtle">#{{ item.sequenceId }}</span>
              <span class="font-medium text-fg">{{ getStationRuntimeStateLabel(item.runtimeState) }}</span>
              <span class="truncate text-fg-muted">
                {{ canReadSensitive ? (item.currentPackageHealth || getStationOnlineStateLabel(item.healthState)) : getStationOnlineStateLabel(item.healthState) }}
              </span>
            </div>
            <span class="shrink-0 font-mono text-[11px] text-fg-subtle" :title="formatTime(item.createdAtUtc)">
              {{ formatRelativeTime(item.createdAtUtc, nowMs) }}
            </span>
          </div>
        </div>
      </div>
    </section>

    <!-- 近期检测结果表格 -->
    <section class="overflow-hidden rounded-xl border border-border bg-surface">
      <div class="flex items-center justify-between gap-2 border-b border-border/70 px-3.5 py-2.5">
        <span class="text-xs font-semibold text-fg">近期检测结果</span>
        <span class="font-mono text-[11px] tabular-nums text-fg-subtle">{{ results.length }} 条</span>
      </div>

      <div v-if="loading && results.length === 0" class="py-8 text-center text-xs text-fg-subtle">
        正在加载检测结果...
      </div>
      <div
        v-else-if="results.length === 0"
        class="py-8 text-center text-xs text-fg-subtle"
      >
        该工位暂无近期检测结果记录。
      </div>
      <div v-else class="overflow-x-auto">
        <table class="w-full min-w-[460px] border-collapse text-left text-xs">
          <thead>
            <tr class="border-b border-border/70 bg-toolbar/50 text-fg-subtle">
              <th class="px-3 py-2 font-medium">序号</th>
              <th class="px-3 py-2 font-medium">判定</th>
              <th class="px-3 py-2 font-medium">诊断码 / 原因</th>
              <th class="px-3 py-2 text-right font-medium">耗时</th>
              <th v-if="canReadSensitive" class="px-3 py-2 font-medium">包 / 图像</th>
              <th class="px-3 py-2 text-right font-medium">完成时间</th>
            </tr>
          </thead>
          <tbody class="divide-y divide-border/60">
            <tr
              v-for="row in results.slice(0, 30)"
              :key="`${row.stationId}:${row.sequenceId}:${row.messageId}`"
              class="transition-colors hover:bg-toolbar/50"
            >
              <td class="px-3 py-2 font-mono tabular-nums text-fg-subtle">#{{ row.sequenceId }}</td>
              <td class="px-3 py-2">
                <span
                  class="inline-flex rounded border px-1.5 py-0.5 text-[11px] font-semibold"
                  :class="outcomeToneClass(row.outcomeCategory)"
                >
                  {{ row.statusLabel }}
                </span>
              </td>
              <td class="max-w-[180px] truncate px-3 py-2 text-fg" :title="row.diagnosticMessage || row.diagnosticCode || row.reasonCode || ''">
                <span class="font-mono">{{ row.diagnosticCode || '--' }}</span>
                <span v-if="row.reasonCode" class="ml-1 text-fg-subtle">({{ row.reasonCode }})</span>
              </td>
              <td class="px-3 py-2 text-right font-mono tabular-nums text-fg-muted">
                {{ formatDurationMs(row.executionTimeMs) }}
              </td>
              <td v-if="canReadSensitive" class="max-w-[140px] truncate px-3 py-2 text-fg-subtle">
                {{ row.packageName || row.packageId || row.imageId || '--' }}
              </td>
              <td class="px-3 py-2 text-right font-mono tabular-nums text-fg-subtle" :title="formatTime(row.completedAtUtc)">
                {{ formatRelativeTime(row.completedAtUtc, nowMs) }}
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </section>
  </div>
</template>
