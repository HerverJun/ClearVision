<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { DialogDescription, DialogTitle } from 'reka-ui';
import {
  AlertTriangle,
  FileText,
  FlaskConical,
  History,
  PackageCheck,
  Play,
  Radio,
  RefreshCw,
  RotateCcw,
  ScrollText,
  SlidersHorizontal,
  Square,
  Terminal,
  Undo2,
} from 'lucide-vue-next';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiButton from '@/components/ui/UiButton.vue';
import UiDrawer from '@/components/ui/UiDrawer.vue';
import UiSelect, { type UiSelectOption } from '@/components/ui/UiSelect.vue';
import StationAlarmsPanel from '@/components/stations/StationAlarmsPanel.vue';
import StationResultsSection from '@/components/stations/StationResultsSection.vue';
import StationSensitivePanels from '@/components/stations/StationSensitivePanels.vue';
import StationSiteProfileForm from '@/components/stations/StationSiteProfileForm.vue';
import {
  formatRelativeTime,
  getStationCardSeverity,
  getStationRuntimeStateLabel,
  type StationAlarmRecord,
  type StationAuditRecord,
  type StationCommandRecord,
  type StationCommandType,
  type StationConfirmActionRequest,
  type StationHealthRecord,
  type StationLogRecord,
  type StationPackageManifest,
  type StationResultGapRecord,
  type StationResultRecord,
  type StationStatus,
} from '@/types/stations';

type DrawerTab = 'overview' | 'results' | 'commands' | 'logs';

const props = withDefaults(
  defineProps<{
    open: boolean;
    station: StationStatus | null;
    isOnline: boolean;
    health: StationHealthRecord[];
    results: StationResultRecord[];
    logs: StationLogRecord[];
    commands: StationCommandRecord[];
    audits: StationAuditRecord[];
    alarms?: StationAlarmRecord[];
    resultGaps?: StationResultGapRecord[];
    productionPackages: StationPackageManifest[];
    testPackages: StationPackageManifest[];
    loadingDetail: boolean;
    loadingPackages: boolean;
    commandBusy: boolean;
    alarmBusy?: boolean;
    detailError?: string | null;
    nowMs: number;
    canReadSensitive: boolean;
    canReadPackages: boolean;
    canCreateCommands: boolean;
    canDeployPackages: boolean;
    canCreateTestPackages: boolean;
  }>(),
  {
    alarms: () => [],
    resultGaps: () => [],
    alarmBusy: false,
    detailError: null,
  }
);

const productionPackageOptions = computed<UiSelectOption[]>(() =>
  props.productionPackages.map((pkg) => ({
    value: pkg.packageId,
    label: pkg.packageName,
    description: pkg.packageId,
    badge: `v${pkg.packageVersion}`,
  }))
);

const testPackageOptions = computed<UiSelectOption[]>(() =>
  props.testPackages.map((pkg) => ({
    value: pkg.packageId,
    label: pkg.packageName,
    description: pkg.packageId,
    badge: `v${pkg.packageVersion}`,
  }))
);

const emit = defineEmits<{
  'update:open': [value: boolean];
  refresh: [];
  'open-results': [stationId: string];
  'refresh-packages': [];
  'send-command': [payload: { commandType: StationCommandType; payloadJson?: string }];
  'request-confirm': [request: StationConfirmActionRequest];
  'ack-alarm': [alarmId: string];
  'ack-gap': [gapId: string];
}>();

const activeTab = ref<DrawerTab>('overview');
const selectedProdId = ref('');
const selectedTestId = ref('');
const siteProfileOpen = ref(false);

function resetTransientState(): void {
  activeTab.value = 'overview';
  siteProfileOpen.value = false;
}

// 切换工站或关闭抽屉时重置标签与未发送的配置草稿，防止串工站误操作
watch(
  () => [props.open, props.station?.stationId] as const,
  ([open, nextId], prev) => {
    if (!open || (prev && prev[1] && nextId && prev[1] !== nextId)) {
      resetTransientState();
    }
  }
);

watch(
  () => props.canReadSensitive,
  (allowed) => {
    if (!allowed && (activeTab.value === 'logs' || activeTab.value === 'commands')) {
      activeTab.value = 'overview';
    }
  }
);

watch(
  () => props.productionPackages,
  (list) => {
    if (!list.some((p) => p.packageId === selectedProdId.value)) {
      selectedProdId.value = list[0]?.packageId ?? '';
    }
  },
  { immediate: true }
);

watch(
  () => props.testPackages,
  (list) => {
    if (!list.some((p) => p.packageId === selectedTestId.value)) {
      selectedTestId.value = list[0]?.packageId ?? '';
    }
  },
  { immediate: true }
);

const selectedProductionPackage = computed(
  () => props.productionPackages.find((p) => p.packageId === selectedProdId.value) ?? null
);
const selectedTestPackage = computed(
  () => props.testPackages.find((p) => p.packageId === selectedTestId.value) ?? null
);

const headerStatus = computed(() => {
  if (!props.station) return { tone: 'neutral' as const, label: '--' };
  if (!props.isOnline) return { tone: 'neutral' as const, label: '离线' };
  const severity = getStationCardSeverity(props.station, props.isOnline);
  const runtimeLabel = getStationRuntimeStateLabel(props.station.runtimeState || props.station.state);
  if (severity === 'critical') return { tone: 'ng' as const, label: `异常 · ${runtimeLabel}` };
  if (severity === 'warning') return { tone: 'warn' as const, label: `告警 · ${runtimeLabel}` };
  return { tone: 'ok' as const, label: `在线 · ${runtimeLabel}` };
});

function handleApplySiteProfile(payloadJson: string): void {
  emit('send-command', { commandType: 'ApplySiteProfile', payloadJson });
}

function triggerHighRisk(
  kind: StationConfirmActionRequest['kind'],
  targetPackage: StationPackageManifest | null = null
): void {
  if (!props.station) return;
  emit('request-confirm', {
    kind,
    station: props.station,
    isOnline: props.isOnline,
    targetPackage,
  });
}

function tabCls(tab: DrawerTab): string {
  return activeTab.value === tab
    ? 'border-action text-fg font-semibold'
    : 'border-transparent text-fg-muted hover:text-fg';
}
</script>

<template>
  <UiDrawer
    :open="open"
    :title="station?.stationName || station?.stationId || '工位详情'"
    size="lg"
    test-id="station-inspector-drawer"
    header-class="bg-surface py-3.5"
    content-class="bg-bg"
    body-class="p-4"
    @update:open="(v) => emit('update:open', v)"
  >
    <template #header>
      <div class="flex items-center gap-2">
        <DialogTitle class="truncate text-base font-semibold text-fg">
          {{ station?.stationName || station?.stationId || '工位详情' }}
        </DialogTitle>
        <UiBadge :tone="headerStatus.tone" dot class="shrink-0 font-semibold">
          {{ headerStatus.label }}
        </UiBadge>
      </div>
      <DialogDescription class="mt-0.5 flex flex-wrap items-center gap-2 font-mono text-xs text-fg-subtle">
        <span>{{ station?.stationId || '--' }}</span>
        <span v-if="station?.lineName">· {{ station.lineName }}</span>
        <span>· 心跳 {{ formatRelativeTime(station?.lastSeenAtUtc, nowMs) }}</span>
      </DialogDescription>
    </template>

    <template #header-actions>
      <UiButton
        v-if="station?.stationId"
        variant="ghost"
        size="xs"
        data-testid="btn-station-open-results"
        @click="emit('open-results', station.stationId)"
      >
        <History class="size-3" />
        <span>历史追溯</span>
      </UiButton>
      <UiButton variant="secondary" size="xs" :disabled="loadingDetail" @click="emit('refresh')">
        <RefreshCw class="size-3" :class="loadingDetail && 'animate-spin'" />
        <span>刷新</span>
      </UiButton>
    </template>

    <template #subheader>
      <nav class="flex shrink-0 items-center gap-4 border-b border-border bg-surface px-4" aria-label="工位详情标签">
        <button
          type="button"
          data-testid="drawer-tab-overview"
          class="inline-flex h-10 items-center gap-1.5 border-b-2 text-xs transition-colors cursor-pointer"
          :class="tabCls('overview')"
          @click="activeTab = 'overview'"
        >
          <SlidersHorizontal class="size-3.5" />
          <span>概览与控制</span>
        </button>
        <button
          type="button"
          data-testid="drawer-tab-results"
          class="inline-flex h-10 items-center gap-1.5 border-b-2 text-xs transition-colors cursor-pointer"
          :class="tabCls('results')"
          @click="activeTab = 'results'"
        >
          <Radio class="size-3.5" />
          <span>健康与结果 ({{ results.length }})</span>
        </button>
        <button
          v-if="canReadSensitive"
          type="button"
          data-testid="drawer-tab-commands"
          class="inline-flex h-10 items-center gap-1.5 border-b-2 text-xs transition-colors cursor-pointer"
          :class="tabCls('commands')"
          @click="activeTab = 'commands'"
        >
          <Terminal class="size-3.5" />
          <span>指令回执 ({{ commands.length }})</span>
        </button>
        <button
          v-if="canReadSensitive"
          type="button"
          data-testid="drawer-tab-logs"
          class="inline-flex h-10 items-center gap-1.5 border-b-2 text-xs transition-colors cursor-pointer"
          :class="tabCls('logs')"
          @click="activeTab = 'logs'"
        >
          <ScrollText class="size-3.5" />
          <span>日志与审计</span>
        </button>
      </nav>
    </template>

    <div
      v-if="detailError"
      class="mb-3 flex items-center gap-2 rounded-lg border border-warn/35 bg-warn-soft px-3 py-2 text-xs text-warn-soft-fg"
      data-testid="station-detail-error"
    >
      <AlertTriangle class="size-3.5 shrink-0 text-warn" />
      <span>{{ detailError }}</span>
    </div>

    <!-- Tab 1: 概览与控制 -->
    <div v-if="activeTab === 'overview' && station" class="grid gap-3.5">
      <section class="overflow-hidden rounded-xl border border-border bg-surface">
        <div class="grid grid-cols-2 divide-y divide-border/70 sm:grid-cols-3 sm:divide-x">
          <div class="px-3.5 py-2.5">
            <div class="text-[11px] text-fg-subtle">良品 / 不良</div>
            <div class="mt-0.5 font-mono text-sm font-semibold tabular-nums text-fg">
              <span class="text-ok-soft-fg">{{ station.sessionOutcomeStatistics.ok }}</span>
              <span class="mx-1 text-fg-subtle">/</span>
              <span class="text-ng-soft-fg">{{ station.sessionOutcomeStatistics.ng }}</span>
            </div>
          </div>
          <div class="px-3.5 py-2.5">
            <div class="text-[11px] text-fg-subtle">执行异常 / 无效</div>
            <div class="mt-0.5 font-mono text-sm font-semibold tabular-nums text-fg">
              {{ station.sessionOutcomeStatistics.executionFailures }}
              <span class="mx-1 text-fg-subtle">/</span>
              {{ station.sessionOutcomeStatistics.invalid }}
            </div>
          </div>
          <div class="col-span-2 px-3.5 py-2.5 sm:col-span-1">
            <div class="text-[11px] text-fg-subtle">会话良率</div>
            <div class="mt-0.5 font-mono text-sm font-semibold tabular-nums text-fg">
              {{ station.sessionOutcomeStatistics.validDecisions > 0 ? `${(station.sessionOutcomeStatistics.yieldRate * 100).toFixed(1)}%` : '--' }}
            </div>
          </div>
          <template v-if="canReadSensitive">
            <div class="col-span-2 border-t border-border/70 px-3.5 py-2.5 sm:col-span-1">
              <div class="text-[11px] text-fg-subtle">主机 / 客户端版本</div>
              <div class="mt-0.5 truncate font-mono text-xs text-fg">
                {{ station.machineName || '--' }} {{ station.clientVersion ? `(${station.clientVersion})` : '' }}
              </div>
            </div>
            <div class="col-span-2 border-t border-border/70 px-3.5 py-2.5">
              <div class="text-[11px] text-fg-subtle">当前运行包</div>
              <div class="mt-0.5 truncate text-xs font-medium text-fg" :title="station.packageId || ''">
                {{ station.packageName || station.packageId || '未加载' }}
              </div>
            </div>
          </template>
        </div>
        <p v-if="!canReadSensitive" class="border-t border-border/70 bg-toolbar/50 px-3.5 py-2 text-xs text-fg-subtle">
          当前为脱敏监控视图；查看日志、指令回执、审计与下发运行包需要工位管理权限。
        </p>
      </section>

      <!-- 远程控制命令 -->
      <section class="rounded-xl border border-border bg-surface p-3.5">
        <div class="mb-2.5 flex items-center justify-between">
          <h4 class="text-xs font-semibold text-fg">远程控制</h4>
          <span class="text-[11px] text-fg-subtle">操作记录将自动审计留痕</span>
        </div>
        <div class="flex flex-wrap items-center gap-2">
          <UiButton
            size="xs"
            :disabled="!canCreateCommands || commandBusy"
            :title="canCreateCommands ? '发送心跳探测' : '需要工位指令权限'"
            data-testid="cmd-ping"
            @click="emit('send-command', { commandType: 'Ping' })"
          >
            <Radio class="size-3" /> 探测连接
          </UiButton>
          <UiButton
            size="xs"
            :disabled="!canCreateCommands || commandBusy"
            :title="canCreateCommands ? '启动工站运行' : '需要工位指令权限'"
            data-testid="cmd-start-runtime"
            @click="emit('send-command', { commandType: 'StartRuntime' })"
          >
            <Play class="size-3" /> 启动运行
          </UiButton>
          <UiButton
            size="xs"
            :disabled="!canCreateCommands || commandBusy"
            :title="canCreateCommands ? '重新加载当前运行包' : '需要工位指令权限'"
            data-testid="cmd-reload-package"
            @click="emit('send-command', { commandType: 'ReloadPackage' })"
          >
            <RotateCcw class="size-3" /> 重载运行包
          </UiButton>
          <UiButton
            size="xs"
            :disabled="!canCreateCommands || commandBusy"
            :title="canCreateCommands ? '采集工站诊断日志' : '需要工位指令权限'"
            data-testid="cmd-collect-logs"
            @click="emit('send-command', { commandType: 'CollectLogs' })"
          >
            <FileText class="size-3" /> 采集日志
          </UiButton>
          <UiButton
            size="xs"
            variant="ghost"
            :disabled="!canCreateCommands || commandBusy"
            data-testid="cmd-toggle-site-profile"
            @click="siteProfileOpen = !siteProfileOpen"
          >
            站点配置
          </UiButton>
          <UiButton
            size="xs"
            variant="danger"
            :disabled="!canCreateCommands || !isOnline || commandBusy"
            :title="!canCreateCommands ? '需要工位指令权限' : !isOnline ? '工站离线，无法下发停机指令' : '停止工站运行（需二次确认）'"
            data-testid="cmd-stop-runtime"
            @click="triggerHighRisk('StopRuntime')"
          >
            <Square class="size-3" /> 停止运行
          </UiButton>
        </div>

        <StationSiteProfileForm
          v-if="siteProfileOpen"
          :station="station"
          :disabled="!canCreateCommands || commandBusy"
          @apply="handleApplySiteProfile"
        />
      </section>

      <StationAlarmsPanel
        :alarms="alarms"
        :result-gaps="resultGaps"
        :can-acknowledge="canCreateCommands"
        :can-read-sensitive="canReadSensitive"
        :busy="Boolean(alarmBusy)"
        :now-ms="nowMs"
        @ack-alarm="(id) => emit('ack-alarm', id)"
        @ack-gap="(id) => emit('ack-gap', id)"
      />

      <!-- 运行包下发区：正式包主按钮，测试包次按钮，视觉层级分明 -->
      <section class="grid gap-3 rounded-xl border border-border bg-surface p-3.5">
        <div class="flex items-center justify-between gap-2">
          <h4 class="text-xs font-semibold text-fg">运行包部署</h4>
          <div class="flex items-center gap-1.5">
            <UiButton
              size="xs"
              variant="secondary"
              :disabled="!canDeployPackages || !isOnline || commandBusy"
              :title="!canDeployPackages ? '需要正式包部署权限' : !isOnline ? '工站离线不可回滚' : '回滚至上一可用运行包（需二次确认）'"
              data-testid="cmd-rollback-package"
              @click="triggerHighRisk('RollbackPackage')"
            >
              <Undo2 class="size-3" /> 回滚上一版本
            </UiButton>
            <UiButton
              size="xs"
              variant="ghost"
              :disabled="!canReadPackages || loadingPackages"
              @click="emit('refresh-packages')"
            >
              <RefreshCw class="size-3" :class="loadingPackages && 'animate-spin'" /> 刷新列表
            </UiButton>
          </div>
        </div>

        <div class="rounded-lg border border-border bg-toolbar/45 p-3" data-testid="production-package-zone">
          <div class="mb-2 flex items-center justify-between gap-2">
            <div class="flex items-center gap-1.5 text-xs font-semibold text-fg">
              <PackageCheck class="size-3.5 text-info" />
              <span>正式运行包</span>
            </div>
            <span class="text-[11px] text-fg-subtle">用于产线正式生产</span>
          </div>
          <div class="flex flex-wrap items-center gap-2">
            <div class="min-w-0 flex-1">
              <UiSelect
                v-model="selectedProdId"
                :options="productionPackageOptions"
                size="sm"
                aria-label="选择正式运行包"
                :placeholder="productionPackages.length === 0 ? '暂无正式运行包' : '选择正式运行包...'"
                :disabled="!canReadPackages || productionPackages.length === 0"
                trigger-class="bg-surface"
              />
            </div>
            <UiButton
              size="sm"
              variant="primary"
              :disabled="!canDeployPackages || !canReadPackages || !isOnline || commandBusy || !selectedProductionPackage"
              :title="!canDeployPackages ? '需要正式包部署权限' : !isOnline ? '工站离线不可部署' : !selectedProductionPackage ? '暂无可用正式包' : '部署正式运行包（需二次确认）'"
              data-testid="btn-deploy-production"
              @click="triggerHighRisk('DeployProduction', selectedProductionPackage)"
            >
              部署正式包
            </UiButton>
          </div>
        </div>

        <div class="rounded-lg border border-border bg-toolbar/45 p-3" data-testid="test-package-zone">
          <div class="mb-2 flex items-center justify-between gap-2">
            <div class="flex items-center gap-1.5 text-xs font-semibold text-fg">
              <FlaskConical class="size-3.5 text-warn" />
              <span>测试运行包</span>
            </div>
            <span class="text-[11px] text-warn-soft-fg">仅限联调与验收</span>
          </div>
          <div class="flex flex-wrap items-center gap-2">
            <div class="min-w-0 flex-1">
              <UiSelect
                v-model="selectedTestId"
                :options="testPackageOptions"
                size="sm"
                aria-label="选择测试运行包"
                :placeholder="testPackages.length === 0 ? '暂无已有测试包' : '选择测试运行包...'"
                :disabled="!canReadPackages || testPackages.length === 0"
                trigger-class="bg-surface"
              />
            </div>
            <UiButton
              size="sm"
              variant="secondary"
              :disabled="!canCreateCommands || !canReadPackages || !isOnline || commandBusy || !selectedTestPackage"
              :title="!canCreateCommands ? '需要工位指令权限' : !isOnline ? '工站离线不可下发' : '下发选定测试包'"
              data-testid="btn-deploy-test"
              @click="triggerHighRisk('DeployTest', selectedTestPackage)"
            >
              下发测试包
            </UiButton>
            <UiButton
              size="sm"
              variant="secondary"
              :disabled="!canCreateTestPackages || !canCreateCommands || !isOnline || commandBusy"
              :title="!canCreateTestPackages || !canCreateCommands ? '需要测试包生成与指令权限' : !isOnline ? '工站离线不可下发' : '生成新测试包并下发（需二次确认）'"
              data-testid="btn-create-deploy-test"
              @click="triggerHighRisk('CreateAndDeployTest')"
            >
              生成并下发
            </UiButton>
          </div>
        </div>
      </section>
    </div>

    <!-- Tab 2: 健康与结果 -->
    <StationResultsSection
      v-else-if="activeTab === 'results'"
      :station="station"
      :health="health"
      :results="results"
      :can-read-sensitive="canReadSensitive"
      :now-ms="nowMs"
      :loading="loadingDetail"
    />

    <!-- Tab 3 & Tab 4: 指令回执时间线 / 日志与审计（仅敏感权限） -->
    <StationSensitivePanels
      v-else-if="(activeTab === 'commands' || activeTab === 'logs') && canReadSensitive"
      :mode="activeTab"
      :commands="commands"
      :logs="logs"
      :audits="audits"
      :now-ms="nowMs"
    />
  </UiDrawer>
</template>
