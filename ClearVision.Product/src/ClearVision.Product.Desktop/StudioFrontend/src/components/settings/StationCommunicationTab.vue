<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { AlertTriangle, CheckCircle2, Loader2, Radio, RefreshCw, RotateCcw, Save, Server } from 'lucide-vue-next';
import { ApiError, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import { useAuthStore } from '@/stores/auth';
import { useStationCommunicationStore } from '@/stores/stationCommunication';
import UiButton from '@/components/ui/UiButton.vue';
import StationTokenPanel from '@/components/settings/StationTokenPanel.vue';
import {
  STATION_AUTH_MODES,
  STATION_AUTH_MODE_META,
  STATION_COMMUNICATION_MODES,
  STATION_COMMUNICATION_MODE_META,
} from '@/types/stationCommunication';

const auth = useAuthStore();
const store = useStationCommunicationStore();
const errorBanner = ref('');

const canUpdateSettings = computed(() => auth.hasCapability(Capabilities.STATION_COMMUNICATION_UPDATE));
const canManageToken = computed(() => auth.hasCapability(Capabilities.STATION_COMMUNICATION_TOKEN_MANAGE));
const canAccessStationSettings = computed(() => !auth.isAuthenticated || canUpdateSettings.value);
const isDraftDisabled = computed(() => store.draft.mode === 'Disabled');
const isDraftTrustedLan = computed(() => store.draft.authMode === 'TrustedLan');
const savedModeMeta = computed(() => STATION_COMMUNICATION_MODE_META[store.settings.mode]);
const savedAuthModeMeta = computed(() => STATION_AUTH_MODE_META[store.settings.authMode]);

const runningListenModeLabel = computed(() => {
  if (!store.settings.currentRunning.studioEnabled) return '未监听';
  const raw = String(store.settings.currentRunning.studioListenMode || '').toLowerCase();
  const auth = String(store.settings.currentRunning.studioAuthMode || '').toLowerCase() === 'trustedlan' ? '免密直连' : '口令校验';
  if (raw === 'lan') return `局域网 (${auth})`;
  if (raw === 'loopback') return `本机回环 (${auth})`;
  return store.settings.currentRunning.studioListenMode || '--';
});

function formatError(err: unknown, fallback: string): string {
  if (err instanceof ApiError && typeof err.payload?.publicMessage === 'string' && err.payload.publicMessage.trim()) {
    return err.payload.publicMessage.trim();
  }
  return describeApiError(err, fallback);
}

function parsePortInput(event: Event): number {
  const raw = (event.target as HTMLInputElement).value.trim();
  if (!raw) return 0;
  const parsed = Number.parseInt(raw, 10);
  return Number.isFinite(parsed) ? parsed : 0;
}

async function handleLoad(): Promise<void> {
  errorBanner.value = '';
  try {
    await store.loadSettings();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    errorBanner.value = formatError(err, '加载工站通讯配置失败');
    pushToast(errorBanner.value, 'error');
  }
}

async function handleSave(): Promise<void> {
  errorBanner.value = '';
  try {
    const saved = await store.saveSettings();
    const { studio, localStation } = saved.requiresRestart;
    const msg =
      studio && localStation
        ? '工站通讯配置已保存，请重启本机 Studio 后生效（运行中的本机 Station 将自动热重载）。'
        : studio
          ? '工站通讯配置已保存，请重启本机 Studio 后生效。'
          : localStation
            ? '工站通讯配置已保存，运行中的本机 Station 将自动热重载（如未生效可重启本机 Station）。'
            : '工站通讯配置已保存并实时生效。';
    pushToast(msg, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    errorBanner.value = formatError(err, '保存工站通讯配置失败');
    pushToast(errorBanner.value, 'error');
  }
}

onMounted(() => {
  if (canAccessStationSettings.value) {
    void handleLoad();
  }
});

onBeforeUnmount(() => {
  store.hideRevealedToken();
});
</script>

<template>
  <div class="flex flex-1 flex-col gap-4" data-testid="station-communication-tab">
    <!-- 顶部状态、独立重启提示与运行对比 -->
    <section class="rounded-lg border border-border bg-surface p-5 cv-shadow-card">
      <div class="flex flex-wrap items-start justify-between gap-3">
        <div class="min-w-0 space-y-1">
          <div class="flex flex-wrap items-center gap-2">
            <Radio class="size-4 shrink-0 text-action" />
            <h2 class="text-[16px] font-semibold tracking-[-0.015em] text-fg">工站通讯配置</h2>
            <span
              class="rounded-full border border-transparent px-2.5 py-0.5 text-[11.5px] font-medium"
              :class="store.settings.mode === 'Disabled' ? 'bg-toolbar text-fg-muted' : 'bg-ok-soft text-ok-soft-fg'"
              data-testid="station-saved-mode-badge"
            >
              已保存：{{ savedModeMeta.label }}
            </span>
            <span
              v-if="store.dirty"
              class="rounded-full border border-transparent bg-warn-soft px-2.5 py-0.5 text-[11.5px] font-medium text-warn-soft-fg"
              data-testid="station-dirty-badge"
            >
              未保存修改
            </span>
          </div>
          <p class="text-xs text-fg-muted">
            管理 Studio 服务端监听入口、本机 Station 同步与共享 Token 分发；修改后按下方重启提示生效。
          </p>
        </div>

        <UiButton
          variant="secondary"
          size="sm"
          :disabled="store.loading || store.saving"
          data-testid="btn-reload-station-communication"
          @click="handleLoad"
        >
          <RefreshCw class="size-3.5" :class="store.loading && 'animate-spin'" />
          <span>刷新配置</span>
        </UiButton>
      </div>

      <!-- Studio 与本机 Station 独立重启提示横幅 -->
      <div class="mt-3.5 flex flex-col gap-2">
        <div
          v-if="store.settings.requiresRestart.studio"
          class="flex items-start gap-2 rounded-xl border border-transparent bg-warn-soft/85 px-3.5 py-2.5 text-xs text-warn-soft-fg"
          role="alert"
          data-testid="station-restart-studio-banner"
        >
          <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
          <span><strong class="font-semibold">需要重启本机 Studio：</strong>已保存的监听模式、端口或共享 Token 尚未被当前 Studio 进程读取，重启 Studio 后生效。</span>
        </div>

        <div
          v-if="store.settings.requiresRestart.localStation"
          class="flex items-start gap-2 rounded-xl border border-transparent bg-warn-soft/85 px-3.5 py-2.5 text-xs text-warn-soft-fg"
          role="alert"
          data-testid="station-restart-local-station-banner"
        >
          <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
          <span><strong class="font-semibold">本机 Station 待同步：</strong>本机 Station 配置文件已更新，运行中的 Station 将自动热重载；若未自动生效，重启本机 Station 即可。</span>
        </div>

        <div
          v-if="store.loaded && !store.settings.requiresRestart.studio && !store.settings.requiresRestart.localStation"
          class="flex items-center gap-2 rounded-xl border border-transparent bg-ok-soft/85 px-3.5 py-2.5 text-xs text-ok-soft-fg"
          data-testid="station-restart-synced-banner"
        >
          <CheckCircle2 class="size-3.5 shrink-0 text-ok" />
          <span>当前已保存配置与本机 Studio / 本机 Station 运行状态一致，无需重启本机进程。</span>
        </div>
      </div>

      <!-- 并列对比：已保存配置 vs 当前进程监听配置 (currentRunning) -->
      <div class="mt-3.5 grid grid-cols-1 gap-3.5 md:grid-cols-2">
        <div class="rounded-xl bg-toolbar/55 p-3.5" data-testid="station-saved-summary">
          <div class="mb-2.5 flex items-center justify-between gap-2">
            <span class="text-xs font-semibold text-fg">已保存配置（磁盘配置）</span>
            <span
              class="rounded-full border border-transparent px-2.5 py-0.5 text-[11px] font-medium"
              :class="store.settings.requiresRestart.studio ? 'bg-warn-soft text-warn-soft-fg' : 'bg-ok-soft text-ok-soft-fg'"
            >
              {{ store.settings.requiresRestart.studio ? 'Studio 待重启' : 'Studio 已生效' }}
            </span>
          </div>
          <dl class="grid gap-1.5 text-xs">
            <div class="flex items-center justify-between gap-2">
              <dt class="text-fg-subtle">通讯模式</dt>
              <dd class="font-medium text-fg">{{ savedModeMeta.label }} ({{ store.settings.mode }})</dd>
            </div>
            <div class="flex items-center justify-between gap-2">
              <dt class="text-fg-subtle">监听端口 / LAN 主机</dt>
              <dd class="font-mono text-fg tabular-nums">{{ store.settings.port }} / {{ store.settings.lanHost || '--' }}</dd>
            </div>
            <div class="flex items-center justify-between gap-2">
              <dt class="text-fg-subtle">本机 Station 同步</dt>
              <dd class="text-fg">
                {{ store.settings.localStationSyncEnabled ? '已启用' : '已关闭' }}
                <span v-if="store.settings.requiresRestart.localStation" class="ml-1 text-xs text-warn-soft-fg">(待重启)</span>
              </dd>
            </div>
            <div class="flex items-center justify-between gap-2">
              <dt class="text-fg-subtle">接入验证 / 口令</dt>
              <dd class="font-mono text-fg">
                {{ store.settings.authMode === 'TrustedLan' ? '局域网免密直连' : store.settings.token.hasToken ? store.settings.token.mask : '未生成' }}
              </dd>
            </div>
          </dl>
        </div>

        <div class="rounded-xl bg-toolbar/55 p-3.5" data-testid="station-running-summary">
          <div class="mb-2.5 flex items-center justify-between gap-2">
            <span class="text-xs font-semibold text-fg">当前进程监听配置（运行中）</span>
            <span
              class="rounded-full border border-transparent px-2.5 py-0.5 text-[11px] font-medium"
              :class="store.settings.currentRunning.studioEnabled ? 'bg-info-soft text-info-soft-fg' : 'bg-surface-2 text-fg-subtle'"
            >
              {{ store.settings.currentRunning.studioEnabled ? '入口已监听' : '入口未启用' }}
            </span>
          </div>
          <dl class="grid gap-1.5 text-xs">
            <div class="flex items-center justify-between gap-2">
              <dt class="text-fg-subtle">Studio 入口状态</dt>
              <dd class="font-medium text-fg">{{ store.settings.currentRunning.studioEnabled ? '已启用' : '已关闭' }}</dd>
            </div>
            <div class="flex items-center justify-between gap-2">
              <dt class="text-fg-subtle">当前监听模式</dt>
              <dd class="text-fg">{{ runningListenModeLabel }}</dd>
            </div>
            <div class="flex items-center justify-between gap-2">
              <dt class="text-fg-subtle">当前监听端口</dt>
              <dd class="font-mono text-fg tabular-nums">
                {{ store.settings.currentRunning.studioEnabled ? store.settings.currentRunning.studioPort : '--' }}
              </dd>
            </div>
            <div class="flex items-center justify-between gap-2">
              <dt class="text-fg-subtle">运行中验证</dt>
              <dd class="font-mono text-fg">
                {{
                  String(store.settings.currentRunning.studioAuthMode || '').toLowerCase() === 'trustedlan'
                    ? '免密直连'
                    : store.settings.currentRunning.studioToken.hasToken
                      ? store.settings.currentRunning.studioToken.mask
                      : '未配置'
                }}
              </dd>
            </div>
          </dl>
        </div>
      </div>
    </section>

    <div
      v-if="errorBanner"
      class="flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg"
      role="alert"
      data-testid="station-error-banner"
    >
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
      <span>{{ errorBanner }}</span>
    </div>

    <!-- 通讯配置表单 -->
    <section class="rounded-lg border border-border bg-surface p-5 cv-shadow-card">
      <h3 class="mb-3.5 text-[14px] font-semibold text-fg">通讯模式与监听参数</h3>

      <div class="grid grid-cols-1 gap-3 sm:grid-cols-3" role="radiogroup" aria-label="选择工站通讯模式">
        <button
          v-for="modeId in STATION_COMMUNICATION_MODES"
          :key="modeId"
          type="button"
          :disabled="!canUpdateSettings"
          :aria-checked="store.draft.mode === modeId"
          :data-testid="`station-mode-option-${modeId}`"
          class="cv-mac-tactile flex flex-col gap-1.5 rounded-xl p-3.5 text-left transition-all cursor-pointer disabled:cursor-not-allowed disabled:opacity-60"
          :class="
            store.draft.mode === modeId
              ? 'bg-surface text-fg ring-2 ring-action/75 shadow-xs'
              : 'bg-toolbar/75 text-fg hover:bg-surface-2'
          "
          @click="store.setMode(modeId)"
        >
          <span class="flex items-center justify-between gap-2">
            <strong class="text-[13px] font-semibold">{{ STATION_COMMUNICATION_MODE_META[modeId].label }}</strong>
            <span
              class="rounded-full px-2 py-0.5 text-[11px] font-medium"
              :class="store.draft.mode === modeId ? 'bg-action-soft text-action-soft-fg' : 'bg-surface/80 text-fg-muted'"
            >
              {{ STATION_COMMUNICATION_MODE_META[modeId].badge }}
            </span>
          </span>
          <span class="text-xs leading-snug text-fg-muted">{{ STATION_COMMUNICATION_MODE_META[modeId].description }}</span>
        </button>
      </div>
      <p v-for="(msg, idx) in store.getFieldErrors('mode')" :key="idx" class="mt-1.5 text-xs text-ng-soft-fg">{{ msg }}</p>

      <div class="mt-5">
        <div class="mb-2 flex items-center justify-between gap-2">
          <span class="text-xs font-medium text-fg-muted">工站接入验证方式</span>
          <span class="text-xs text-fg-subtle">当前已保存：{{ savedAuthModeMeta.label }}</span>
        </div>
        <div class="grid grid-cols-1 gap-3 sm:grid-cols-2" role="radiogroup" aria-label="选择工站接入验证方式">
          <button
            v-for="authId in STATION_AUTH_MODES"
            :key="authId"
            type="button"
            :disabled="!canUpdateSettings || isDraftDisabled"
            :aria-checked="store.draft.authMode === authId"
            :data-testid="`station-auth-option-${authId}`"
            class="cv-mac-tactile flex flex-col gap-1.5 rounded-xl p-3.5 text-left transition-all cursor-pointer disabled:cursor-not-allowed disabled:opacity-60"
            :class="
              store.draft.authMode === authId
                ? 'bg-surface text-fg ring-2 ring-action/75 shadow-xs'
                : 'bg-toolbar/75 text-fg hover:bg-surface-2'
            "
            @click="store.setAuthMode(authId)"
          >
            <span class="flex items-center justify-between gap-2">
              <strong class="text-[13px] font-semibold">{{ STATION_AUTH_MODE_META[authId].label }}</strong>
              <span
                class="rounded-full px-2 py-0.5 text-[11px] font-medium"
                :class="store.draft.authMode === authId ? 'bg-action-soft text-action-soft-fg' : 'bg-surface/80 text-fg-muted'"
              >
                {{ STATION_AUTH_MODE_META[authId].badge }}
              </span>
            </span>
            <span class="text-xs leading-snug text-fg-muted">{{ STATION_AUTH_MODE_META[authId].description }}</span>
          </button>
        </div>
        <p v-for="(msg, idx) in store.getFieldErrors('authMode')" :key="idx" class="mt-1.5 text-xs text-ng-soft-fg">{{ msg }}</p>

        <div v-if="!isDraftDisabled && !isDraftTrustedLan" class="mt-3.5 grid gap-1.5">
          <label for="station-custom-token-input" class="text-xs font-medium text-fg-muted">自定义简短口令（选填，4-128 位，留空保持现有口令不变）</label>
          <input
            id="station-custom-token-input"
            type="text"
            :value="store.draft.sharedToken ?? ''"
            :disabled="!canUpdateSettings"
            placeholder="例如 line1 或 8888；留空则沿用现有口令 / Token"
            data-testid="station-custom-token-input"
            class="h-9 rounded-md border bg-surface px-3 font-mono text-[13px] text-fg placeholder:font-sans placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            :class="store.getFieldErrors('sharedToken').length ? 'border-ng' : 'border-border'"
            @input="store.updateDraft({ sharedToken: ($event.target as HTMLInputElement).value })"
          />
          <p v-for="(msg, idx) in store.getFieldErrors('sharedToken')" :key="idx" class="text-xs text-ng-soft-fg">{{ msg }}</p>
        </div>
      </div>

      <div class="mt-5 grid grid-cols-1 gap-3.5 md:grid-cols-3">
        <div class="grid gap-1.5 content-start">
          <label for="station-port-input" class="text-xs font-medium text-fg-muted">Studio 监听端口 (1-65535)</label>
          <input
            id="station-port-input"
            type="number"
            min="1"
            max="65535"
            :value="store.draft.port"
            :disabled="!canUpdateSettings || isDraftDisabled"
            data-testid="station-port-input"
            class="h-9 rounded-md border bg-surface px-3 font-mono text-[13px] tabular-nums text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            :class="store.getFieldErrors('port').length ? 'border-ng' : 'border-border'"
            @input="store.updateDraft({ port: parsePortInput($event) })"
          />
          <p v-for="(msg, idx) in store.getFieldErrors('port')" :key="idx" class="text-xs text-ng-soft-fg">{{ msg }}</p>
        </div>

        <div class="grid gap-1.5 content-start">
          <label for="station-lan-host-input" class="text-xs font-medium text-fg-muted">局域网主机名 / IP</label>
          <input
            id="station-lan-host-input"
            type="text"
            list="station-lan-addresses-list"
            :value="store.draft.lanHost"
            :disabled="!canUpdateSettings || isDraftDisabled"
            placeholder="例如 192.168.1.20"
            data-testid="station-lan-host-input"
            class="h-9 rounded-md border bg-surface px-3 font-mono text-[13px] text-fg placeholder:font-sans placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            :class="store.getFieldErrors('lanHost').length ? 'border-ng' : 'border-border'"
            @input="store.updateDraft({ lanHost: ($event.target as HTMLInputElement).value })"
          />
          <datalist id="station-lan-addresses-list">
            <option v-for="addr in store.settings.lanAddresses" :key="addr" :value="addr" />
          </datalist>
          <div v-if="store.settings.lanAddresses.length" class="flex flex-wrap items-center gap-1 pt-0.5">
            <span class="text-xs text-fg-subtle">本机网卡：</span>
            <button
              v-for="addr in store.settings.lanAddresses"
              :key="addr"
              type="button"
              :disabled="!canUpdateSettings || isDraftDisabled"
              class="rounded-full border border-transparent bg-toolbar px-2 py-0.5 font-mono text-[11px] text-fg-muted transition-colors hover:bg-action-soft hover:text-action-soft-fg cursor-pointer disabled:cursor-not-allowed disabled:opacity-50"
              @click="store.updateDraft({ lanHost: addr })"
            >
              {{ addr }}
            </button>
          </div>
          <p v-for="(msg, idx) in store.getFieldErrors('lanHost')" :key="idx" class="text-xs text-ng-soft-fg">{{ msg }}</p>
        </div>

        <div class="grid gap-1.5 content-start">
          <span class="text-xs font-medium text-fg-muted">本机工站同步</span>
          <label
            class="flex h-9 items-center justify-between gap-2 rounded-[10px] border border-transparent bg-toolbar px-3 text-xs text-fg"
            :class="!canUpdateSettings || isDraftDisabled ? 'opacity-60 cursor-not-allowed' : 'cursor-pointer'"
          >
            <span class="truncate">同步写入本机 Station 配置</span>
            <input
              type="checkbox"
              :checked="isDraftDisabled ? false : store.draft.localStationSyncEnabled"
              :disabled="!canUpdateSettings || isDraftDisabled"
              data-testid="station-local-sync-checkbox"
              class="cv-mac-switch cv-mac-switch-sm shrink-0 accent-action cursor-pointer"
              @change="store.updateDraft({ localStationSyncEnabled: ($event.target as HTMLInputElement).checked })"
            />
          </label>
          <span class="text-xs text-fg-subtle">
            {{ isDraftDisabled ? '关闭模式下自动禁用本机工站同步。' : '仅同步当前主机上的 Station 配置文件。' }}
          </span>
        </div>
      </div>

      <div class="mt-5 flex flex-wrap items-center justify-between gap-2 border-t border-[var(--cv-hairline)] pt-3.5">
        <span class="text-xs text-fg-subtle">
          {{ isDraftTrustedLan ? '局域网免密直连模式下保存后实时生效，Station 扫描发现即可直连。' : '未修改监听端口时保存后实时生效，留空自定义口令则不发送明文 Token。' }}
        </span>
        <div class="flex items-center gap-2">
          <UiButton
            variant="secondary"
            size="sm"
            :disabled="!store.dirty || store.saving"
            data-testid="btn-discard-station-communication"
            @click="store.discardDraft()"
          >
            <RotateCcw class="size-3.5" />
            <span>还原修改</span>
          </UiButton>
          <UiButton
            variant="primary"
            size="sm"
            :disabled="!canUpdateSettings || store.saving || store.loading || !store.loaded"
            :title="canUpdateSettings ? '保存工站通讯配置' : '当前账号缺少工站通讯配置修改权限（需要管理员）'"
            data-testid="btn-save-station-communication"
            @click="handleSave"
          >
            <Loader2 v-if="store.saving" class="size-3.5 animate-spin" />
            <Save v-else class="size-3.5" />
            <span>{{ store.saving ? '保存中...' : '保存工站通讯配置' }}</span>
          </UiButton>
        </div>
      </div>
    </section>

    <!-- 受控 Token 分发区（局域网免密直连模式下隐藏） -->
    <StationTokenPanel
      v-if="store.settings.authMode === 'SharedToken' && !isDraftTrustedLan"
      :can-manage-token="canManageToken"
      @error="errorBanner = $event"
    />

    <!-- 连接地址摘要与诊断信息 -->
    <section class="rounded-lg border border-border bg-surface p-5 cv-shadow-card">
      <div class="mb-3.5 flex items-center gap-2">
        <Server class="size-4 text-info" />
        <h3 class="text-[14px] font-semibold text-fg">连接地址摘要与诊断信息</h3>
      </div>

      <div class="grid grid-cols-1 gap-3.5 text-xs md:grid-cols-2">
        <div class="rounded-xl bg-toolbar/55 p-3.5">
          <div class="mb-1.5 font-semibold text-fg">本机 Station 连接地址</div>
          <div class="space-y-1 font-mono text-xs text-fg-muted break-all">
            <div>BaseUrl: {{ store.settings.localStationBaseUrl || '（已关闭）' }}</div>
            <div>HubUrl: {{ store.settings.localStationHubUrl || '--' }}</div>
          </div>
        </div>
        <div class="rounded-xl bg-toolbar/55 p-3.5">
          <div class="mb-1.5 font-semibold text-fg">远端 Station 连接地址</div>
          <div class="space-y-1 font-mono text-xs text-fg-muted break-all">
            <div>BaseUrl: {{ store.settings.remoteStationBaseUrl || '（需切换至局域网总控模式）' }}</div>
            <div>HubUrl: {{ store.settings.remoteStationHubUrl || '--' }}</div>
          </div>
        </div>
        <div class="rounded-xl bg-toolbar/55 p-3.5">
          <div class="mb-1.5 font-semibold text-fg">配置文件路径</div>
          <div class="space-y-1 font-mono text-xs text-fg-muted break-all">
            <div>Studio: {{ store.settings.paths.studio || '--' }}</div>
            <div>Station: {{ store.settings.paths.localStation || '--' }}</div>
          </div>
        </div>
        <div class="rounded-xl bg-toolbar/55 p-3.5" data-testid="station-diagnostics-list">
          <div class="mb-1.5 font-semibold text-fg">诊断提示</div>
          <ul v-if="store.settings.diagnostics.length" class="list-disc space-y-1 pl-4 text-xs text-fg-muted">
            <li v-for="(item, idx) in store.settings.diagnostics" :key="idx">{{ item }}</li>
          </ul>
          <p v-else class="text-xs text-fg-subtle">暂无诊断提示。</p>
        </div>
      </div>
    </section>
  </div>
</template>
