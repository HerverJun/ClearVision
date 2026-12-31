<script setup lang="ts">
import { computed } from 'vue';
import {
  DialogContent,
  DialogDescription,
  DialogOverlay,
  DialogPortal,
  DialogRoot,
  DialogTitle,
} from 'reka-ui';
import { AlertTriangle, FlaskConical, Loader2, PackageCheck, ShieldAlert, X } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import {
  getStationRuntimeStateLabel,
  type StationConfirmActionRequest,
} from '@/types/stations';

const props = defineProps<{
  open: boolean;
  request: StationConfirmActionRequest | null;
  busy?: boolean;
  errorMessage?: string;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  confirm: [];
}>();

const meta = computed(() => {
  switch (props.request?.kind) {
    case 'StopRuntime':
      return {
        title: '确认停止工站运行',
        subtitle: '高风险生产控制指令',
        impact: '可能中断当前工站检测节拍，并使正在执行的流程进入停止状态。请确认现场产线允许停机。',
        channelNote: '指令将立即下发并记录服务端审计日志。',
        confirmLabel: '确认停止运行',
        variant: 'danger' as const,
        tone: 'ng' as const,
      };
    case 'DeployProduction':
      return {
        title: '确认部署正式运行包',
        subtitle: '生产配置变更',
        impact: '向目标工站下发正式运行包，工站拉取并激活后将替换当前检测配置。',
        channelNote: '仅允许正式生产包通过此入口部署。',
        confirmLabel: '确认部署正式包',
        variant: 'primary' as const,
        tone: 'action' as const,
      };
    case 'DeployTest':
      return {
        title: '确认下发测试运行包',
        subtitle: '仅限联调与验收',
        impact: '将选定的测试包下发至目标工站，仅用于调试或验收，请勿在正式生产节拍中误操作。',
        channelNote: '测试包将通过远程调试通道下发，不会替换正式部署记录。',
        confirmLabel: '确认下发测试包',
        variant: 'secondary' as const,
        tone: 'warn' as const,
      };
    case 'RollbackPackage':
      return {
        title: '确认回滚工站运行包',
        subtitle: '高风险版本回退操作',
        impact: '将通知目标工站回退至上一可用运行包版本并重新加载执行环境，可能短暂中断当前节拍。',
        channelNote: '指令将立即下发并记录服务端审计日志。',
        confirmLabel: '确认回滚版本',
        variant: 'danger' as const,
        tone: 'warn' as const,
      };
    case 'CreateAndDeployTest':
    default:
      return {
        title: '确认生成并下发测试包',
        subtitle: '仅限联调与验收',
        impact: '将即时生成新的测试运行包并下发至目标工站，仅适用于联调或部署验收。',
        channelNote: '操作过程将全程留存服务端审计记录。',
        confirmLabel: '生成并下发',
        variant: 'secondary' as const,
        tone: 'warn' as const,
      };
  }
});

const stationDisplayName = computed(() => {
  const s = props.request?.station;
  if (!s) return '--';
  return s.stationName || s.lineName || s.machineName || s.stationId;
});

const stationStateLabel = computed(() => {
  if (!props.request) return '--';
  const online = props.request.isOnline ? '在线' : '离线';
  const runtime = getStationRuntimeStateLabel(props.request.station.runtimeState || props.request.station.state);
  return `${online} · ${runtime}`;
});

const packageSummary = computed(() => {
  const req = props.request;
  if (!req) return { label: '--', kindLabel: '--', isTest: false };
  if (req.kind === 'RollbackPackage') {
    return { label: '上一可用历史版本', kindLabel: '版本回滚', isTest: false };
  }
  if (req.kind === 'CreateAndDeployTest') {
    return { label: '将即时生成新测试包', kindLabel: '测试包', isTest: true };
  }
  if (req.targetPackage) {
    const pkg = req.targetPackage;
    const isTest = pkg.packageKind === 'Test';
    return {
      label: `${pkg.packageName || pkg.packageId} (v${pkg.packageVersion || '0'})`,
      kindLabel: isTest ? '测试包' : '正式包',
      isTest,
    };
  }
  return {
    label: req.station.packageName || req.station.packageId || '当前未加载运行包',
    kindLabel: '当前运行包',
    isTest: false,
  };
});

function handleOpenChange(nextOpen: boolean): void {
  if (props.busy && !nextOpen) return;
  emit('update:open', nextOpen);
}
</script>

<template>
  <DialogRoot :open="open" @update:open="handleOpenChange">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
      <DialogContent
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] w-[min(460px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-xl border p-5 focus:outline-none"
        data-testid="station-command-confirm-dialog"
      >
        <div class="flex items-start justify-between gap-3">
          <div class="flex items-center gap-2.5">
            <div
              class="grid size-8 place-items-center rounded-md border"
              :class="
                meta.tone === 'ng'
                  ? 'border-ng/30 bg-ng-soft text-ng'
                  : meta.tone === 'warn'
                    ? 'border-warn/35 bg-warn-soft text-warn'
                    : 'border-action/30 bg-action-soft text-action'
              "
            >
              <ShieldAlert v-if="meta.tone === 'ng'" class="size-4" />
              <FlaskConical v-else-if="meta.tone === 'warn'" class="size-4" />
              <PackageCheck v-else class="size-4" />
            </div>
            <div>
              <DialogTitle class="text-sm font-semibold text-fg">{{ meta.title }}</DialogTitle>
              <DialogDescription class="text-xs text-fg-subtle">{{ meta.subtitle }}</DialogDescription>
            </div>
          </div>
          <button
            type="button"
            aria-label="关闭"
            :disabled="busy"
            class="grid size-7 place-items-center rounded-md text-fg-subtle transition-colors hover:bg-toolbar hover:text-fg cursor-pointer disabled:opacity-40"
            @click="handleOpenChange(false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <div v-if="request" class="mt-4 grid gap-3">
          <dl class="grid gap-1.5 rounded-lg border border-border bg-toolbar/70 px-3 py-2.5 text-xs">
            <div class="flex items-center justify-between gap-2">
              <dt class="shrink-0 text-fg-subtle">目标工站</dt>
              <dd class="truncate font-semibold text-fg" data-testid="confirm-station-name">
                {{ stationDisplayName }}
              </dd>
            </div>
            <div class="flex items-center justify-between gap-2">
              <dt class="shrink-0 text-fg-subtle">工站标识</dt>
              <dd class="truncate font-mono text-xs text-fg-muted" data-testid="confirm-station-id">
                {{ request.station.stationId }}
              </dd>
            </div>
            <div class="flex items-center justify-between gap-2">
              <dt class="shrink-0 text-fg-subtle">当前状态</dt>
              <dd class="font-medium" :class="request.isOnline ? 'text-ok-soft-fg' : 'text-ng-soft-fg'">
                {{ stationStateLabel }}
              </dd>
            </div>
            <div class="flex items-start justify-between gap-2">
              <dt class="shrink-0 text-fg-subtle">目标运行包</dt>
              <dd class="text-right text-xs text-fg break-all" data-testid="confirm-package-label">
                {{ packageSummary.label }}
              </dd>
            </div>
            <div class="flex items-center justify-between gap-2">
              <dt class="shrink-0 text-fg-subtle">包类型</dt>
              <dd>
                <span
                  class="inline-flex rounded border px-1.5 py-0.5 text-[11px] font-semibold"
                  :class="
                    packageSummary.isTest
                      ? 'border-warn/35 bg-warn-soft text-warn-soft-fg'
                      : 'border-info/30 bg-info-soft text-info-soft-fg'
                  "
                  data-testid="confirm-package-kind"
                >
                  {{ packageSummary.kindLabel }}
                </span>
              </dd>
            </div>
          </dl>

          <div
            class="flex items-start gap-2 rounded-lg border px-3 py-2 text-xs leading-relaxed"
            :class="
              meta.tone === 'ng'
                ? 'border-ng/30 bg-ng-soft text-ng-soft-fg'
                : 'border-warn/35 bg-warn-soft text-warn-soft-fg'
            "
          >
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0" />
            <div class="grid gap-1">
              <span>{{ meta.impact }}</span>
              <span class="opacity-85">{{ meta.channelNote }}</span>
            </div>
          </div>

          <div
            v-if="errorMessage"
            class="flex items-start gap-2 rounded-lg border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
            role="alert"
            data-testid="station-confirm-error"
          >
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
            <span>{{ errorMessage }}</span>
          </div>

          <div class="mt-1 flex items-center justify-end gap-2">
            <UiButton
              type="button"
              variant="secondary"
              size="sm"
              :disabled="busy"
              data-testid="station-confirm-cancel"
              @click="handleOpenChange(false)"
            >
              取消
            </UiButton>
            <UiButton
              type="button"
              :variant="meta.variant"
              size="sm"
              :disabled="busy"
              data-testid="station-confirm-submit"
              @click="emit('confirm')"
            >
              <Loader2 v-if="busy" class="size-3.5 animate-spin" />
              <span>{{ busy ? '派发中...' : meta.confirmLabel }}</span>
            </UiButton>
          </div>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
