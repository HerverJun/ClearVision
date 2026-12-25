<script setup lang="ts">
import { ref } from 'vue';
import { Download, ShieldCheck } from 'lucide-vue-next';
import { apiClient, describeApiError } from '@/lib/apiClient';
import UiButton from '@/components/ui/UiButton.vue';
import {
  extractStationDiagnosticsDownload,
  formatRelativeTime,
  getStationAuditActionLabel,
  getStationCommandStatusLabel,
  getStationCommandTypeLabel,
  type StationAuditRecord,
  type StationCommandRecord,
  type StationLogRecord,
} from '@/types/stations';

defineProps<{
  mode: 'commands' | 'logs';
  commands: StationCommandRecord[];
  logs: StationLogRecord[];
  audits: StationAuditRecord[];
  nowMs: number;
}>();

const downloadingCommandId = ref<string | null>(null);
const downloadErrorByCommand = ref<Record<string, string>>({});

function getDiagnosticsDownload(cmd: StationCommandRecord) {
  if (cmd.status.toLowerCase() !== 'succeeded') return null;
  return extractStationDiagnosticsDownload(cmd.resultMessage);
}

async function handleDownloadDiagnostics(cmd: StationCommandRecord): Promise<void> {
  const info = getDiagnosticsDownload(cmd);
  if (!info || downloadingCommandId.value === cmd.commandId) return;
  downloadingCommandId.value = cmd.commandId;
  delete downloadErrorByCommand.value[cmd.commandId];
  try {
    const { blob } = await apiClient.getBlob(info.apiPath);
    const url = URL.createObjectURL(blob);
    try {
      const link = document.createElement('a');
      link.href = url;
      link.download = info.fileName;
      document.body.appendChild(link);
      link.click();
      link.remove();
    } finally {
      URL.revokeObjectURL(url);
    }
  } catch (error) {
    downloadErrorByCommand.value[cmd.commandId] = describeApiError(error, '下载诊断日志包失败');
  } finally {
    if (downloadingCommandId.value === cmd.commandId) downloadingCommandId.value = null;
  }
}

function commandStatusClass(status: string): string {
  const s = status.toLowerCase();
  if (s === 'succeeded') return 'border-ok/30 bg-ok-soft text-ok-soft-fg';
  if (s === 'failed' || s === 'rejected' || s === 'timedout' || s === 'cancelled') {
    return 'border-ng/30 bg-ng-soft text-ng-soft-fg';
  }
  if (s === 'running' || s === 'accepted') return 'border-info/30 bg-info-soft text-info-soft-fg';
  return 'border-border bg-toolbar text-fg-muted';
}

function commandBarClass(status: string): string {
  const s = status.toLowerCase();
  if (s === 'succeeded') return 'bg-ok';
  if (s === 'failed' || s === 'rejected' || s === 'timedout' || s === 'cancelled') return 'bg-ng';
  return 'bg-info';
}

function logLevelClass(level: string): string {
  const l = level.toUpperCase();
  if (l === 'FATAL' || l === 'ERROR') return 'border-ng/30 bg-ng-soft text-ng-soft-fg';
  if (l === 'WARN' || l === 'WARNING') return 'border-warn/35 bg-warn-soft text-warn-soft-fg';
  return 'border-border bg-toolbar text-fg-muted';
}

function formatTime(iso: string | null | undefined): string {
  if (!iso) return '--';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleString('zh-CN', { hour12: false });
}
</script>

<template>
  <!-- 指令回执时间线 -->
  <section v-if="mode === 'commands'" class="grid gap-2.5" data-testid="station-commands-timeline">
    <div v-if="commands.length === 0" class="rounded-xl border border-dashed border-border bg-surface py-12 text-center text-xs text-fg-subtle">
      暂无远程指令回执记录。
    </div>
    <article
      v-for="cmd in commands"
      :key="cmd.commandId"
      class="rounded-xl border border-border bg-surface p-3.5 text-xs"
    >
      <div class="flex items-start justify-between gap-2">
        <div class="min-w-0">
          <div class="flex items-center gap-2">
            <span class="font-semibold text-fg">{{ getStationCommandTypeLabel(cmd.commandType) }}</span>
            <span class="rounded border px-1.5 py-0.5 text-[11px] font-semibold" :class="commandStatusClass(cmd.status)">
              {{ getStationCommandStatusLabel(cmd.status) }} · {{ cmd.progressPercent }}%
            </span>
          </div>
          <div class="mt-0.5 truncate font-mono text-[11px] text-fg-subtle">
            {{ cmd.commandId }} <span v-if="cmd.issuedBy">· 操作人 {{ cmd.issuedBy }}</span>
          </div>
        </div>
        <span class="shrink-0 font-mono text-[11px] text-fg-subtle" :title="formatTime(cmd.completedAtUtc || cmd.createdAtUtc)">
          {{ formatRelativeTime(cmd.completedAtUtc || cmd.startedAtUtc || cmd.createdAtUtc, nowMs) }}
        </span>
      </div>
      <div class="mt-2.5 h-1 w-full overflow-hidden rounded-full bg-surface-2">
        <div
          class="h-full rounded-full transition-all duration-300"
          :class="commandBarClass(cmd.status)"
          :style="{ width: `${Math.max(0, Math.min(100, cmd.progressPercent))}%` }"
        />
      </div>
      <p v-if="cmd.resultMessage || cmd.errorCode" class="mt-2 text-xs text-fg-muted break-words">
        <span v-if="cmd.errorCode" class="mr-1.5 font-mono text-ng-soft-fg">[{{ cmd.errorCode }}]</span>
        {{ cmd.resultMessage || '' }}
      </p>
      <div v-if="getDiagnosticsDownload(cmd)" class="mt-2.5 flex flex-wrap items-center gap-2">
        <UiButton
          size="xs"
          variant="secondary"
          :disabled="downloadingCommandId === cmd.commandId"
          data-testid="btn-download-diagnostics-bundle"
          @click="handleDownloadDiagnostics(cmd)"
        >
          <Download class="size-3" />
          {{ downloadingCommandId === cmd.commandId ? '下载中...' : '下载诊断日志包' }}
        </UiButton>
        <span v-if="downloadErrorByCommand[cmd.commandId]" class="text-xs text-ng-soft-fg">
          {{ downloadErrorByCommand[cmd.commandId] }}
        </span>
      </div>
    </article>
  </section>

  <!-- 日志与审计 -->
  <div v-else class="grid gap-3.5" data-testid="station-logs-audit-panel">
    <section class="overflow-hidden rounded-xl border border-border bg-surface">
      <div class="flex items-center justify-between border-b border-border/70 px-3.5 py-2.5">
        <h4 class="text-xs font-semibold text-fg">告警 / 错误日志</h4>
        <span class="font-mono text-[11px] text-fg-subtle">{{ logs.length }} 条</span>
      </div>
      <div v-if="logs.length === 0" class="py-6 text-center text-xs text-fg-subtle">
        暂无告警或错误级别日志。
      </div>
      <div v-else class="max-h-64 divide-y divide-border/60 overflow-y-auto">
        <article
          v-for="log in logs.slice(0, 30)"
          :key="`${log.stationId}:${log.sequenceId}:${log.messageId}`"
          class="px-3.5 py-2.5 text-xs"
        >
          <div class="flex items-center justify-between gap-2">
            <div class="flex min-w-0 items-center gap-1.5">
              <span class="rounded border px-1.5 py-0.5 text-[11px] font-semibold" :class="logLevelClass(log.level)">
                {{ log.level || 'LOG' }}
              </span>
              <span class="truncate font-mono text-fg-muted">{{ log.source || '--' }}</span>
            </div>
            <span class="shrink-0 font-mono text-[11px] text-fg-subtle" :title="formatTime(log.timestampUtc)">
              {{ formatRelativeTime(log.timestampUtc, nowMs) }}
            </span>
          </div>
          <p class="mt-1.5 text-fg break-words">{{ log.renderedMessage || log.exceptionMessage || '--' }}</p>
        </article>
      </div>
    </section>

    <section class="overflow-hidden rounded-xl border border-border bg-surface">
      <div class="flex items-center justify-between border-b border-border/70 px-3.5 py-2.5">
        <div class="flex items-center gap-1.5 text-xs font-semibold text-fg">
          <ShieldCheck class="size-3.5 text-info" />
          <span>操作审计记录</span>
        </div>
        <span class="font-mono text-[11px] text-fg-subtle">{{ audits.length }} 条</span>
      </div>
      <div v-if="audits.length === 0" class="py-6 text-center text-xs text-fg-subtle">
        暂无该工位的操作审计记录。
      </div>
      <div v-else class="max-h-64 divide-y divide-border/60 overflow-y-auto">
        <article
          v-for="audit in audits.slice(0, 30)"
          :key="audit.auditId"
          class="px-3.5 py-2.5 text-xs"
        >
          <div class="flex items-center justify-between gap-2">
            <div class="flex min-w-0 items-center gap-1.5">
              <span class="font-semibold text-fg">{{ getStationAuditActionLabel(audit.action) }}</span>
              <span v-if="audit.result" class="rounded border border-border bg-toolbar px-1.5 py-0.5 text-[11px] text-fg-muted">
                {{ getStationCommandStatusLabel(audit.result) }}
              </span>
            </div>
            <span class="shrink-0 font-mono text-[11px] text-fg-subtle" :title="formatTime(audit.createdAtUtc)">
              {{ formatRelativeTime(audit.createdAtUtc, nowMs) }}
            </span>
          </div>
          <div class="mt-1 flex flex-wrap gap-x-3 gap-y-0.5 font-mono text-[11px] text-fg-subtle">
            <span>操作人: {{ audit.userName || '--' }}</span>
            <span v-if="audit.commandId">指令: {{ audit.commandId }}</span>
            <span v-if="audit.clientIp">来源: {{ audit.clientIp }}</span>
          </div>
          <p v-if="audit.payloadSummary" class="mt-1 truncate font-mono text-[11px] text-fg-muted" :title="audit.payloadSummary">
            {{ audit.payloadSummary }}
          </p>
        </article>
      </div>
    </section>
  </div>
</template>
