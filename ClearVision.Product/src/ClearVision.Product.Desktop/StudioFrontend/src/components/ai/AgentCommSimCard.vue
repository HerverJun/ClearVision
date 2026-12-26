<script setup lang="ts">
import { ArrowRight, Radio } from 'lucide-vue-next';
import type {
  AgentV2CommunicationSimMode,
  AgentV2CommunicationSimulationRecord,
} from '@/types/agentV2';

withDefaults(defineProps<{
  records?: AgentV2CommunicationSimulationRecord[];
  runIndex?: number;
  showHeader?: boolean;
}>(), {
  records: () => [],
  showHeader: false,
});

const MODE_STYLE_MAP: Record<AgentV2CommunicationSimMode, { label: string; badgeClass: string }> = {
  DryRun: {
    label: '预演 · 未触真机',
    badgeClass: 'border-info/30 bg-info-soft text-info-soft-fg',
  },
  VirtualLive: {
    label: '虚拟设备实测',
    badgeClass: 'border-ok/30 bg-ok-soft text-ok-soft-fg',
  },
  SkippedBranch: {
    label: '未命中分支',
    badgeClass: 'border-border bg-surface-2 text-fg-subtle',
  },
  Blocked: {
    label: '已拦截',
    badgeClass: 'border-ng/30 bg-ng-soft text-ng-soft-fg',
  },
};

function resolveModeMeta(mode: AgentV2CommunicationSimMode): { label: string; badgeClass: string } {
  return MODE_STYLE_MAP[mode] ?? {
    label: String(mode),
    badgeClass: 'border-border bg-surface-2 text-fg-muted',
  };
}

function formatEndpoint(rec: AgentV2CommunicationSimulationRecord): string {
  return [rec.protocol, rec.profileId].filter(Boolean).join(' / ');
}

function formatOperation(rec: AgentV2CommunicationSimulationRecord): string {
  return [rec.target, rec.operation].filter(Boolean).join(' · ');
}

interface PayloadSegment {
  key: string;
  label: string;
  value: string;
  toneClass: string;
}

function buildPayloadSegments(rec: AgentV2CommunicationSimulationRecord): PayloadSegment[] {
  const segs: PayloadSegment[] = [];
  if (rec.resolvedValue) {
    segs.push({ key: 'val', label: '值', value: rec.resolvedValue, toneClass: 'text-fg' });
  }
  if (rec.encodedPreview) {
    segs.push({ key: 'enc', label: '报文', value: rec.encodedPreview, toneClass: 'text-fg-muted' });
  }
  if (rec.responsePreview) {
    segs.push({ key: 'res', label: '回包', value: rec.responsePreview, toneClass: 'text-ok-soft-fg' });
  }
  if (rec.errorMessage) {
    segs.push({ key: 'err', label: '错误', value: rec.errorMessage, toneClass: 'text-ng-soft-fg' });
  }
  if (rec.note) {
    segs.push({ key: 'note', label: '备注', value: rec.note, toneClass: 'text-fg-subtle' });
  }
  return segs;
}
</script>

<template>
  <div
    v-if="records.length > 0"
    class="min-w-0 space-y-1.5 rounded-xl border border-[var(--cv-hairline)] bg-toolbar/45 p-2.5"
    data-testid="agent-comm-sim-card"
  >
    <div v-if="showHeader" class="flex items-center justify-between gap-2 text-[11px] text-fg-muted">
      <span class="inline-flex items-center gap-1.5 font-medium">
        <Radio class="size-3 shrink-0 text-fg-subtle" />
        <span>通讯预演 / 联调明细{{ runIndex ? `（#${runIndex}）` : '' }}</span>
      </span>
      <span class="font-mono text-[10px] text-fg-subtle tabular-nums">{{ records.length }} 条</span>
    </div>

    <div class="space-y-1">
      <div
        v-for="(rec, idx) in records"
        :key="`${rec.nodeAlias}-${rec.profileId}-${rec.target}-${idx}`"
        class="min-w-0 space-y-1 rounded-lg border border-[var(--cv-hairline)] bg-surface/90 px-2.5 py-1.5 text-xs"
        :data-mode="rec.mode"
        data-testid="comm-sim-item"
      >
        <div class="flex min-w-0 flex-wrap items-center gap-x-1.5 gap-y-1">
          <span
            class="inline-flex shrink-0 items-center rounded-full border px-2 py-0.5 text-[10px] font-medium leading-none"
            :class="resolveModeMeta(rec.mode).badgeClass"
            data-testid="comm-sim-mode-badge"
          >
            {{ resolveModeMeta(rec.mode).label }}
          </span>

          <span class="font-medium text-fg">{{ rec.nodeName || rec.nodeAlias }}</span>

          <span v-if="formatEndpoint(rec)" class="font-mono text-[11px] text-fg-subtle">
            ({{ formatEndpoint(rec) }})
          </span>

          <template v-if="formatOperation(rec)">
            <ArrowRight class="size-3 shrink-0 text-fg-subtle" aria-hidden="true" />
            <span class="min-w-0 break-all font-mono text-[11px] text-fg-muted">
              {{ formatOperation(rec) }}
            </span>
          </template>

          <span
            v-if="!rec.isSuccess && rec.mode !== 'Blocked' && rec.mode !== 'SkippedBranch'"
            class="ml-auto shrink-0 font-mono text-[10px] font-medium text-ng-soft-fg"
          >
            失败
          </span>
        </div>

        <div
          v-if="buildPayloadSegments(rec).length > 0"
          class="flex min-w-0 flex-wrap items-center gap-x-3 gap-y-0.5 border-t border-border/50 pt-1 font-mono text-[11px] leading-snug"
          data-testid="comm-sim-payload"
        >
          <span
            v-for="seg in buildPayloadSegments(rec)"
            :key="seg.key"
            class="min-w-0 break-all"
            :class="seg.toneClass"
          >
            <span class="text-fg-subtle">{{ seg.label }}:</span> {{ seg.value }}
          </span>
        </div>
      </div>
    </div>
  </div>
</template>
