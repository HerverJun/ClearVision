<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { useRouter } from 'vue-router';
import { Activity, AlertTriangle, Radio, RefreshCw, Search, Server, Settings, Timer } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useStationsStore } from '@/stores/stations';
import { Capabilities } from '@/lib/permissions';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import UiTabs, { type UiTabItem } from '@/components/ui/UiTabs.vue';
import StationFleetGrid from '@/components/stations/StationFleetGrid.vue';
import StationInspectorDrawer from '@/components/stations/StationInspectorDrawer.vue';
import StationCommandConfirmDialog from '@/components/stations/StationCommandConfirmDialog.vue';
import type {
  StationCommandType,
  StationConfirmActionRequest,
  StationFleetFilter,
} from '@/types/stations';

const router = useRouter();
const auth = useAuthStore();
const stationsStore = useStationsStore();

const keyword = ref('');
const statusFilter = ref<StationFleetFilter>('all');
const loadError = ref('');
const drawerOpen = ref(false);
const confirmOpen = ref(false);
const confirmRequest = ref<StationConfirmActionRequest | null>(null);
const confirmError = ref('');

// 严格对齐 5 项 Capabilities.STATION_*，写权限靠 UI 禁用 + 后端 403 兜底
const canReadSensitive = computed(() => auth.hasCapability(Capabilities.STATION_SENSITIVE_READ));
const canReadPackages = computed(() => auth.hasCapability(Capabilities.STATION_PACKAGES_READ));
const canCreateCommands = computed(() => auth.hasCapability(Capabilities.STATION_COMMANDS_CREATE));
const canDeployPackages = computed(() => auth.hasCapability(Capabilities.STATION_PACKAGES_DEPLOY));
const canCreateTestPackages = computed(() => auth.hasCapability(Capabilities.STATION_TEST_PACKAGES_CREATE));

const filteredStations = computed(() => {
  const q = keyword.value.trim().toLowerCase();
  return stationsStore.stations.filter((station) => {
    const online = stationsStore.isStationOnline(station);
    if (statusFilter.value === 'online' && !online) return false;
    if (statusFilter.value === 'offline' && online) return false;
    if (!q) return true;
    return (
      station.stationId.toLowerCase().includes(q) ||
      station.stationName.toLowerCase().includes(q) ||
      (station.lineName ?? '').toLowerCase().includes(q)
    );
  });
});

const summaryKpis = computed(() => {
  const total = stationsStore.stations.length;
  const online = stationsStore.onlineCount;
  const offline = stationsStore.offlineCount;
  const faulted = stationsStore.stations.filter(
    (s) => !stationsStore.isStationOnline(s) || s.runtimeState.toLowerCase() === 'faulted'
  ).length;
  const stats = stationsStore.summary?.outcomeStatistics;
  const ok = stats?.ok ?? stationsStore.stations.reduce((acc, s) => acc + s.sessionOutcomeStatistics.ok, 0);
  const ng = stats?.ng ?? stationsStore.stations.reduce((acc, s) => acc + s.sessionOutcomeStatistics.ng, 0);
  const failures = stats?.executionFailures ?? stationsStore.stations.reduce((acc, s) => acc + s.sessionOutcomeStatistics.executionFailures, 0);
  const valid = ok + ng;
  const yieldText = valid > 0 ? `${Math.round((ok / valid) * 1000) / 10}%` : '--';
  const avgMs =
    stationsStore.summary?.averageExecutionTimeMs ??
    (total > 0 ? stationsStore.stations.reduce((acc, s) => acc + s.averageExecutionTimeMs, 0) / total : 0);
  return { total, online, offline, faulted, ok, ng, failures, yieldText, avgMs };
});

const streamBadge = computed(() => {
  switch (stationsStore.streamStatus) {
    case 'streaming':
      return { label: '实时流已连接', cls: 'border-ok/30 bg-ok-soft text-ok-soft-fg', dot: 'bg-ok animate-pulse' };
    case 'connecting':
      return { label: '连接中...', cls: 'border-info/30 bg-info-soft text-info-soft-fg', dot: 'bg-info animate-pulse' };
    case 'reconnecting':
      return { label: '断线重连中', cls: 'border-warn/35 bg-warn-soft text-warn-soft-fg', dot: 'bg-warn animate-pulse' };
    case 'error':
      return { label: '连接异常', cls: 'border-ng/30 bg-ng-soft text-ng-soft-fg', dot: 'bg-ng' };
    default:
      return { label: '未连接', cls: 'border-border bg-toolbar text-fg-subtle', dot: 'bg-fg-subtle' };
  }
});

const selectedIsOnline = computed(() => stationsStore.isStationOnline(stationsStore.selectedStation));

const fleetFilterTabs = computed<UiTabItem[]>(() => [
  { value: 'all', label: '全部', count: summaryKpis.value.total, testId: 'filter-all' },
  {
    value: 'online',
    label: '在线',
    count: summaryKpis.value.online,
    testId: 'filter-online',
    activeClass: 'data-[state=active]:text-ok-soft-fg',
  },
  {
    value: 'offline',
    label: '离线',
    count: summaryKpis.value.offline,
    testId: 'filter-offline',
    activeClass: 'data-[state=active]:text-ng-soft-fg',
  },
]);

async function refreshAll(): Promise<void> {
  loadError.value = '';
  try {
    await stationsStore.loadFleet();
    if (canReadPackages.value) {
      await stationsStore.loadPackages().catch(() => {});
    }
    if (drawerOpen.value && stationsStore.selectedStationId) {
      await stationsStore.selectStation(stationsStore.selectedStationId, {
        canReadSensitive: canReadSensitive.value,
      });
    }
  } catch (err) {
    if (isStaleSessionError(err)) return;
    loadError.value = describeApiError(err, '加载工位监控数据失败');
    pushToast(loadError.value, 'error');
  }
}

async function handleSelectStation(stationId: string): Promise<void> {
  drawerOpen.value = true;
  try {
    await stationsStore.selectStation(stationId, { canReadSensitive: canReadSensitive.value });
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '加载工位详情失败'), 'error');
  }
}

function handleDrawerOpenChange(nextOpen: boolean): void {
  drawerOpen.value = nextOpen;
  if (!nextOpen) {
    void stationsStore.selectStation(null);
  }
}

async function handleRefreshPackages(): Promise<void> {
  try {
    await stationsStore.loadPackages();
    pushToast('运行包列表已刷新', 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '刷新运行包列表失败'), 'error');
  }
}

async function handleSendDirectCommand(payload: { commandType: StationCommandType; payloadJson?: string }): Promise<void> {
  const stationId = stationsStore.selectedStationId;
  if (!stationId) return;
  try {
    const cmd = await stationsStore.sendCommand(stationId, payload.commandType, payload.payloadJson ?? '{}');
    pushToast(`指令 ${payload.commandType} 已下发（ID: ${cmd.commandId || '--'}）`, 'success');
    await stationsStore.selectStation(stationId, { canReadSensitive: canReadSensitive.value }).catch(() => {});
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, `下发 ${payload.commandType} 指令失败`), 'error');
  }
}

function handleRequestConfirm(req: StationConfirmActionRequest): void {
  confirmRequest.value = req;
  confirmError.value = '';
  confirmOpen.value = true;
}

async function handleExecuteConfirmedAction(): Promise<void> {
  const req = confirmRequest.value;
  if (!req) return;
  confirmError.value = '';
  const stationId = req.station.stationId;
  try {
    if (req.kind === 'StopRuntime') {
      const cmd = await stationsStore.sendCommand(stationId, 'StopRuntime', {});
      pushToast(`停止运行指令已下发（ID: ${cmd.commandId}）`, 'success');
    } else if (req.kind === 'DeployProduction' && req.targetPackage) {
      const cmd = await stationsStore.deployProductionPackage(stationId, req.targetPackage);
      pushToast(`正式包部署指令已下发（ID: ${cmd.commandId}）`, 'success');
    } else if (req.kind === 'DeployTest' && req.targetPackage) {
      const cmd = await stationsStore.deployTestPackage(stationId, req.targetPackage);
      pushToast(`测试包下发指令已发送（ID: ${cmd.commandId}）`, 'success');
    } else if (req.kind === 'CreateAndDeployTest') {
      const { pkg, command } = await stationsStore.createAndDeployTestPackage(stationId);
      pushToast(`已生成测试包 ${pkg.packageId} 并通过指令通道下发（ID: ${command.commandId}）`, 'success');
    }
    confirmOpen.value = false;
    confirmRequest.value = null;
    await stationsStore.selectStation(stationId, { canReadSensitive: canReadSensitive.value }).catch(() => {});
  } catch (err) {
    if (isStaleSessionError(err)) {
      confirmOpen.value = false;
      return;
    }
    confirmError.value = describeApiError(err, '执行高危工站指令失败');
  }
}

function formatMs(ms: number): string {
  if (!Number.isFinite(ms) || ms <= 0) return '--';
  return ms >= 1000 ? `${(ms / 1000).toFixed(2)} s` : `${Math.round(ms)} ms`;
}

onMounted(() => {
  void refreshAll();
  stationsStore.connectEvents({ canReadSensitive: canReadSensitive.value });
});

onBeforeUnmount(() => {
  stationsStore.stopStream();
});
</script>

<template>
  <div class="flex h-full flex-col overflow-hidden bg-bg p-3" data-testid="stations-view">
    <div class="flex h-full flex-col overflow-hidden rounded-lg border border-border bg-surface">
      <!-- Top Toolbar -->
      <div class="flex shrink-0 flex-wrap items-center justify-between gap-3 border-b border-border px-4 py-3">
        <div class="flex flex-wrap items-center gap-2.5 min-w-0">
          <div class="flex items-center gap-2">
            <Server class="size-4.5 text-action" />
            <h1 class="text-base font-semibold text-fg">工位监控</h1>
          </div>

          <span
            class="inline-flex items-center gap-1.5 rounded-full border px-2.5 py-0.5 text-xs font-medium"
            :class="streamBadge.cls"
            :title="stationsStore.lastStreamError || `离线超时阈值 ${stationsStore.offlineThresholdSeconds}s`"
            data-testid="stations-stream-status"
          >
            <span class="size-2 rounded-full" :class="streamBadge.dot" />
            <span>{{ streamBadge.label }}</span>
          </span>

          <div class="relative w-56 sm:w-64">
            <Search class="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-fg-subtle" />
            <input
              v-model="keyword"
              type="text"
              placeholder="搜索工位名称、ID 或产线..."
              data-testid="stations-search-input"
              class="h-9 w-full rounded-md border border-border bg-toolbar pl-9 pr-3 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
            />
          </div>
        </div>

        <div class="flex flex-wrap items-center gap-2">
          <!-- 在线/离线筛选 -->
          <UiTabs
            :model-value="statusFilter"
            :items="fleetFilterTabs"
            variant="segmented"
            aria-label="工位状态筛选"
            @update:model-value="(v) => (statusFilter = v as StationFleetFilter)"
          />

          <UiButton
            variant="secondary"
            size="sm"
            :disabled="stationsStore.loadingFleet"
            data-testid="btn-refresh-stations"
            @click="refreshAll"
          >
            <RefreshCw class="size-3.5" :class="stationsStore.loadingFleet && 'animate-spin'" />
            <span class="hidden sm:inline">刷新</span>
          </UiButton>
        </div>
      </div>

      <!-- Summary KPI Strip -->
      <section class="grid shrink-0 grid-cols-2 gap-3 border-b border-border bg-toolbar/60 px-4 py-3 lg:grid-cols-4">
        <article class="rounded-lg border border-border bg-surface px-4 py-3 cv-shadow-card">
          <div class="flex items-center justify-between text-[13px] text-fg-muted">
            <span>在线工位</span>
            <Radio class="size-4 text-ok" />
          </div>
          <div class="mt-1 font-mono text-xl font-bold tabular-nums text-fg">
            {{ summaryKpis.online }} <span class="text-sm font-normal text-fg-subtle">/ {{ summaryKpis.total }}</span>
          </div>
          <div class="mt-0.5 text-xs text-fg-subtle">{{ summaryKpis.offline }} 个离线 · 阈值 {{ stationsStore.offlineThresholdSeconds }}s</div>
        </article>

        <article class="rounded-lg border border-border bg-surface px-4 py-3 cv-shadow-card">
          <div class="flex items-center justify-between text-[13px] text-fg-muted">
            <span>告警 / 故障</span>
            <AlertTriangle class="size-4" :class="summaryKpis.faulted > 0 ? 'text-warn' : 'text-fg-subtle'" />
          </div>
          <div class="mt-1 font-mono text-xl font-bold tabular-nums" :class="summaryKpis.faulted > 0 ? 'text-warn-soft-fg' : 'text-fg'">
            {{ summaryKpis.faulted }}
          </div>
          <div class="mt-0.5 text-xs text-fg-subtle">离线或运行态异常工位</div>
        </article>

        <article class="rounded-lg border border-border bg-surface px-4 py-3 cv-shadow-card">
          <div class="flex items-center justify-between text-[13px] text-fg-muted">
            <span>集群良率</span>
            <Activity class="size-4 text-info" />
          </div>
          <div class="mt-1 font-mono text-xl font-bold tabular-nums text-fg">{{ summaryKpis.yieldText }}</div>
          <div class="mt-0.5 text-xs font-mono tabular-nums text-fg-subtle">
            {{ summaryKpis.ok }} OK / {{ summaryKpis.ng }} NG · {{ summaryKpis.failures }} 异常
          </div>
        </article>

        <article class="rounded-lg border border-border bg-surface px-4 py-3 cv-shadow-card">
          <div class="flex items-center justify-between text-[13px] text-fg-muted">
            <span>平均节拍</span>
            <Timer class="size-4 text-action" />
          </div>
          <div class="mt-1 font-mono text-xl font-bold tabular-nums text-fg">{{ formatMs(summaryKpis.avgMs) }}</div>
          <div class="mt-0.5 text-xs text-fg-subtle">每 5s 自动刷新心跳相对时间</div>
        </article>
      </section>

      <!-- Main Fleet Grid -->
      <div class="flex-1 overflow-y-auto p-4">
        <div
          v-if="loadError"
          class="mb-4 rounded-md border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
          data-testid="stations-load-error"
        >
          {{ loadError }}
        </div>

        <StationFleetGrid
          :stations="filteredStations"
          :selected-station-id="stationsStore.selectedStationId"
          :offline-threshold-seconds="stationsStore.offlineThresholdSeconds"
          :now-ms="stationsStore.nowMs"
          :loading="stationsStore.loadingFleet"
          :empty-hint="keyword.trim() || statusFilter !== 'all' ? '尝试调整搜索关键词或在线/离线筛选条件。' : undefined"
          @select="handleSelectStation"
        >
          <template v-if="!keyword.trim() && statusFilter === 'all'" #empty-action>
            <UiButton
              variant="secondary"
              size="sm"
              data-testid="btn-stations-goto-settings"
              @click="router.push({ path: '/settings', query: { tab: 'station' } })"
            >
              <Settings class="size-3.5" />
              <span>前往工站通讯设置</span>
            </UiButton>
          </template>
        </StationFleetGrid>
      </div>
    </div>

    <StationInspectorDrawer
      :open="drawerOpen"
      :station="stationsStore.selectedStation"
      :is-online="selectedIsOnline"
      :health="stationsStore.selectedHealth"
      :results="stationsStore.selectedResults"
      :logs="stationsStore.selectedLogs"
      :commands="stationsStore.selectedCommands"
      :audits="stationsStore.selectedAudits"
      :production-packages="stationsStore.productionPackages"
      :test-packages="stationsStore.testPackages"
      :loading-detail="stationsStore.loadingDetail"
      :loading-packages="stationsStore.loadingPackages"
      :command-busy="stationsStore.commandBusy"
      :now-ms="stationsStore.nowMs"
      :can-read-sensitive="canReadSensitive"
      :can-read-packages="canReadPackages"
      :can-create-commands="canCreateCommands"
      :can-deploy-packages="canDeployPackages"
      :can-create-test-packages="canCreateTestPackages"
      @update:open="handleDrawerOpenChange"
      @refresh="stationsStore.selectedStationId && handleSelectStation(stationsStore.selectedStationId)"
      @open-results="(stationId) => { drawerOpen = false; void router.push({ name: 'results', query: { stationId } }); }"
      @refresh-packages="handleRefreshPackages"
      @send-command="handleSendDirectCommand"
      @request-confirm="handleRequestConfirm"
    />

    <StationCommandConfirmDialog
      v-model:open="confirmOpen"
      :request="confirmRequest"
      :busy="stationsStore.commandBusy"
      :error-message="confirmError"
      @confirm="handleExecuteConfirmedAction"
    />
  </div>
</template>
