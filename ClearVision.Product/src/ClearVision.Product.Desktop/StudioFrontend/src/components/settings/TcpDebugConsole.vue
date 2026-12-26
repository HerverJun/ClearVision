<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import {
  Activity,
  AlertTriangle,
  Play,
  Plug,
  Radio,
  RefreshCw,
  Send,
  Square,
  Trash2,
  Unplug,
} from 'lucide-vue-next';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import UiButton from '@/components/ui/UiButton.vue';
import type { TcpCommunicationProfile, TcpFrameLogEntry } from '@/types/communicationProfiles';

const props = defineProps<{
  profile: TcpCommunicationProfile;
  canOperate: boolean;
  hasUnsavedChanges: boolean;
}>();

const store = useCommunicationProfilesStore();

const sendFormat = ref<'text' | 'hex'>('text');
const sendPayload = ref('PING');
const waitResponse = ref(true);
const refreshing = ref(false);
const clearingFrames = ref(false);

const isServer = computed(() => props.profile.mode === 'Server');
const isHexEncoding = computed(() => props.profile.encoding === 'HEX');
const status = computed(() => store.tcpStatusById[props.profile.id] ?? null);
const frames = computed<TcpFrameLogEntry[]>(() => {
  const list = store.tcpFramesById[props.profile.id] ?? [];
  return [...list].slice(-80).reverse();
});
const lastResponse = computed(() => store.tcpLastResponseById[props.profile.id] ?? '');

const isConnected = computed(() => Boolean(status.value?.isConnected));
const isListening = computed(() => Boolean(status.value?.isListening));
const connectedClients = computed(() => status.value?.connectedClients ?? 0);

const canStartOrConnect = computed(() => {
  if (!props.canOperate || store.tcpOperating || props.hasUnsavedChanges || !props.profile.enabled) return false;
  return isServer.value ? !isListening.value : !isConnected.value;
});

const canStopOrDisconnect = computed(() => {
  if (!props.canOperate || store.tcpOperating) return false;
  return isServer.value ? isListening.value : isConnected.value;
});

const sendDisabledReason = computed(() => {
  if (!props.canOperate) return '需要硬件操作权限';
  if (props.hasUnsavedChanges) return '当前 Profile 存在未保存修改，请先保存后再调试发送';
  if (!props.profile.enabled) return '当前 Profile 已禁用';
  if (isServer.value) {
    if (!isListening.value) return '服务端尚未启动监听';
    if (connectedClients.value <= 0) return '当前没有客户端接入，无法向对端下发报文';
  }
  return '';
});

const canSend = computed(() => !store.tcpSending && sendDisabledReason.value === '');

const statusBadge = computed(() => {
  const s = status.value;
  if (s?.isListening) {
    return {
      label: `监听中 · ${s.connectedClients ?? 0} 个客户端`,
      badgeClass: 'bg-ok-soft text-ok-soft-fg',
      dotClass: 'bg-ok',
    };
  }
  if (s?.isConnected) {
    return {
      label: '已连接',
      badgeClass: 'bg-ok-soft text-ok-soft-fg',
      dotClass: 'bg-ok',
    };
  }
  if (s?.lastError) {
    return {
      label: '运行异常',
      badgeClass: 'bg-ng-soft text-ng-soft-fg',
      dotClass: 'bg-ng',
    };
  }
  return {
    label: isServer.value ? '未监听' : '未连接',
    badgeClass: 'bg-toolbar text-fg-muted',
    dotClass: 'bg-fg-subtle',
  };
});

watch(
  () => [props.profile.id, props.profile.encoding] as const,
  ([id, encoding], prev) => {
    const preferHex = encoding === 'HEX';
    if (!prev || prev[0] !== id) {
      sendFormat.value = preferHex ? 'hex' : 'text';
      sendPayload.value = preferHex ? '50494E47' : 'PING';
    } else if (preferHex) {
      sendFormat.value = 'hex';
    }
  },
  { immediate: true }
);

function formatTimestamp(raw?: string | null): string {
  if (!raw) return '--';
  const d = new Date(raw);
  if (Number.isNaN(d.getTime())) return raw;
  return d.toLocaleTimeString('zh-CN', { hour12: false });
}

function directionBadgeClass(direction: string): string {
  const upper = String(direction ?? '').toUpperCase();
  if (upper === 'TX' || upper === 'OUT' || upper === 'SEND') {
    return 'bg-info-soft text-info-soft-fg';
  }
  if (upper === 'RX' || upper === 'IN' || upper === 'RECEIVE') {
    return 'bg-ok-soft text-ok-soft-fg';
  }
  return 'bg-toolbar text-fg-muted';
}

async function handleRefresh(): Promise<void> {
  if (refreshing.value) return;
  refreshing.value = true;
  try {
    await store.refreshTcpRuntime(props.profile.id);
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '刷新 TCP 运行状态失败'), 'error');
  } finally {
    refreshing.value = false;
  }
}

function togglePolling(): void {
  if (store.tcpPolling) {
    store.stopTcpPolling();
    return;
  }
  store.startTcpPolling(props.profile.id, 2000);
  void handleRefresh();
}

async function runAction(
  action: () => Promise<{ message?: string }>,
  successFallback: string,
  errorFallback: string
): Promise<void> {
  try {
    const res = await action();
    pushToast(res?.message || successFallback, 'success');
    await store.fetchTcpFrames(props.profile.id).catch(() => {});
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, errorFallback), 'error');
  }
}

const handleConnect = () => runAction(() => store.connectTcp(props.profile.id), 'TCP 已连接', 'TCP 连接失败');
const handleDisconnect = () => runAction(() => store.disconnectTcp(props.profile.id), 'TCP 已断开', '断开 TCP 失败');
const handleStartServer = () => runAction(() => store.startTcpServer(props.profile.id), 'TCP 服务端已启动监听', '启动监听失败');
const handleStopServer = () => runAction(() => store.stopTcpServer(props.profile.id), 'TCP 服务端已停止监听', '停止监听失败');

async function handleSend(): Promise<void> {
  if (!canSend.value) return;
  try {
    const res = await store.sendTcp(props.profile.id, {
      payload: sendPayload.value,
      isHex: isHexEncoding.value || sendFormat.value === 'hex',
      waitResponse: waitResponse.value,
    });
    pushToast(res?.message || 'TCP 报文已发送', 'success');
    await store.fetchTcpFrames(props.profile.id).catch(() => {});
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, 'TCP 发送失败'), 'error');
  }
}

async function handleClearFrames(): Promise<void> {
  if (clearingFrames.value) return;
  clearingFrames.value = true;
  try {
    const res = await store.clearTcpFrames(props.profile.id);
    pushToast(res?.message || 'TCP 收发日志已清空', 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '清空 TCP 日志失败'), 'error');
  } finally {
    clearingFrames.value = false;
  }
}

onBeforeUnmount(() => {
  store.stopTcpPolling();
});
</script>

<template>
  <section
    class="rounded-lg border border-border bg-surface cv-shadow-card"
    data-testid="tcp-runtime-section"
  >
    <!-- Runtime Header -->
    <div class="flex flex-wrap items-center justify-between gap-2 border-b border-[var(--cv-hairline)] px-5 py-3.5">
      <div class="flex min-w-0 items-center gap-2">
        <Activity class="size-4 shrink-0 text-info" />
        <h3 class="text-[14px] font-semibold text-fg">
          {{ isServer ? '服务端监听与报文调试' : '即时连接与收发调试' }}
        </h3>
        <span
          class="inline-flex items-center gap-1.5 rounded-full border border-transparent px-2.5 py-0.5 text-[11.5px] font-medium"
          :class="statusBadge.badgeClass"
          :title="status?.lastError || ''"
          data-testid="tcp-runtime-status-badge"
        >
          <span class="size-1.5 rounded-full" :class="statusBadge.dotClass" />
          {{ statusBadge.label }}
        </span>
      </div>

      <div class="flex flex-wrap items-center gap-1.5">
        <template v-if="isServer">
          <UiButton
            variant="primary"
            size="xs"
            :disabled="!canStartOrConnect"
            data-testid="btn-tcp-server-start"
            @click="handleStartServer"
          >
            <Play class="size-3" />
            <span>启动监听</span>
          </UiButton>
          <UiButton
            variant="secondary"
            size="xs"
            :disabled="!canStopOrDisconnect"
            data-testid="btn-tcp-server-stop"
            @click="handleStopServer"
          >
            <Square class="size-3" />
            <span>停止监听</span>
          </UiButton>
        </template>
        <template v-else>
          <UiButton
            variant="primary"
            size="xs"
            :disabled="!canStartOrConnect"
            data-testid="btn-tcp-connect"
            @click="handleConnect"
          >
            <Plug class="size-3" />
            <span>连接</span>
          </UiButton>
          <UiButton
            variant="secondary"
            size="xs"
            :disabled="!canStopOrDisconnect"
            data-testid="btn-tcp-disconnect"
            @click="handleDisconnect"
          >
            <Unplug class="size-3" />
            <span>断开</span>
          </UiButton>
        </template>

        <span class="mx-0.5 h-4 w-px bg-border" aria-hidden="true" />

        <UiButton
          variant="secondary"
          size="xs"
          :disabled="!canOperate || refreshing"
          data-testid="btn-tcp-refresh-runtime"
          @click="handleRefresh"
        >
          <RefreshCw class="size-3" :class="refreshing && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>

        <UiButton
          :variant="store.tcpPolling ? 'primary' : 'ghost'"
          size="xs"
          :disabled="!canOperate"
          data-testid="btn-tcp-toggle-poll"
          @click="togglePolling"
        >
          <Radio class="size-3" :class="store.tcpPolling && 'animate-pulse'" />
          <span>{{ store.tcpPolling ? '轮询中' : '自动轮询' }}</span>
        </UiButton>
      </div>
    </div>

    <div class="space-y-4 p-5">
      <div
        v-if="hasUnsavedChanges"
        class="flex items-center gap-2 rounded-xl border border-transparent bg-warn-soft px-3.5 py-2.5 text-xs text-warn-soft-fg"
        data-testid="tcp-runtime-unsaved-notice"
      >
        <AlertTriangle class="size-3.5 shrink-0" />
        <span>当前配置存在未保存修改；运行态调试严格依据服务端已保存配置执行，请先点击「保存配置」。</span>
      </div>

      <!-- Endpoint & Last Error Strip -->
      <div class="grid grid-cols-1 gap-2 rounded-xl bg-toolbar/55 px-3.5 py-2.5 text-xs sm:grid-cols-3">
        <div class="truncate">
          <span class="text-fg-subtle">本地端点：</span>
          <span class="font-mono text-fg">{{ status?.localEndpoint || '--' }}</span>
        </div>
        <div class="truncate">
          <span class="text-fg-subtle">{{ isServer ? '已接入客户端：' : '远端端点：' }}</span>
          <span class="font-mono text-fg">
            {{ isServer ? `${connectedClients} 台` : status?.remoteEndpoint || '--' }}
          </span>
        </div>
        <div class="truncate" :title="status?.lastError || ''">
          <span class="text-fg-subtle">最近状态：</span>
          <span :class="status?.lastError ? 'text-ng-soft-fg font-medium' : 'text-fg-muted'">
            {{ status?.lastError || '正常' }}
          </span>
        </div>
      </div>

      <!-- Send & Response Panel -->
      <div class="grid grid-cols-1 gap-3.5 lg:grid-cols-2">
        <div class="space-y-2.5 rounded-xl bg-toolbar/45 p-3.5">
          <div class="flex flex-wrap items-center justify-between gap-2">
            <div class="cv-mac-segment-track inline-flex items-center rounded-lg border border-border bg-toolbar p-0.5 text-xs">
              <button
                type="button"
                :disabled="isHexEncoding"
                class="rounded-[6px] px-2.5 py-0.5 transition-all cursor-pointer disabled:cursor-not-allowed disabled:opacity-50"
                :class="!isHexEncoding && sendFormat === 'text' ? 'cv-mac-segment-thumb bg-surface font-semibold text-fg shadow-xs' : 'font-medium text-fg-muted hover:text-fg'"
                data-testid="btn-tcp-format-text"
                @click="sendFormat = 'text'"
              >
                文本
              </button>
              <button
                type="button"
                class="rounded-[6px] px-2.5 py-0.5 transition-all cursor-pointer"
                :class="isHexEncoding || sendFormat === 'hex' ? 'cv-mac-segment-thumb bg-surface font-semibold text-fg shadow-xs' : 'font-medium text-fg-muted hover:text-fg'"
                data-testid="btn-tcp-format-hex"
                @click="sendFormat = 'hex'"
              >
                HEX
              </button>
            </div>

            <label class="inline-flex items-center gap-1.5 text-xs text-fg-muted select-none cursor-pointer">
              <input
                v-model="waitResponse"
                type="checkbox"
                class="size-3.5 accent-action"
                data-testid="checkbox-tcp-wait-response"
              />
              <span>等待对端回包</span>
            </label>
          </div>

          <p v-if="isHexEncoding" class="text-[11px] text-fg-subtle" data-testid="tcp-hex-encoding-hint">
            当前 Profile 编码为 HEX，发送与接收均按十六进制字节流编解码。
          </p>

          <textarea
            v-model="sendPayload"
            rows="3"
            :placeholder="isHexEncoding || sendFormat === 'hex' ? '输入十六进制报文，例如 50 49 4E 47' : '输入待发送文本，例如 PING'"
            data-testid="input-tcp-send-payload"
            class="w-full rounded-[10px] border border-border bg-surface px-3 py-2 font-mono text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
          />

          <div class="flex flex-wrap items-center justify-between gap-2">
            <span class="text-xs text-fg-subtle">
              {{ sendDisabledReason || '超时时间采用服务端已保存的 Profile 配置' }}
            </span>
            <UiButton
              variant="primary"
              size="xs"
              :disabled="!canSend"
              :title="sendDisabledReason || '发送当前报文'"
              data-testid="btn-tcp-send"
              @click="handleSend"
            >
              <Send class="size-3" />
              <span>{{ isHexEncoding || sendFormat === 'hex' ? '发送 HEX' : '发送文本' }}</span>
            </UiButton>
          </div>
        </div>

        <div class="flex flex-col space-y-2.5 rounded-xl bg-toolbar/45 p-3.5">
          <div class="flex items-center justify-between">
            <span class="text-xs font-medium text-fg">最近响应</span>
            <span class="font-mono text-xs text-fg-subtle">
              {{ status?.lastReceivedAtUtc ? `接收于 ${formatTimestamp(status.lastReceivedAtUtc)}` : '暂无响应' }}
            </span>
          </div>
          <pre
            class="min-h-[84px] flex-1 overflow-auto whitespace-pre-wrap break-all rounded-[10px] bg-surface/90 p-3 font-mono text-xs text-fg"
            data-testid="tcp-last-response"
          >{{ lastResponse || '—' }}</pre>
        </div>
      </div>

      <!-- Frame Log Table -->
      <div class="overflow-hidden rounded-xl bg-toolbar/35">
        <div class="flex items-center justify-between border-b border-[var(--cv-hairline)] px-3.5 py-2.5">
          <div class="flex items-center gap-2">
            <span class="text-xs font-semibold text-fg">收发报文帧日志</span>
            <span class="rounded-full border border-transparent bg-surface px-2.5 py-0.5 font-mono text-[11px] tabular-nums text-fg-muted">
              {{ frames.length }} 条
            </span>
          </div>
          <UiButton
            variant="ghost"
            size="xs"
            :disabled="!canOperate || clearingFrames || frames.length === 0"
            data-testid="btn-tcp-clear-frames"
            @click="handleClearFrames"
          >
            <Trash2 class="size-3" />
            <span>清空日志</span>
          </UiButton>
        </div>

        <div class="max-h-60 overflow-auto">
          <table class="w-full min-w-[600px] border-collapse text-left text-[13px]">
            <thead class="sticky top-0 bg-surface/95 text-[11.5px] text-fg-subtle backdrop-blur-xs">
              <tr class="border-b border-[var(--cv-hairline)]">
                <th class="w-20 px-3.5 py-2 font-medium">时间</th>
                <th class="w-16 px-3.5 py-2 font-medium">方向</th>
                <th class="w-14 px-3.5 py-2 font-medium">字节</th>
                <th class="w-32 px-3.5 py-2 font-medium">对端</th>
                <th class="px-3.5 py-2 font-medium">文本</th>
                <th class="px-3.5 py-2 font-medium">HEX</th>
              </tr>
            </thead>
            <tbody class="divide-y divide-[var(--cv-hairline)]">
              <tr v-if="frames.length === 0">
                <td colspan="6" class="px-3.5 py-7 text-center text-xs text-fg-subtle">暂无收发帧记录</td>
              </tr>
              <tr v-for="frame in frames" :key="frame.id" class="hover:bg-toolbar/60">
                <td class="px-3.5 py-2 font-mono text-xs tabular-nums text-fg-subtle">
                  {{ formatTimestamp(frame.timestampUtc) }}
                </td>
                <td class="px-3.5 py-2">
                  <span
                    class="inline-block rounded-full border border-transparent px-2 py-0.25 font-mono text-[11px] font-medium"
                    :class="directionBadgeClass(frame.direction)"
                  >
                    {{ frame.direction }}
                  </span>
                </td>
                <td class="px-3.5 py-2 font-mono text-xs tabular-nums text-fg-muted">{{ frame.byteCount }}</td>
                <td class="max-w-[140px] truncate px-3.5 py-2 font-mono text-xs text-fg-subtle" :title="frame.remoteEndpoint || ''">
                  {{ frame.remoteEndpoint || '—' }}
                </td>
                <td class="max-w-[200px] truncate px-3.5 py-2 font-mono text-xs text-fg" :title="frame.text">
                  {{ frame.text || '—' }}
                </td>
                <td class="max-w-[200px] truncate px-3.5 py-2 font-mono text-xs text-fg-muted" :title="frame.hex">
                  {{ frame.hex || '—' }}
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
    </div>
  </section>
</template>
