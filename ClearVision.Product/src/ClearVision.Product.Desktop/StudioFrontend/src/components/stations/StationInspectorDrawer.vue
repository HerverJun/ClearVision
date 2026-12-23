<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { DialogDescription, DialogTitle } from 'reka-ui';
import {
  FileText,
  FlaskConical,
  History,
  PackageCheck,
  Play,
  Radio,
  RefreshCw,
  RotateCcw,
  ScrollText,
  Send,
  SlidersHorizontal,
  Square,
  Terminal,
} from 'lucide-vue-next';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiButton from '@/components/ui/UiButton.vue';
import UiDrawer from '@/components/ui/UiDrawer.vue';
import UiSelect, { type UiSelectOption } from '@/components/ui/UiSelect.vue';
import StationResultsSection from '@/components/stations/StationResultsSection.vue';
import StationSensitivePanels from '@/components/stations/StationSensitivePanels.vue';
import {
  formatRelativeTime,
  type StationAuditRecord,
  type StationCommandRecord,
  type StationCommandType,
  type StationConfirmActionRequest,
  type StationHealthRecord,
  type StationLogRecord,
  type StationPackageManifest,
  type StationResultRecord,
  type StationStatus,
} from '@/types/stations';

type DrawerTab = 'overview' | 'results' | 'commands' | 'logs';

const props = defineProps<{
  open: boolean;
  station: StationStatus | null;
  isOnline: boolean;
  health: StationHealthRecord[];
  results: StationResultRecord[];
  logs: StationLogRecord[];
  commands: StationCommandRecord[];
  audits: StationAuditRecord[];
  productionPackages: StationPackageManifest[];
  testPackages: StationPackageManifest[];
  loadingDetail: boolean;
  loadingPackages: boolean;
  commandBusy: boolean;
  nowMs: number;
  canReadSensitive: boolean;
  canReadPackages: boolean;
  canCreateCommands: boolean;
  canDeployPackages: boolean;
  canCreateTestPackages: boolean;
}>();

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
}>();

const activeTab = ref<DrawerTab>('overview');
const selectedProdId = ref('');
const selectedTestId = ref('');
const siteProfileOpen = ref(false);
const siteProfileJson = ref('{\n  "overrides": []\n}');
const siteProfileError = ref('');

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

function handleApplySiteProfile(): void {
  siteProfileError.value = '';
  try {
    JSON.parse(siteProfileJson.value);
  } catch {
    siteProfileError.value = '站点配置必须是合法 JSON 格式';
    return;
  }
  emit('send-command', { commandType: 'ApplySiteProfile', payloadJson: siteProfileJson.value });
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
</script>

<template>
  <UiDrawer
    :open="open"
    :title="station?.stationName || station?.stationId || '工位详情'"
    size="lg"
    test-id="station-inspector-drawer"
    header-class="bg-surface py-4"
    content-class="bg-bg"
    body-class="p-4"
    @update:open="(v) => emit('update:open', v)"
  >
    <template #header>
      <div class="flex items-center gap-2">
        <DialogTitle class="truncate text-base font-semibold text-fg">
          {{ station?.stationName || station?.stationId || '工位详情' }}
        </DialogTitle>
        <UiBadge :tone="isOnline ? 'ok' : 'neutral'" dot class="shrink-0 font-semibold">
          {{ isOnline ? `在线 · ${station?.runtimeState || station?.state}` : '离线' }}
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
      <!-- Drawer Tabs -->
      <nav class="flex shrink-0 items-center gap-1 border-b border-border bg-surface px-4 py-2" aria-label="工位详情标签">
        <button
          type="button"
          data-testid="drawer-tab-overview"
          class="inline-flex h-7 items-center gap-1.5 rounded-md border px-2.5 text-xs font-medium transition-colors cursor-pointer"
          :class="activeTab === 'overview' ? 'border-action/65 bg-action-soft text-action-soft-fg' : 'border-transparent text-fg-muted hover:bg-toolbar hover:text-fg'"
          @click="activeTab = 'overview'"
        >
          <SlidersHorizontal class="size-3.5" />
          <span>概览与控制</span>
        </button>
        <button
          type="button"
          data-testid="drawer-tab-results"
          class="inline-flex h-7 items-center gap-1.5 rounded-md border px-2.5 text-xs font-medium transition-colors cursor-pointer"
          :class="activeTab === 'results' ? 'border-action/65 bg-action-soft text-action-soft-fg' : 'border-transparent text-fg-muted hover:bg-toolbar hover:text-fg'"
          @click="activeTab = 'results'"
        >
          <Radio class="size-3.5" />
          <span>健康与结果 ({{ results.length }})</span>
        </button>
        <button
          v-if="canReadSensitive"
          type="button"
          data-testid="drawer-tab-commands"
          class="inline-flex h-7 items-center gap-1.5 rounded-md border px-2.5 text-xs font-medium transition-colors cursor-pointer"
          :class="activeTab === 'commands' ? 'border-action/65 bg-action-soft text-action-soft-fg' : 'border-transparent text-fg-muted hover:bg-toolbar hover:text-fg'"
          @click="activeTab = 'commands'"
        >
          <Terminal class="size-3.5" />
          <span>指令回执 ({{ commands.length }})</span>
        </button>
        <button
          v-if="canReadSensitive"
          type="button"
          data-testid="drawer-tab-logs"
          class="inline-flex h-7 items-center gap-1.5 rounded-md border px-2.5 text-xs font-medium transition-colors cursor-pointer"
          :class="activeTab === 'logs' ? 'border-action/65 bg-action-soft text-action-soft-fg' : 'border-transparent text-fg-muted hover:bg-toolbar hover:text-fg'"
          @click="activeTab = 'logs'"
        >
          <ScrollText class="size-3.5" />
          <span>日志与审计</span>
        </button>
      </nav>
    </template>

    <!-- Drawer Body -->
          <!-- Tab 1: 概览与控制 -->
          <div v-if="activeTab === 'overview' && station" class="grid gap-4">
            <section class="rounded-lg border border-border bg-surface p-3.5">
              <h4 class="mb-2.5 text-xs font-semibold text-fg">工位概览</h4>
              <dl class="grid grid-cols-2 gap-2 text-xs sm:grid-cols-3">
                <div class="rounded border border-border bg-toolbar px-2.5 py-2">
                  <dt class="text-xs text-fg-subtle">良品 / 不良</dt>
                  <dd class="mt-0.5 font-mono font-semibold tabular-nums text-fg">
                    <span class="text-ok-soft-fg">{{ station.sessionOutcomeStatistics.ok }}</span> /
                    <span class="text-ng-soft-fg">{{ station.sessionOutcomeStatistics.ng }}</span>
                  </dd>
                </div>
                <div class="rounded border border-border bg-toolbar px-2.5 py-2">
                  <dt class="text-xs text-fg-subtle">执行异常 / 无效</dt>
                  <dd class="mt-0.5 font-mono font-semibold tabular-nums text-fg">
                    {{ station.sessionOutcomeStatistics.executionFailures }} / {{ station.sessionOutcomeStatistics.invalid }}
                  </dd>
                </div>
                <div class="rounded border border-border bg-toolbar px-2.5 py-2">
                  <dt class="text-xs text-fg-subtle">会话良率</dt>
                  <dd class="mt-0.5 font-mono font-semibold tabular-nums text-fg">
                    {{ station.sessionOutcomeStatistics.validDecisions > 0 ? `${(station.sessionOutcomeStatistics.yieldRate * 100).toFixed(1)}%` : '--' }}
                  </dd>
                </div>
                <template v-if="canReadSensitive">
                  <div class="rounded border border-border bg-toolbar px-2.5 py-2">
                    <dt class="text-xs text-fg-subtle">主机 / 版本</dt>
                    <dd class="mt-0.5 truncate font-mono text-xs text-fg">
                      {{ station.machineName || '--' }} {{ station.clientVersion ? `(${station.clientVersion})` : '' }}
                    </dd>
                  </div>
                  <div class="col-span-2 rounded border border-border bg-toolbar px-2.5 py-2">
                    <dt class="text-xs text-fg-subtle">当前加载包</dt>
                    <dd class="mt-0.5 truncate font-mono text-xs text-fg" :title="station.packageId || ''">
                      {{ station.packageName || station.packageId || '未加载' }}
                    </dd>
                  </div>
                </template>
              </dl>
              <p v-if="!canReadSensitive" class="mt-2.5 text-xs text-fg-subtle">
                当前为安全脱敏监控视图；查看日志、指令回执、审计与运行包下发需要工位管理权限。
              </p>
            </section>

            <!-- 远程控制命令 -->
            <section class="rounded-lg border border-border bg-surface p-3.5">
              <div class="mb-2.5 flex items-center justify-between">
                <h4 class="text-xs font-semibold text-fg">远程控制指令</h4>
                <span class="text-xs text-fg-subtle">通道：POST /stations/{id}/commands</span>
              </div>
              <div class="flex flex-wrap items-center gap-2">
                <UiButton
                  size="xs"
                  :disabled="!canCreateCommands || commandBusy"
                  :title="canCreateCommands ? '发送心跳探测 Ping' : '需要 station.commands.create 权限'"
                  data-testid="cmd-ping"
                  @click="emit('send-command', { commandType: 'Ping' })"
                >
                  <Radio class="size-3" /> Ping
                </UiButton>
                <UiButton
                  size="xs"
                  :disabled="!canCreateCommands || commandBusy"
                  :title="canCreateCommands ? '启动工站运行时 StartRuntime' : '需要 station.commands.create 权限'"
                  data-testid="cmd-start-runtime"
                  @click="emit('send-command', { commandType: 'StartRuntime' })"
                >
                  <Play class="size-3" /> 启动运行
                </UiButton>
                <UiButton
                  size="xs"
                  :disabled="!canCreateCommands || commandBusy"
                  :title="canCreateCommands ? '重载当前运行包 ReloadPackage' : '需要 station.commands.create 权限'"
                  data-testid="cmd-reload-package"
                  @click="emit('send-command', { commandType: 'ReloadPackage' })"
                >
                  <RotateCcw class="size-3" /> 重载运行包
                </UiButton>
                <UiButton
                  size="xs"
                  :disabled="!canCreateCommands || commandBusy"
                  :title="canCreateCommands ? '采集工站诊断日志 CollectLogs' : '需要 station.commands.create 权限'"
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
                  站点配置 (ApplySiteProfile)
                </UiButton>
                <UiButton
                  size="xs"
                  variant="danger"
                  :disabled="!canCreateCommands || !isOnline || commandBusy"
                  :title="!canCreateCommands ? '需要 station.commands.create 权限' : !isOnline ? '工站离线，无法下发停机命令' : '停止工站运行（需二次确认）'"
                  data-testid="cmd-stop-runtime"
                  @click="triggerHighRisk('StopRuntime')"
                >
                  <Square class="size-3" /> 停止运行
                </UiButton>
              </div>

              <div v-if="siteProfileOpen" class="mt-3 grid gap-2 rounded-md border border-border bg-toolbar p-2.5">
                <label class="text-xs font-medium text-fg-muted">站点配置 JSON（ApplySiteProfile）</label>
                <textarea
                  v-model="siteProfileJson"
                  rows="3"
                  class="w-full rounded border border-border bg-surface p-2 font-mono text-xs text-fg focus:border-action focus:outline-none"
                />
                <div class="flex items-center justify-between gap-2">
                  <span v-if="siteProfileError" class="text-xs text-ng-soft-fg">{{ siteProfileError }}</span>
                  <span v-else class="text-xs text-fg-subtle">发送前会校验 JSON 合法性</span>
                  <UiButton
                    size="xs"
                    variant="primary"
                    :disabled="!canCreateCommands || commandBusy"
                    @click="handleApplySiteProfile"
                  >
                    <Send class="size-3" /> 下发站点配置
                  </UiButton>
                </div>
              </div>
            </section>

            <!-- 运行包下发区：明确区分正式包与测试包 -->
            <section class="grid gap-3 rounded-lg border border-border bg-surface p-3.5">
              <div class="flex items-center justify-between gap-2">
                <h4 class="text-xs font-semibold text-fg">运行包部署与测试下发</h4>
                <UiButton
                  size="xs"
                  variant="ghost"
                  :disabled="!canReadPackages || loadingPackages"
                  @click="emit('refresh-packages')"
                >
                  <RefreshCw class="size-3" :class="loadingPackages && 'animate-spin'" /> 刷新包列表
                </UiButton>
              </div>

              <!-- 正式包部署 -->
              <div class="rounded-md border border-info/30 bg-info-soft/40 p-3" data-testid="production-package-zone">
                <div class="mb-2 flex items-center justify-between gap-2">
                  <div class="flex items-center gap-1.5 text-xs font-semibold text-fg">
                    <PackageCheck class="size-3.5 text-info" />
                    <span>正式运行包（Production）</span>
                  </div>
                  <span class="rounded border border-info/30 bg-info-soft px-1.5 py-0.5 text-xs font-medium text-info-soft-fg">
                    走 /deploy-package
                  </span>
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
                    :title="!canDeployPackages ? '需要 station.packages.deploy 权限' : !isOnline ? '工站离线不可部署' : !selectedProductionPackage ? '暂无可用正式包' : '部署正式运行包（需二次确认）'"
                    data-testid="btn-deploy-production"
                    @click="triggerHighRisk('DeployProduction', selectedProductionPackage)"
                  >
                    部署正式包
                  </UiButton>
                </div>
              </div>

              <!-- 测试包下发 -->
              <div class="rounded-md border border-warn/35 bg-warn-soft/40 p-3" data-testid="test-package-zone">
                <div class="mb-2 flex items-center justify-between gap-2">
                  <div class="flex items-center gap-1.5 text-xs font-semibold text-fg">
                    <FlaskConical class="size-3.5 text-warn" />
                    <span>测试运行包（Test · 仅限调试/验收）</span>
                  </div>
                  <span class="rounded border border-warn/35 bg-warn-soft px-1.5 py-0.5 text-xs font-medium text-warn-soft-fg">
                    走 /commands (DeployPackage)
                  </span>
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
                    :title="!canCreateCommands ? '需要 station.commands.create 权限' : !isOnline ? '工站离线不可下发' : '通过远程指令下发选定测试包'"
                    data-testid="btn-deploy-test"
                    @click="triggerHighRisk('DeployTest', selectedTestPackage)"
                  >
                    下发测试包
                  </UiButton>
                  <UiButton
                    size="sm"
                    variant="danger"
                    :disabled="!canCreateTestPackages || !canCreateCommands || !isOnline || commandBusy"
                    :title="!canCreateTestPackages || !canCreateCommands ? '需要 station.test-packages.create 与 station.commands.create 权限' : !isOnline ? '工站离线不可下发' : '生成新测试包并通过指令通道下发'"
                    data-testid="btn-create-deploy-test"
                    @click="triggerHighRisk('CreateAndDeployTest')"
                  >
                    生成并下发测试包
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
