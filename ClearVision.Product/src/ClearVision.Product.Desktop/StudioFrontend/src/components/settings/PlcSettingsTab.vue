<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import {
  AlertTriangle,
  CheckCircle2,
  Cpu,
  Loader2,
  PlugZap,
  RefreshCw,
  RotateCcw,
  Save,
  XCircle,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { usePlcStore } from '@/stores/plc';
import {
  describeApiError,
  isPersistenceConflictError,
  isStaleSessionError,
} from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import { formatDurationMs } from '@/lib/utils';
import UiButton from '@/components/ui/UiButton.vue';
import PlcMappingTable from '@/components/settings/PlcMappingTable.vue';
import {
  PLC_PROTOCOLS,
  PLC_PROTOCOL_META,
  S7_CPU_TYPES,
  type PlcProtocol,
} from '@/types/plc';

const auth = useAuthStore();
const plc = usePlcStore();

const errorBanner = ref('');

const canUpdateSettings = computed(() => auth.hasCapability(Capabilities.PLC_SETTINGS_UPDATE));
const canTestConnection = computed(() => auth.hasCapability(Capabilities.PLC_CONNECTION_TEST));
const activeMeta = computed(() => PLC_PROTOCOL_META[plc.activeProtocol]);
const s7Profile = computed(() => plc.config.s7);

const currentProtocolErrors = computed(() =>
  plc.validationErrors.filter((item) => item.protocol === plc.activeProtocol)
);

const testBlockReason = computed(() => {
  if (!canTestConnection.value) return '当前账号没有执行 PLC 连接测试的权限';
  if (!plc.loaded) return '正在加载已保存的 PLC 配置';
  if (plc.dirty || !plc.isActiveProfileSaved) return '请先保存配置后再测试连接';
  return '';
});

const statusBadgeMeta = computed(() => {
  if (plc.connectionStatus === 'connected') {
    return {
      text: '连接正常',
      classes: 'border-ok/30 bg-ok-soft text-ok-soft-fg',
      dot: 'bg-ok',
    };
  }
  if (plc.connectionStatus === 'failed') {
    return {
      text: '连接失败',
      classes: 'border-ng/30 bg-ng-soft text-ng-soft-fg',
      dot: 'bg-ng',
    };
  }
  if (plc.connectionStatus === 'testing') {
    return {
      text: '测试中',
      classes: 'border-info/30 bg-info-soft text-info-soft-fg',
      dot: 'bg-info',
    };
  }
  return {
    text: '未测试',
    classes: 'border-border bg-toolbar text-fg-muted',
    dot: 'bg-fg-subtle',
  };
});

function getConnectionFieldErrors(field: string): string[] {
  return currentProtocolErrors.value
    .filter((issue) => issue.section === 'connection' && issue.field === field)
    .map((issue) => issue.message);
}

function parseIntField(event: Event, fallback: number): number {
  const raw = (event.target as HTMLInputElement).value.trim();
  if (!raw) return 0;
  const parsed = Number.parseInt(raw, 10);
  return Number.isFinite(parsed) ? parsed : fallback;
}

function handleProtocolSelect(protocol: PlcProtocol): void {
  if (!canUpdateSettings.value) return;
  plc.setActiveProtocol(protocol);
  errorBanner.value = '';
}

async function handleLoadSettings(): Promise<void> {
  errorBanner.value = '';
  try {
    await plc.loadSettings();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    errorBanner.value = describeApiError(err, '加载 PLC 配置失败');
    pushToast(errorBanner.value, 'error');
  }
}

async function handleSaveSettings(): Promise<void> {
  if (plc.saving || plc.loading) return;
  errorBanner.value = '';
  try {
    const result = await plc.saveSettings();
    pushToast(result.message, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    if (isPersistenceConflictError(err)) {
      pushToast('PLC 配置存在版本冲突，当前未保存输入已保留，请先刷新最新配置。', 'warning', 5000);
      return;
    }
    errorBanner.value = describeApiError(err, '保存 PLC 配置失败');
    pushToast(errorBanner.value, 'error');
  }
}

async function handleTestConnection(): Promise<void> {
  if (plc.testing || !plc.canTestActiveProfile) return;
  errorBanner.value = '';
  try {
    const result = await plc.testConnection(plc.activeProtocol);
    pushToast(result.message, result.success ? 'success' : 'error');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    const msg = describeApiError(err, 'PLC 连接测试失败');
    errorBanner.value = msg;
    pushToast(msg, 'error');
  }
}

onMounted(() => {
  void handleLoadSettings();
});
</script>

<template>
  <div class="flex flex-col gap-4" data-testid="plc-settings-tab">
    <!-- 顶部状态概览：当前激活协议 / Profile 与连接测试状态 -->
    <section class="rounded-lg border border-border bg-surface p-4 cv-shadow-card">
      <div class="flex flex-wrap items-start justify-between gap-3">
        <div class="min-w-0 space-y-1">
          <div class="flex flex-wrap items-center gap-2">
            <Cpu class="size-4 shrink-0 text-action" />
            <h2 class="text-sm font-semibold text-fg">PLC 通讯配置</h2>
            <span
              class="rounded border border-action/30 bg-action-soft px-2 py-0.5 text-[11px] font-medium text-action-soft-fg"
              data-testid="plc-active-protocol-badge"
            >
              当前协议：{{ activeMeta.shortLabel }}
            </span>
            <span
              class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-[11px] tabular-nums text-fg-muted"
              data-testid="plc-revision-badge"
            >
              rev #{{ plc.revision ?? '--' }}
            </span>
            <span
              v-if="plc.dirty"
              class="rounded border border-warn/35 bg-warn-soft px-1.5 py-0.5 text-[11px] font-medium text-warn-soft-fg"
              data-testid="plc-dirty-badge"
            >
              未保存修改
            </span>
          </div>
          <p class="text-xs text-fg-muted">
            {{ activeMeta.description }}
          </p>
        </div>

        <div class="flex flex-wrap items-center gap-2">
          <span
            class="inline-flex items-center gap-1.5 rounded-full border px-2.5 py-1 text-[11px] font-medium"
            :class="statusBadgeMeta.classes"
            data-testid="plc-connection-status-badge"
          >
            <span class="size-1.5 rounded-full" :class="statusBadgeMeta.dot" />
            <span>{{ statusBadgeMeta.text }}</span>
          </span>

          <UiButton
            variant="secondary"
            size="sm"
            :disabled="!canTestConnection || plc.testing || plc.loading || !plc.canTestActiveProfile"
            :title="testBlockReason || `使用已保存的 ${plc.activeProtocol} Profile 执行连接测试`"
            data-testid="btn-plc-test-connection"
            @click="handleTestConnection"
          >
            <Loader2 v-if="plc.testing" class="size-3.5 animate-spin" />
            <PlugZap v-else class="size-3.5" />
            <span>{{ plc.testing ? '测试中...' : '测试连接' }}</span>
          </UiButton>
        </div>
      </div>

      <div
        v-if="plc.loaded && !plc.canTestActiveProfile"
        class="mt-3 flex items-center gap-2 rounded-md border border-warn/30 bg-warn-soft px-3 py-2 text-xs text-warn-soft-fg"
        data-testid="plc-test-save-first-hint"
      >
        <AlertTriangle class="size-3.5 shrink-0 text-warn" />
        <span>请先保存配置后再测试连接（连接测试仅使用服务端已保存的 ProfileId）。</span>
      </div>

      <div
        v-if="plc.lastTestResult && plc.lastTestResult.protocol === plc.activeProtocol"
        class="mt-3 flex flex-wrap items-center justify-between gap-2 rounded-md border px-3 py-2 text-xs"
        :class="
          plc.lastTestResult.success
            ? 'border-ok/30 bg-ok-soft text-ok-soft-fg'
            : 'border-ng/30 bg-ng-soft text-ng-soft-fg'
        "
        data-testid="plc-last-test-result"
      >
        <div class="flex items-center gap-2 min-w-0">
          <CheckCircle2 v-if="plc.lastTestResult.success" class="size-3.5 shrink-0 text-ok" />
          <XCircle v-else class="size-3.5 shrink-0 text-ng" />
          <span class="font-medium">{{ plc.lastTestResult.profileId }}</span>
          <span class="truncate">{{ plc.lastTestResult.message }}</span>
        </div>
        <span class="font-mono text-[11px] tabular-nums opacity-85">
          耗时 {{ formatDurationMs(plc.lastTestResult.durationMs) }}
        </span>
      </div>
    </section>

    <!-- 409 版本冲突横幅（保留用户输入并提供刷新最新配置） -->
    <div
      v-if="plc.conflictRevision !== null"
      class="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-ng/35 bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg"
      role="alert"
      data-testid="plc-conflict-banner"
    >
      <div class="flex items-start gap-2 min-w-0">
        <AlertTriangle class="mt-0.5 size-4 shrink-0 text-ng" />
        <div>
          <p class="font-semibold">PLC 配置版本冲突（服务端已更新至 rev #{{ plc.conflictRevision }}）</p>
          <p class="mt-0.5 opacity-90">
            您的当前未保存输入已保留，尚未覆盖服务端配置。请刷新最新配置后再重新确认保存。
          </p>
        </div>
      </div>
      <UiButton
        variant="danger"
        size="xs"
        :disabled="plc.loading"
        data-testid="btn-plc-refresh-latest"
        @click="handleLoadSettings"
      >
        <RefreshCw class="size-3.5" :class="plc.loading && 'animate-spin'" />
        <span>刷新最新配置</span>
      </UiButton>
    </div>

    <!-- 普通错误 / 422 校验错误摘要 -->
    <div
      v-if="errorBanner"
      class="flex items-start gap-2 rounded-lg border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      role="alert"
      data-testid="plc-error-banner"
    >
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
      <span>{{ errorBanner }}</span>
    </div>

    <div
      v-if="currentProtocolErrors.length > 0"
      class="rounded-lg border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      data-testid="plc-validation-summary"
    >
      <span class="font-semibold">
        {{ activeMeta.shortLabel }} 配置存在 {{ currentProtocolErrors.length }} 项校验问题：
      </span>
      <span>请按下方标红字段修正后重新保存。</span>
    </div>

    <!-- 协议与连接参数设置卡片 -->
    <section class="rounded-lg border border-border bg-surface p-4 cv-shadow-card">
      <div class="mb-3 flex flex-wrap items-center justify-between gap-2">
        <h3 class="text-[13px] font-semibold text-fg">通讯协议与连接参数</h3>
        <span class="text-[11px] text-fg-subtle">
          已保存可用 Profile：
          <span class="font-mono text-fg-muted">
            {{ plc.savedProfileIds.length ? plc.savedProfileIds.join(' / ') : '无' }}
          </span>
        </span>
      </div>

      <!-- 协议切换分段按钮 -->
      <div class="mb-4 grid grid-cols-1 gap-2 sm:grid-cols-3" role="radiogroup" aria-label="选择 PLC 协议">
        <button
          v-for="protocolId in PLC_PROTOCOLS"
          :key="protocolId"
          type="button"
          :disabled="!canUpdateSettings"
          :aria-checked="plc.activeProtocol === protocolId"
          :data-testid="`plc-protocol-option-${protocolId}`"
          class="flex items-center justify-between rounded-md border px-3 py-2 text-left transition-colors cursor-pointer disabled:cursor-not-allowed disabled:opacity-60"
          :class="
            plc.activeProtocol === protocolId
              ? 'border-action bg-action-soft text-action-soft-fg'
              : 'border-border bg-toolbar text-fg hover:border-border-strong'
          "
          @click="handleProtocolSelect(protocolId)"
        >
          <span class="text-xs font-semibold">{{ PLC_PROTOCOL_META[protocolId].shortLabel }}</span>
          <span
            class="rounded px-1.5 py-0.5 text-[10px]"
            :class="
              plc.savedProfileIds.includes(protocolId)
                ? 'bg-ok-soft text-ok-soft-fg'
                : 'bg-surface-2 text-fg-subtle'
            "
          >
            {{ plc.savedProfileIds.includes(protocolId) ? '已保存' : '未配置' }}
          </span>
        </button>
      </div>

      <!-- 通用连接字段 -->
      <div class="grid grid-cols-1 gap-3 md:grid-cols-3">
        <div class="grid gap-1">
          <label for="plc-ip-input" class="text-xs font-medium text-fg-muted">PLC IP 地址</label>
          <input
            id="plc-ip-input"
            type="text"
            :value="plc.activeProfile.ipAddress"
            :disabled="!canUpdateSettings"
            placeholder="例如 192.168.0.10"
            data-testid="plc-ip-input"
            class="h-8 rounded-md border bg-surface px-2.5 font-mono text-xs text-fg placeholder:font-sans placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            :class="getConnectionFieldErrors('ipAddress').length ? 'border-ng' : 'border-border'"
            @input="plc.updateActiveProfile({ ipAddress: ($event.target as HTMLInputElement).value })"
          />
          <p
            v-for="(msg, idx) in getConnectionFieldErrors('ipAddress')"
            :key="idx"
            class="text-[11px] text-ng-soft-fg"
          >
            {{ msg }}
          </p>
        </div>

        <div class="grid gap-1">
          <label for="plc-port-input" class="text-xs font-medium text-fg-muted">端口号 (1-65535)</label>
          <input
            id="plc-port-input"
            type="number"
            min="1"
            max="65535"
            :value="plc.activeProfile.port"
            :disabled="!canUpdateSettings"
            data-testid="plc-port-input"
            class="h-8 rounded-md border bg-surface px-2.5 font-mono text-xs tabular-nums text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            :class="getConnectionFieldErrors('port').length ? 'border-ng' : 'border-border'"
            @input="plc.updateActiveProfile({ port: parseIntField($event, activeMeta.defaultPort) })"
          />
          <p
            v-for="(msg, idx) in getConnectionFieldErrors('port')"
            :key="idx"
            class="text-[11px] text-ng-soft-fg"
          >
            {{ msg }}
          </p>
        </div>

        <div class="grid gap-1">
          <label for="plc-heartbeat-input" class="text-xs font-medium text-fg-muted">心跳间隔 (ms)</label>
          <input
            id="plc-heartbeat-input"
            type="number"
            min="100"
            step="100"
            :value="plc.config.heartbeatIntervalMs"
            :disabled="!canUpdateSettings"
            data-testid="plc-heartbeat-input"
            class="h-8 rounded-md border border-border bg-surface px-2.5 font-mono text-xs tabular-nums text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            @input="plc.updateHeartbeatInterval(parseIntField($event, 1000))"
          />
        </div>
      </div>

      <!-- Siemens S7 专属参数 -->
      <div
        v-if="plc.activeProtocol === 'S7'"
        class="mt-3 grid grid-cols-1 gap-3 border-t border-border/70 pt-3 md:grid-cols-3"
        data-testid="plc-s7-fields"
      >
        <div class="grid gap-1">
          <label for="plc-s7-cpu" class="text-xs font-medium text-fg-muted">S7 CPU 类型</label>
          <select
            id="plc-s7-cpu"
            :value="s7Profile.cpuType"
            :disabled="!canUpdateSettings"
            data-testid="plc-s7-cpu-select"
            class="h-8 rounded-md border bg-surface px-2.5 text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            :class="getConnectionFieldErrors('cpuType').length ? 'border-ng' : 'border-border'"
            @change="plc.updateActiveProfile({ cpuType: ($event.target as HTMLSelectElement).value })"
          >
            <option v-for="cpu in S7_CPU_TYPES" :key="cpu" :value="cpu">{{ cpu }}</option>
          </select>
          <p
            v-for="(msg, idx) in getConnectionFieldErrors('cpuType')"
            :key="idx"
            class="text-[11px] text-ng-soft-fg"
          >
            {{ msg }}
          </p>
        </div>

        <div class="grid gap-1">
          <label for="plc-s7-rack" class="text-xs font-medium text-fg-muted">机架号 Rack (0-15)</label>
          <input
            id="plc-s7-rack"
            type="number"
            min="0"
            max="15"
            :value="s7Profile.rack"
            :disabled="!canUpdateSettings"
            data-testid="plc-s7-rack-input"
            class="h-8 rounded-md border bg-surface px-2.5 font-mono text-xs tabular-nums text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            :class="getConnectionFieldErrors('rack').length ? 'border-ng' : 'border-border'"
            @input="plc.updateActiveProfile({ rack: parseIntField($event, 0) })"
          />
          <p
            v-for="(msg, idx) in getConnectionFieldErrors('rack')"
            :key="idx"
            class="text-[11px] text-ng-soft-fg"
          >
            {{ msg }}
          </p>
        </div>

        <div class="grid gap-1">
          <label for="plc-s7-slot" class="text-xs font-medium text-fg-muted">槽号 Slot (0-15)</label>
          <input
            id="plc-s7-slot"
            type="number"
            min="0"
            max="15"
            :value="s7Profile.slot"
            :disabled="!canUpdateSettings"
            data-testid="plc-s7-slot-input"
            class="h-8 rounded-md border bg-surface px-2.5 font-mono text-xs tabular-nums text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            :class="getConnectionFieldErrors('slot').length ? 'border-ng' : 'border-border'"
            @input="plc.updateActiveProfile({ slot: parseIntField($event, 1) })"
          />
          <p
            v-for="(msg, idx) in getConnectionFieldErrors('slot')"
            :key="idx"
            class="text-[11px] text-ng-soft-fg"
          >
            {{ msg }}
          </p>
        </div>
      </div>
    </section>

    <!-- 地址映射表格 -->
    <PlcMappingTable
      :protocol="plc.activeProtocol"
      :mappings="plc.activeProfile.mappings"
      :validation-errors="plc.validationErrors"
      :disabled="!canUpdateSettings"
      @add="plc.addMapping()"
      @update="(index, patch) => plc.updateMapping(index, patch)"
      @remove="(index) => plc.removeMapping(index)"
    />

    <!-- 同范围唯一主保存操作栏 -->
    <footer
      class="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-border bg-surface px-4 py-3 cv-shadow-card"
      data-testid="plc-settings-footer"
    >
      <p class="text-[11px] text-fg-subtle">
        连接参数与地址映射将作为一个整体保存至 PLC 通讯配置（乐观锁版本控制）。
      </p>

      <div class="flex flex-wrap items-center gap-2">
        <UiButton
          variant="ghost"
          size="sm"
          :disabled="plc.loading || plc.saving"
          data-testid="btn-plc-reload"
          @click="handleLoadSettings"
        >
          <RefreshCw class="size-3.5" :class="plc.loading && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>

        <UiButton
          variant="secondary"
          size="sm"
          :disabled="!plc.dirty || plc.saving"
          data-testid="btn-plc-discard"
          @click="plc.discardChanges()"
        >
          <RotateCcw class="size-3.5" />
          <span>还原修改</span>
        </UiButton>

        <UiButton
          variant="primary"
          size="sm"
          :disabled="!canUpdateSettings || plc.saving || plc.loading || !plc.loaded"
          :title="canUpdateSettings ? '保存整块 PLC 通讯配置' : '当前账号没有修改 PLC 配置的权限（需要管理员）'"
          data-testid="btn-plc-save"
          @click="handleSaveSettings"
        >
          <Loader2 v-if="plc.saving" class="size-3.5 animate-spin" />
          <Save v-else class="size-3.5" />
          <span>{{ plc.saving ? '保存中...' : '保存 PLC 配置' }}</span>
        </UiButton>
      </div>
    </footer>
  </div>
</template>
