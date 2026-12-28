<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { useRouter } from 'vue-router';
import { m } from 'motion-v';
import { RefreshCw, Search, Settings } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useStationsStore } from '@/stores/stations';
import { Capabilities } from '@/lib/permissions';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { SPRING_SNAPPY } from '@/lib/motion';
import { pushToast } from '@/lib/toast';
import { getCurrentUiStyle, type StudioUiStyle } from '@/lib/uiStyle';
import { useAnimatedNumber } from '@/lib/useAnimatedNumber';
import UiButton from '@/components/ui/UiButton.vue';
import StationFleetGrid from '@/components/stations/StationFleetGrid.vue';
import StationInspectorDrawer from '@/components/stations/StationInspectorDrawer.vue';
import StationCommandConfirmDialog from '@/components/stations/StationCommandConfirmDialog.vue';
import {
  isStationAlert,
  type StationCommandType,
  type StationConfirmActionRequest,
  type StationFleetFilter,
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
const uiStyle = ref<StudioUiStyle>(getCurrentUiStyle());
function syncUiStyle(): void {
  uiStyle.value = getCurrentUiStyle();
}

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
  const alertCount = stationsStore.stations.filter((s) =>
    isStationAlert(s, stationsStore.isStationOnline(s))
  ).length;
  const stats = stationsStore.summary?.outcomeStatistics;
  const ok = stats?.ok ?? stationsStore.stations.reduce((acc, s) => acc + s.sessionOutcomeStatistics.ok, 0);
  const ng = stats?.ng ?? stationsStore.stations.reduce((acc, s) => acc + s.sessionOutcomeStatistics.ng, 0);
  const failures =
    stats?.executionFailures ??
    stationsStore.stations.reduce((acc, s) => acc + s.sessionOutcomeStatistics.executionFailures, 0);
  const valid = ok + ng;
  const yieldRate = valid > 0 ? (ok / valid) * 100 : null;
  const onlineStations = stationsStore.stations.filter((s) => stationsStore.isStationOnline(s));
  const onlineWeighted = onlineStations.reduce(
    (acc, s) => {
      if (s.recentResultCount > 0 && Number.isFinite(s.averageExecutionTimeMs) && s.averageExecutionTimeMs > 0) {
        acc.weightedMs += s.averageExecutionTimeMs * s.recentResultCount;
        acc.count += s.recentResultCount;
      }
      return acc;
    },
    { weightedMs: 0, count: 0 }
  );
  const onlineAvgFallback = onlineStations.filter(
    (s) => Number.isFinite(s.averageExecutionTimeMs) && s.averageExecutionTimeMs > 0
  );
  const avgMs =
    online === 0
      ? 0
      : onlineWeighted.count > 0
        ? onlineWeighted.weightedMs / onlineWeighted.count
        : onlineAvgFallback.length > 0
          ? onlineAvgFallback.reduce((acc, s) => acc + s.averageExecutionTimeMs, 0) / onlineAvgFallback.length
          : online === total && Number.isFinite(stationsStore.summary?.averageExecutionTimeMs)
            ? Math.max(0, stationsStore.summary!.averageExecutionTimeMs)
            : 0;
  const avgMsSubtitle =
    total === 0
      ? '接入工位后自动统计'
      : online === 0
        ? '当前无在线工位'
        : avgMs > 0
          ? '实时汇总各在线工位节拍'
          : '暂无在线工位执行记录';
  const onlineRatio = total > 0 ? Math.min(100, (online / total) * 100) : 0;
  const okRatio = valid > 0 ? (ok / valid) * 100 : 0;
  return { total, online, offline, alertCount, ok, ng, failures, valid, yieldRate, avgMs, avgMsSubtitle, onlineRatio, okRatio };
});

const animatedOnline = useAnimatedNumber(() => summaryKpis.value.online);
const animatedAlert = useAnimatedNumber(() => summaryKpis.value.alertCount);
const animatedYield = useAnimatedNumber(() => summaryKpis.value.yieldRate ?? 0);
const animatedAvgMs = useAnimatedNumber(() => summaryKpis.value.avgMs);

const yieldDisplay = computed(() =>
  summaryKpis.value.yieldRate === null ? '--' : `${animatedYield.value.toFixed(1)}%`
);

const avgMsDisplay = computed(() => {
  const raw = summaryKpis.value.avgMs;
  if (!Number.isFinite(raw) || raw <= 0) return { num: '--', unit: '' };
  if (raw >= 1000) return { num: (animatedAvgMs.value / 1000).toFixed(2), unit: 's' };
  return { num: `${Math.round(animatedAvgMs.value)}`, unit: 'ms' };
});

const streamBadge = computed(() => {
  switch (stationsStore.streamStatus) {
    case 'streaming':
      return { label: '实时同步', cls: 'bg-ok-soft text-ok-soft-fg', dot: 'bg-ok' };
    case 'connecting':
      return { label: '连接中', cls: 'bg-action-soft text-action-soft-fg', dot: 'bg-action animate-pulse' };
    case 'reconnecting':
      return { label: '重连中', cls: 'bg-warn-soft text-warn-soft-fg', dot: 'bg-warn animate-pulse' };
    case 'error':
      return { label: '通道异常', cls: 'bg-ng-soft text-ng-soft-fg', dot: 'bg-ng' };
    default:
      return { label: '未连接', cls: 'bg-toolbar text-fg-subtle', dot: 'bg-fg-subtle/60' };
  }
});

const selectedIsOnline = computed(() => stationsStore.isStationOnline(stationsStore.selectedStation));

const filterOptions = computed<Array<{ id: StationFleetFilter; label: string; count: number; testId: string }>>(() => [
  { id: 'all', label: '全部', count: summaryKpis.value.total, testId: 'filter-all' },
  { id: 'online', label: '在线', count: summaryKpis.value.online, testId: 'filter-online' },
  { id: 'offline', label: '离线', count: summaryKpis.value.offline, testId: 'filter-offline' },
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
    pushToast(`指令已下发（ID: ${cmd.commandId || '--'}）`, 'success');
    await stationsStore.selectStation(stationId, { canReadSensitive: canReadSensitive.value }).catch(() => {});
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '下发远程指令失败'), 'error');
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
      pushToast(`已生成测试包 ${pkg.packageId} 并下发（ID: ${command.commandId}）`, 'success');
    }
    confirmOpen.value = false;
    confirmRequest.value = null;
    await stationsStore.selectStation(stationId, { canReadSensitive: canReadSensitive.value }).catch(() => {});
  } catch (err) {
    if (isStaleSessionError(err)) {
      confirmOpen.value = false;
      return;
    }
    confirmError.value = describeApiError(err, '执行工站指令失败');
  }
}

onMounted(() => {
  syncUiStyle();
  window.addEventListener('cv:ui-style-changed', syncUiStyle);
  void refreshAll();
  stationsStore.connectEvents({ canReadSensitive: canReadSensitive.value });
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:ui-style-changed', syncUiStyle);
  stationsStore.stopStream();
});
</script>

<template>
  <div class="flex h-full flex-col overflow-hidden bg-bg" data-testid="stations-view">
    <div class="flex-1 overflow-y-auto px-5 pt-1.5 pb-6 sm:px-6">
      <div class="mx-auto flex max-w-[1600px] flex-col gap-4">
        <!-- Classic Fallback Title Header (omitted in macOS mode to eliminate duplicate title) -->
        <div v-if="uiStyle !== 'macos'" class="flex flex-wrap items-end justify-between gap-4 pt-2">
          <div class="min-w-0">
            <div class="flex items-center gap-3">
              <h1 class="text-[24px] font-semibold tracking-[-0.025em] text-fg leading-tight">工位监控</h1>
              <span
                class="inline-flex items-center gap-1.5 rounded-full px-2.5 py-1 text-xs font-medium shrink-0"
                :class="streamBadge.cls"
                :title="stationsStore.lastStreamError || `离线判定阈值 ${stationsStore.offlineThresholdSeconds}s`"
                data-testid="stations-stream-status"
              >
                <span class="size-1.5 rounded-full" :class="streamBadge.dot" />
                <span>{{ streamBadge.label }}</span>
              </span>
            </div>
            <p class="mt-1 text-[13px] text-fg-muted">实时监测产线工站在线状态、运行包部署与指令回执</p>
          </div>

          <UiButton
            variant="secondary"
            size="sm"
            class="rounded-full px-3.5"
            :disabled="stationsStore.loadingFleet"
            data-testid="btn-refresh-stations"
            @click="refreshAll"
          >
            <RefreshCw class="size-3.5" :class="stationsStore.loadingFleet && 'animate-spin'" />
            <span>刷新</span>
          </UiButton>
        </div>

        <!-- Frameless Filter, Live Stream Status & Segmented Control Bar -->
        <header class="flex flex-wrap items-center justify-between gap-3">
          <div class="flex flex-wrap items-center gap-2.5 min-w-0">
            <div class="relative w-64 sm:w-80">
              <Search class="pointer-events-none absolute top-1/2 left-3.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
              <input
                v-model="keyword"
                type="text"
                placeholder="搜索工位名称、ID 或产线..."
                data-testid="stations-search-input"
                class="cv-mac-glass-pill h-9 w-full rounded-full border border-transparent bg-surface pl-9.5 pr-4 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action/60 focus:outline-none focus:ring-[3px] focus:ring-action/18 transition-all"
              />
            </div>

            <span
              v-if="uiStyle === 'macos'"
              class="inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-xs font-medium shrink-0"
              :class="streamBadge.cls"
              :title="stationsStore.lastStreamError || `离线判定阈值 ${stationsStore.offlineThresholdSeconds}s`"
              data-testid="stations-stream-status"
            >
              <span class="size-1.5 rounded-full" :class="streamBadge.dot" />
              <span>{{ streamBadge.label }}</span>
            </span>
          </div>

          <div class="flex items-center gap-2">
            <!-- Apple Capsule Segmented Status Filter -->
            <div
              class="cv-mac-segment-track inline-flex h-8.5 items-center rounded-full bg-toolbar p-0.5"
              role="group"
              aria-label="工位状态筛选"
            >
              <button
                v-for="tab in filterOptions"
                :key="tab.id"
                type="button"
                :data-testid="tab.testId"
                class="relative inline-flex h-7 items-center gap-1.5 rounded-full px-3 text-xs font-medium whitespace-nowrap transition-colors cursor-pointer"
                :class="statusFilter === tab.id ? 'text-fg' : 'text-fg-muted hover:text-fg'"
                @click="statusFilter = tab.id"
              >
                <m.span
                  v-if="statusFilter === tab.id"
                  layout-id="stations-filter-pill"
                  :transition="SPRING_SNAPPY"
                  aria-hidden="true"
                  class="cv-mac-segment-thumb pointer-events-none absolute inset-0 rounded-full bg-surface"
                />
                <span class="relative z-10">{{ tab.label }}</span>
                <span class="relative z-10 font-mono text-[11px] tabular-nums opacity-70">{{ tab.count }}</span>
              </button>
            </div>

            <UiButton
              v-if="uiStyle === 'macos'"
              variant="ghost"
              size="xs"
              class="cv-mac-glass-btn size-8.5 rounded-full p-0"
              aria-label="刷新工位列表"
              title="刷新工位列表"
              :disabled="stationsStore.loadingFleet"
              data-testid="btn-refresh-stations"
              @click="refreshAll"
            >
              <RefreshCw class="size-3.5" :class="stationsStore.loadingFleet && 'animate-spin'" />
            </UiButton>
          </div>
        </header>

        <!-- Seamless unified KPI strip -->
        <section
          class="cv-mac-panel relative overflow-hidden rounded-[16px] border border-border bg-surface cv-shadow-card"
          :class="stationsStore.loadingFleet && 'cv-results-loading-bar'"
        >
          <div class="grid grid-cols-2 divide-y divide-[var(--cv-hairline)] lg:grid-cols-4 lg:divide-x lg:divide-y-0">
            <!-- 在线工位 -->
            <div class="flex flex-col justify-between px-5 py-4">
              <div class="flex items-center justify-between text-xs text-fg-muted">
                <span>在线工位</span>
                <span class="font-mono text-[11px] text-fg-subtle tabular-nums">阈值 {{ stationsStore.offlineThresholdSeconds }}s</span>
              </div>
              <div class="mt-2 flex items-baseline gap-1 font-sans text-[28px] leading-none font-semibold tracking-[-0.03em] tabular-nums text-fg">
                <span>{{ Math.round(animatedOnline) }}</span>
                <span class="text-sm font-normal text-fg-subtle">/ {{ summaryKpis.total }}</span>
              </div>
              <div class="mt-2.5 h-1.5 w-full overflow-hidden rounded-full bg-surface-2">
                <div
                  class="h-full rounded-full bg-ok transition-all duration-500 ease-out"
                  :style="{ width: `${summaryKpis.onlineRatio}%` }"
                />
              </div>
            </div>

            <!-- 告警 / 故障 -->
            <div class="flex flex-col justify-between px-5 py-4">
              <div class="flex items-center justify-between text-xs text-fg-muted">
                <span>告警 / 故障</span>
                <span
                  v-if="summaryKpis.alertCount > 0"
                  class="rounded-full bg-warn-soft px-2 py-0.5 text-[11px] font-medium text-warn-soft-fg"
                >需关注</span>
              </div>
              <div
                class="mt-2 font-sans text-[28px] leading-none font-semibold tracking-[-0.03em] tabular-nums"
                :class="summaryKpis.alertCount > 0 ? 'text-warn-soft-fg' : 'text-fg'"
                data-testid="stations-kpi-alerts"
              >
                {{ Math.round(animatedAlert) }}
              </div>
              <div class="mt-2.5 text-[11px] text-fg-subtle">
                {{ summaryKpis.offline }} 离线 · 含告警与故障工位
              </div>
            </div>

            <!-- 集群良率 -->
            <div class="flex flex-col justify-between px-5 py-4">
              <div class="flex items-center justify-between text-xs text-fg-muted">
                <span>集群良率</span>
                <span class="font-mono text-[11px] text-fg-subtle tabular-nums">
                  {{ summaryKpis.ok }} OK / {{ summaryKpis.ng }} NG
                </span>
              </div>
              <div class="mt-2 flex items-baseline justify-between gap-2">
                <span
                  class="font-sans text-[28px] leading-none font-semibold tracking-[-0.03em] tabular-nums"
                  :class="summaryKpis.yieldRate === null ? 'text-fg-subtle' : summaryKpis.yieldRate >= 95 ? 'text-ok-soft-fg' : 'text-warn-soft-fg'"
                >
                  {{ yieldDisplay }}
                </span>
                <span
                  v-if="summaryKpis.failures > 0"
                  class="rounded-full bg-ng-soft px-2 py-0.5 font-mono text-[11px] font-medium text-ng-soft-fg tabular-nums"
                >
                  {{ summaryKpis.failures }} 异常
                </span>
              </div>
              <div class="mt-2.5 flex h-1.5 w-full gap-0.5 overflow-hidden rounded-full bg-surface-2">
                <div
                  v-if="summaryKpis.ok > 0"
                  class="h-full rounded-full bg-ok transition-all duration-500 ease-out"
                  :style="{ width: `${summaryKpis.okRatio}%` }"
                />
                <div
                  v-if="summaryKpis.ng > 0"
                  class="h-full min-w-[4px] rounded-full bg-ng transition-all duration-500 ease-out"
                  :style="{ width: `${Math.max(0, 100 - summaryKpis.okRatio)}%` }"
                />
              </div>
            </div>

            <!-- 平均节拍 -->
            <div class="flex flex-col justify-between px-5 py-4">
              <div class="flex items-center justify-between text-xs text-fg-muted">
                <span>平均节拍</span>
                <span class="text-[11px] text-fg-subtle">近期均值</span>
              </div>
              <div class="mt-2 flex items-baseline gap-1 font-sans text-[28px] leading-none font-semibold tracking-[-0.03em] tabular-nums text-fg">
                <span>{{ avgMsDisplay.num }}</span>
                <span v-if="avgMsDisplay.unit" class="text-sm font-normal text-fg-subtle">{{ avgMsDisplay.unit }}</span>
              </div>
              <div class="mt-2.5 text-[11px] text-fg-subtle" data-testid="stations-kpi-avg-ms-subtitle">
                {{ summaryKpis.avgMsSubtitle }}
              </div>
            </div>
          </div>
        </section>

        <div
          v-if="loadError"
          class="rounded-xl border border-ng/30 bg-ng-soft px-4 py-2.5 text-xs text-ng-soft-fg"
          data-testid="stations-load-error"
        >
          {{ loadError }}
        </div>

        <!-- Fleet Grid / Optical Empty Stage -->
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
              class="rounded-full px-4"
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
      :detail-error="stationsStore.detailError"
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
