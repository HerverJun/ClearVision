<script setup lang="ts">
import { AlertTriangle, CheckCircle2, ShieldAlert } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import {
  formatRelativeTime,
  type StationAlarmRecord,
  type StationResultGapRecord,
} from '@/types/stations';

defineProps<{
  alarms: StationAlarmRecord[];
  resultGaps: StationResultGapRecord[];
  canAcknowledge: boolean;
  canReadSensitive: boolean;
  busy: boolean;
  nowMs: number;
}>();

const emit = defineEmits<{
  'ack-alarm': [alarmId: string];
  'ack-gap': [gapId: string];
}>();

function severityLabel(severity: string): string {
  const s = severity.toLowerCase();
  if (s === 'critical') return '严重';
  if (s === 'degraded') return '降级';
  if (s === 'warning') return '告警';
  return severity || '提示';
}
</script>

<template>
  <section
    v-if="alarms.length > 0 || (canReadSensitive && resultGaps.length > 0)"
    class="grid gap-3 rounded-xl border border-border bg-surface p-3.5"
    data-testid="station-alarms-and-gaps-panel"
  >
    <div v-if="alarms.length > 0" class="grid gap-2">
      <div class="flex items-center justify-between">
        <h4 class="flex items-center gap-1.5 text-xs font-semibold text-fg">
          <ShieldAlert class="size-3.5 text-warn" />
          <span>工站告警 ({{ alarms.filter((a) => a.isActive).length }} 条未确认)</span>
        </h4>
      </div>
      <div class="grid gap-1.5">
        <div
          v-for="alarm in alarms"
          :key="alarm.alarmId"
          class="flex flex-wrap items-start justify-between gap-2 rounded-lg border px-3 py-2 text-xs"
          :class="alarm.isActive ? 'border-warn/40 bg-warn-soft/55 text-fg' : 'border-border bg-toolbar/40 text-fg-muted'"
          :data-testid="`station-alarm-item-${alarm.alarmId}`"
        >
          <div class="min-w-0 flex-1 space-y-0.5">
            <div class="flex flex-wrap items-center gap-1.5">
              <span
                class="rounded px-1.5 py-0.5 text-[10.5px] font-semibold"
                :class="alarm.isActive ? 'bg-warn-soft text-warn-soft-fg' : 'bg-surface-2 text-fg-subtle'"
              >
                {{ alarm.isActive ? severityLabel(alarm.severity) : '已确认' }}
              </span>
              <span class="font-medium">{{ alarm.message || alarm.code || '工站异常告警' }}</span>
              <span class="text-[11px] text-fg-subtle">· {{ formatRelativeTime(alarm.updatedAtUtc || alarm.createdAtUtc, nowMs) }}</span>
            </div>
            <p v-if="alarm.recoveryAction" class="text-[11px] text-fg-muted">
              建议处置：{{ alarm.recoveryAction }}
            </p>
            <p v-if="!alarm.isActive && alarm.acknowledgedBy" class="text-[11px] text-fg-subtle">
              已由 {{ alarm.acknowledgedBy }} 确认
            </p>
          </div>
          <UiButton
            v-if="alarm.isActive && canAcknowledge"
            size="xs"
            variant="secondary"
            :disabled="busy"
            :data-testid="`btn-ack-alarm-${alarm.alarmId}`"
            @click="emit('ack-alarm', alarm.alarmId)"
          >
            <CheckCircle2 class="size-3" /> 确认告警
          </UiButton>
        </div>
      </div>
    </div>

    <div v-if="canReadSensitive && resultGaps.length > 0" class="grid gap-2">
      <div class="flex items-center justify-between">
        <h4 class="flex items-center gap-1.5 text-xs font-semibold text-fg">
          <AlertTriangle class="size-3.5 text-warn" />
          <span>结果序列缺口 ({{ resultGaps.filter((g) => !g.isAcknowledged).length }} 条未确认)</span>
        </h4>
      </div>
      <div class="grid gap-1.5">
        <div
          v-for="gap in resultGaps"
          :key="gap.gapId"
          class="flex flex-wrap items-center justify-between gap-2 rounded-lg border px-3 py-2 text-xs"
          :class="!gap.isAcknowledged ? 'border-warn/40 bg-warn-soft/45 text-fg' : 'border-border bg-toolbar/40 text-fg-muted'"
          :data-testid="`station-result-gap-item-${gap.gapId}`"
        >
          <div class="min-w-0 flex-1 space-y-0.5">
            <div class="font-medium">
              缺失序号范围 {{ gap.droppedFromSequenceId }} ~ {{ gap.droppedThroughSequenceId }}
              <span class="ml-1.5 text-[11px] text-fg-subtle">({{ gap.reason }})</span>
            </div>
            <div class="text-[11px] text-fg-subtle">
              {{ formatRelativeTime(gap.createdAtUtc, nowMs) }}
              <span v-if="gap.isAcknowledged && gap.acknowledgedBy"> · 已由 {{ gap.acknowledgedBy }} 确认</span>
            </div>
          </div>
          <UiButton
            v-if="!gap.isAcknowledged && canAcknowledge"
            size="xs"
            variant="secondary"
            :disabled="busy"
            :data-testid="`btn-ack-gap-${gap.gapId}`"
            @click="emit('ack-gap', gap.gapId)"
          >
            <CheckCircle2 class="size-3" /> 确认缺口
          </UiButton>
        </div>
      </div>
    </div>
  </section>
</template>
