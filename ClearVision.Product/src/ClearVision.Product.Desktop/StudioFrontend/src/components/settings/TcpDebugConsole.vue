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
import { useTcpStore } from '@/stores/tcp';
import UiButton from '@/components/ui/UiButton.vue';
import type { TcpCommunicationProfile, TcpFrameLogEntry } from '@/types/tcp';

const props = defineProps<{
  profile: TcpCommunicationProfile;
  canOperate: boolean;
  hasUnsavedChanges: boolean;
}>();

const tcpStore = useTcpStore();

const sendFormat = ref<'text' | 'hex'>('text');
const sendPayload = ref('PING');
const waitResponse = ref(true);
const refreshing = ref(false);
const clearingFrames = ref(false);

const isServer = computed(() => props.profile.mode === 'Server');
const status = computed(() => tcpStore.statusById[props.profile.id] ?? null);
const frames = computed<TcpFrameLogEntry[]>(() => {
  const list = tcpStore.framesById[props.profile.id] ?? [];
  return [...list].slice(-80).reverse();
});
const lastResponse = computed(() => tcpStore.lastResponseById[props.profile.id] ?? '');

const statusBadge = computed(() => {
  const s = status.value;
  if (s?.isListening) {
    return {
      label: `监听中 · ${s.connectedClients ?? 0} 个客户端`,
      badgeClass: 'border-ok/30 bg-ok-soft text-ok-soft-fg',
      dotClass: 'bg-ok',
    };
  }
  if (s?.isConnected) {
    return {
      label: '已连接',
      badgeClass: 'border-ok/30 bg-ok-soft text-ok-soft-fg',
      dotClass: 'bg-ok',
    };
  }
  if (s?.lastError) {
    return {
      label: '运行异常',
      badgeClass: 'border-ng/30 bg-ng-soft text-ng-soft-fg',
      dotClass: 'bg-ng',
    };
  }
  return {
    label: isServer.value ? '未监听' : '未连接',
    badgeClass: 'border-border bg-toolbar text-fg-muted',
    dotClass: 'bg-fg-subtle',
  };
});

watch(
  () => [props.profile.id, props.profile.encoding, props.profile.frameMode] as const,
  ([, encoding, frameMode], prev) => {
    const preferHex = encoding === 'HEX' || frameMode === 'Hex';
    if (!prev || prev[0] !== props.profile.id) {
      sendFormat.value = preferHex ? 'hex' : 'text';
      sendPayload.value = preferHex ? '50494E47' : 'PING';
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
    return 'border-info/30 bg-info-soft text-info-soft-fg';
  }
  if (upper === 'RX' || upper === 'IN' || upper === 'RECEIVE') {
    return 'border-ok/30 bg-ok-soft text-ok-soft-fg';
  }
  return 'border-border bg-toolbar text-fg-muted';
}

async function handleRefresh(): Promise<void> {
  if (refreshing.value) return;
  refreshing.value = true;
  try {
    await tcpStore.refreshRuntime(props.profile.id);
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '刷新 TCP 运行状态失败'), 'error');
  } finally {
    refreshing.value = false;
  }
}

function togglePolling(): void {
  if (tcpStore.polling) {
    tcpStore.stopPolling();
    return;
  }
  tcpStore.startPolling(props.profile.id, 2000);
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
    await tcpStore.fetchFrames(props.profile.id).catch(() => {});
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, errorFallback), 'error');
  }
}

function handleConnect(): Promise<void> {
  return runAction(() => tcpStore.connect(props.profile.id), 'TCP 已连接', 'TCP 连接失败');
}

function handleDisconnect(): Promise<void> {
  return runAction(() => tcpStore.disconnect(props.profile.id), 'TCP 已断开', '断开 TCP 失败');
}

function handleStartServer(): Promise<void> {
  return runAction(() => tcpStore.startServer(props.profile.id), 'TCP 服务端已启动监听', '启动监听失败');
}

function handleStopServer(): Promise<void> {
  return runAction(() => tcpStore.stopServer(props.profile.id), 'TCP 服务端已停止监听', '停止监听失败');
}

async function handleSend(): Promise<void> {
  try {
    const res = await tcpStore.send(props.profile.id, {
      payload: sendPayload.value,
      isHex: sendFormat.value === 'hex',
      waitResponse: waitResponse.value,
      responseTimeoutMs: props.profile.timeoutMs,
    });
    pushToast(res?.message || 'TCP 报文已发送', 'success');
    await tcpStore.fetchFrames(props.profile.id).catch(() => {});
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, 'TCP 发送失败'), 'error');
  }
}

async function handleClearFrames(): Promise<void> {
  if (clearingFrames.value) return;
  clearingFrames.value = true;
  try {
    const res = await tcpStore.clearFrames(props.profile.id);
    pushToast(res?.message || 'TCP 收发日志已清空', 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '清空 TCP 日志失败'), 'error');
  } finally {
    clearingFrames.value = false;
  }
}

onBeforeUnmount(() => {
  tcpStore.stopPolling();
});
</script>

<template>
  <section
    class="rounded-lg border border-border bg-surface cv-shadow-card"
    data-testid="tcp-runtime-section"
  >
    <!-- Runtime Header -->
    <div class="flex flex-wrap items-center justify-between gap-2 border-b border-border px-4 py-3">
      <div class="flex min-w-0 items-center gap-2">
        <Activity class="size-4 shrink-0 text-info" />
        <h3 class="text-[13px] font-semibold text-fg">即时运行与收发调试</h3>
        <span
          class="inline-flex items-center gap-1.5 rounded-full border px-2 py-0.5 text-[11px] font-medium"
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
            :disabled="!canOperate || tcpStore.operating"
            :title="canOperate ? '按已保存配置启动服务端监听' : '需要 TCP 运行调试权限'"
            data-testid="btn-tcp-server-start"
            @click="handleStartServer"
          >
            <Play class="size-3" />
            <span>启动监听</span>
          </UiButton>
          <UiButton
            variant="secondary"
            size="xs"
            :disabled="!canOperate || tcpStore.operating"
            :title="canOperate ? '停止当前服务端监听' : '需要 TCP 运行调试权限'"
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
            :disabled="!canOperate || tcpStore.operating"
            :title="canOperate ? '按已保存配置建立客户端连接' : '需要 TCP 运行调试权限'"
            data-testid="btn-tcp-connect"
            @click="handleConnect"
          >
            <Plug class="size-3" />
            <span>连接</span>
          </UiButton>
          <UiButton
            variant="secondary"
            size="xs"
            :disabled="!canOperate || tcpStore.operating"
            :title="canOperate ? '断开当前客户端连接' : '需要 TCP 运行调试权限'"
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
          :title="canOperate ? '手动刷新状态与收发帧' : '需要 TCP 运行调试权限'"
          data-testid="btn-tcp-refresh-runtime"
          @click="handleRefresh"
        >
          <RefreshCw class="size-3" :class="refreshing && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>

        <UiButton
          :variant="tcpStore.polling ? 'primary' : 'ghost'"
          size="xs"
          :disabled="!canOperate"
          :title="canOperate ? '每 2 秒自动轮询运行状态与收发日志' : '需要 TCP 运行调试权限'"
          data-testid="btn-tcp-toggle-poll"
          @click="togglePolling"
        >
          <Radio class="size-3" :class="tcpStore.polling && 'animate-pulse'" />
          <span>{{ tcpStore.polling ? '轮询中' : '自动轮询' }}</span>
        </UiButton>
      </div>
    </div>

    <div class="space-y-4 p-4">
      <!-- Unsaved Config Notice -->
      <div
        v-if="hasUnsavedChanges"
        class="flex items-center gap-2 rounded-md border border-warn/30 bg-warn-soft px-3 py-2 text-xs text-warn-soft-fg"
        data-testid="tcp-runtime-unsaved-notice"
      >
        <AlertTriangle class="size-3.5 shrink-0" />
        <span>当前配置有未保存修改；即时连接与收发调试仅使用服务端已保存的配置，请先点击上方「保存配置」使修改生效。</span>
      </div>

      <!-- Endpoint & Last Error Strip -->
      <div class="grid grid-cols-1 gap-2 rounded-md border border-border bg-toolbar px-3 py-2 text-[11px] sm:grid-cols-3">
        <div class="truncate">
          <span class="text-fg-subtle">本地端点：</span>
          <span class="font-mono text-fg">{{ status?.localEndpoint || '--' }}</span>
        </div>
        <div class="truncate">
          <span class="text-fg-subtle">远端端点：</span>
          <span class="font-mono text-fg">{{ status?.remoteEndpoint || '--' }}</span>
        </div>
        <div class="truncate" :title="status?.lastError || ''">
          <span class="text-fg-subtle">最近状态：</span>
          <span :class="status?.lastError ? 'text-ng-soft-fg font-medium' : 'text-fg-muted'">
            {{ status?.lastError || '正常' }}
          </span>
        </div>
      </div>

      <!-- Send & Response Panel -->
      <div class="grid grid-cols-1 gap-3 lg:grid-cols-2">
        <div class="space-y-2 rounded-md border border-border bg-toolbar/50 p-3">
          <div class="flex flex-wrap items-center justify-between gap-2">
            <div class="inline-flex items-center rounded-md border border-border bg-toolbar p-0.5 text-[11px]">
              <button
                type="button"
                class="rounded px-2 py-0.5 font-medium transition-colors cursor-pointer"
                :class="sendFormat === 'text' ? 'bg-surface text-fg cv-shadow-card' : 'text-fg-muted hover:text-fg'"
                data-testid="btn-tcp-format-text"
                @click="sendFormat = 'text'"
              >
                文本
              </button>
              <button
                type="button"
                class="rounded px-2 py-0.5 font-medium transition-colors cursor-pointer"
                :class="sendFormat === 'hex' ? 'bg-surface text-fg cv-shadow-card' : 'text-fg-muted hover:text-fg'"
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
              <span>等待响应 (WaitResponse)</span>
            </label>
          </div>

          <textarea
            v-model="sendPayload"
            rows="3"
            :placeholder="sendFormat === 'hex' ? '输入十六进制报文，例如 50494E47' : '输入待发送文本，例如 PING'"
            data-testid="input-tcp-send-payload"
            class="w-full rounded-md border border-border bg-surface px-2.5 py-2 font-mono text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
          />

          <div class="flex items-center justify-between gap-2">
            <span class="text-[11px] text-fg-subtle">
              响应超时：{{ profile.timeoutMs }} ms
            </span>
            <UiButton
              variant="primary"
              size="xs"
              :disabled="!canOperate || tcpStore.sending"
              :title="canOperate ? '发送当前报文' : '需要 TCP 运行调试权限'"
              data-testid="btn-tcp-send"
              @click="handleSend"
            >
              <Send class="size-3" />
              <span>{{ sendFormat === 'hex' ? '发送 HEX' : '发送文本' }}</span>
            </UiButton>
          </div>
        </div>

        <div class="flex flex-col space-y-2 rounded-md border border-border bg-toolbar/50 p-3">
          <div class="flex items-center justify-between">
            <span class="text-xs font-medium text-fg">最近响应</span>
            <span class="font-mono text-[11px] text-fg-subtle">
              {{ status?.lastReceivedAtUtc ? `接收于 ${formatTimestamp(status.lastReceivedAtUtc)}` : '暂无响应' }}
            </span>
          </div>
          <pre
            class="min-h-[84px] flex-1 overflow-auto whitespace-pre-wrap break-all rounded-md border border-border bg-surface p-2.5 font-mono text-xs text-fg"
            data-testid="tcp-last-response"
          >{{ lastResponse || '—' }}</pre>
        </div>
      </div>

      <!-- Frame Log Table -->
      <div class="overflow-hidden rounded-md border border-border">
        <div class="flex items-center justify-between border-b border-border bg-toolbar px-3 py-2">
          <div class="flex items-center gap-2">
            <span class="text-xs font-medium text-fg">收发报文帧日志</span>
            <span class="rounded border border-border bg-surface px-1.5 py-0.25 font-mono text-[10px] tabular-nums text-fg-muted">
              {{ frames.length }} 条
            </span>
          </div>
          <UiButton
            variant="ghost"
            size="xs"
            :disabled="!canOperate || clearingFrames || frames.length === 0"
            :title="canOperate ? '清空当前 Profile 收发日志' : '需要 TCP 运行调试权限'"
            data-testid="btn-tcp-clear-frames"
            @click="handleClearFrames"
          >
            <Trash2 class="size-3" />
            <span>清空日志</span>
          </UiButton>
        </div>

        <div class="max-h-60 overflow-auto">
          <table class="w-full min-w-[600px] border-collapse text-left text-xs">
            <thead class="sticky top-0 bg-toolbar text-[11px] text-fg-muted">
              <tr class="border-b border-border">
                <th class="w-20 px-3 py-1.5 font-medium">时间</th>
                <th class="w-16 px-3 py-1.5 font-medium">方向</th>
                <th class="w-14 px-3 py-1.5 font-medium">字节</th>
                <th class="w-32 px-3 py-1.5 font-medium">对端</th>
                <th class="px-3 py-1.5 font-medium">文本</th>
                <th class="px-3 py-1.5 font-medium">HEX</th>
              </tr>
            </thead>
            <tbody class="divide-y divide-border/70">
              <tr v-if="frames.length === 0">
                <td colspan="6" class="px-3 py-6 text-center text-xs text-fg-subtle">
                  暂无收发帧记录
                </td>
              </tr>
              <tr
                v-for="frame in frames"
                :key="frame.id"
                class="hover:bg-toolbar/60"
              >
                <td class="px-3 py-1.5 font-mono text-[11px] tabular-nums text-fg-subtle">
                  {{ formatTimestamp(frame.timestampUtc) }}
                </td>
                <td class="px-3 py-1.5">
                  <span
                    class="inline-block rounded border px-1.5 py-0.25 font-mono text-[10px] font-medium"
                    :class="directionBadgeClass(frame.direction)"
                  >
                    {{ frame.direction }}
                  </span>
                </td>
                <td class="px-3 py-1.5 font-mono text-[11px] tabular-nums text-fg-muted">
                  {{ frame.byteCount }}
                </td>
                <td class="max-w-[140px] truncate px-3 py-1.5 font-mono text-[11px] text-fg-subtle" :title="frame.remoteEndpoint || ''">
                  {{ frame.remoteEndpoint || '—' }}
                </td>
                <td class="max-w-[200px] truncate px-3 py-1.5 font-mono text-[11px] text-fg" :title="frame.text">
                  {{ frame.text || '—' }}
                </td>
                <td class="max-w-[200px] truncate px-3 py-1.5 font-mono text-[11px] text-fg-muted" :title="frame.hex">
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
