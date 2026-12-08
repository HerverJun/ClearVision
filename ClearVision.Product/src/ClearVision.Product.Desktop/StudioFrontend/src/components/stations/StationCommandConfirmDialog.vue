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
import type { StationConfirmActionRequest } from '@/types/stations';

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
        subtitle: '高风险生产控制指令（StopRuntime）',
        impact: '可能中断当前工站检测节拍，并使正在执行的流程进入停止状态。请确认现场产线允许停机。',
        channelNote: '通过 POST /stations/{id}/commands 下发 StopRuntime 指令。',
        confirmLabel: '确认停止运行',
        variant: 'danger' as const,
        tone: 'ng' as const,
      };
    case 'DeployProduction':
      return {
        title: '确认部署正式运行包',
        subtitle: '生产配置变更（正式包）',
        impact: '向目标工站下发正式运行包，工站轮询拉取并激活后将替换当前检测配置。',
        channelNote: '通过正式部署入口 POST /stations/{id}/deploy-package 下发（仅允许 Production 包）。',
        confirmLabel: '确认部署正式包',
        variant: 'primary' as const,
        tone: 'action' as const,
      };
    case 'DeployTest':
      return {
        title: '确认下发测试运行包',
        subtitle: '调试/验收专用（测试包）',
        impact: '将选定的测试包通过远程指令下发至目标工站，仅用于调试或验收，请勿在生产节拍中误操作。',
        channelNote: '通过远程指令通道 POST /stations/{id}/commands (DeployPackage) 下发，不经由正式部署入口。',
        confirmLabel: '确认下发测试包',
        variant: 'danger' as const,
        tone: 'warn' as const,
      };
    case 'CreateAndDeployTest':
    default:
      return {
        title: '确认生成并下发测试包',
        subtitle: '生成烟雾测试包并下发（测试包）',
        impact: '将先生成新的测试运行包，再通过远程指令通道下发至目标工站，仅适用于联调或部署验收。',
        channelNote: '依次调用 POST /station-packages/test 与 POST /stations/{id}/commands (DeployPackage)。',
        confirmLabel: '生成并下发测试包',
        variant: 'danger' as const,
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
  const runtime = props.request.station.runtimeState || props.request.station.state || 'Unknown';
  return `${online} · ${runtime}`;
});

const packageSummary = computed(() => {
  const req = props.request;
  if (!req) return { label: '--', kindLabel: '--', isTest: false };
  if (req.kind === 'CreateAndDeployTest') {
    return { label: '将即时生成新测试包（ClearVision Test Package）', kindLabel: '测试包 (Test)', isTest: true };
  }
  if (req.targetPackage) {
    const pkg = req.targetPackage;
    const isTest = pkg.packageKind === 'Test';
    return {
      label: `${pkg.packageName || pkg.packageId} (${pkg.packageVersion || 'v0'}) · ${pkg.packageId}`,
      kindLabel: isTest ? '测试包 (Test)' : '正式包 (Production)',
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
      <DialogOverlay class="cv-overlay-anim fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
      <DialogContent
        class="cv-dialog-anim fixed top-1/2 left-1/2 z-[160] w-[min(480px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none"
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
            class="grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
            @click="handleOpenChange(false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <div v-if="request" class="mt-4 grid gap-3">
          <dl class="grid gap-1.5 rounded-md border border-border bg-toolbar px-3 py-2.5 text-xs">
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
              <dd class="text-right font-mono text-xs text-fg break-all" data-testid="confirm-package-label">
                {{ packageSummary.label }}
              </dd>
            </div>
            <div class="flex items-center justify-between gap-2">
              <dt class="shrink-0 text-fg-subtle">包类型</dt>
              <dd>
                <span
                  class="inline-flex rounded border px-1.5 py-0.5 text-xs font-semibold"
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
            class="flex items-start gap-2 rounded-md border px-3 py-2 text-xs leading-relaxed"
            :class="
              meta.tone === 'ng'
                ? 'border-ng/30 bg-ng-soft text-ng-soft-fg'
                : 'border-warn/35 bg-warn-soft text-warn-soft-fg'
            "
          >
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0" />
            <div class="grid gap-1">
              <span>{{ meta.impact }}</span>
              <span class="text-xs opacity-85">{{ meta.channelNote }}</span>
            </div>
          </div>

          <p class="text-xs text-fg-subtle">
            该操作将由服务端审计记录操作人、时间戳与命令 ID。确认后立即派发。
          </p>

          <div
            v-if="errorMessage"
            class="flex items-start gap-2 rounded-md border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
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
