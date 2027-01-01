<script setup lang="ts">
import { computed } from 'vue';
import { Copy, Trash2 } from 'lucide-vue-next';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import UiSelect from '@/components/ui/UiSelect.vue';
import {
  isLoopbackHost,
  TCP_ENCODINGS,
  TCP_FRAME_MODE_LABELS,
  TCP_FRAME_MODES,
  TCP_LINE_ENDING_LABELS,
  TCP_LINE_ENDINGS,
  TCP_OPERATIONS,
  type TcpCommunicationProfile,
  type TcpEncoding,
  type TcpFrameMode,
  type TcpLineEnding,
  type TcpOperation,
  type TcpProfileMode,
} from '@/types/communicationProfiles';

const props = defineProps<{
  profile: TcpCommunicationProfile;
  canUpdateProfiles: boolean;
  saving: boolean;
}>();

const emit = defineEmits<{
  update: [patch: Partial<TcpCommunicationProfile>];
  remove: [];
}>();

const isServer = computed(() => props.profile.mode === 'Server');
const effectiveHost = computed(() => (isServer.value ? props.profile.localHost : props.profile.remoteHost));
const loopbackAllowed = computed(() => isLoopbackHost(effectiveHost.value));
const isAllOperationsAllowed = computed(
  () => props.profile.allowedOperations.length === 0 || props.profile.allowedOperations.length === TCP_OPERATIONS.length
);
const encodingOptions = TCP_ENCODINGS.map((item) => ({ value: item, label: item }));
const frameModeOptions = TCP_FRAME_MODES.map((item) => ({ value: item, label: TCP_FRAME_MODE_LABELS[item] }));
const lineEndingOptions = TCP_LINE_ENDINGS.map((item) => ({ value: item, label: TCP_LINE_ENDING_LABELS[item] }));
const canStripDelimiter = computed(
  () => props.profile.frameMode === 'Line' || props.profile.frameMode === 'Delimiter'
);
const TCP_OPERATION_LABELS: Readonly<Record<TcpOperation, string>> = {
  SendAndReceive: '发送并接收',
  SendOnly: '仅发送',
  ReceiveOnly: '仅接收',
};

function applyRobotPreset(preset: 'csv' | 'json'): void {
  if (!props.canUpdateProfiles) return;
  if (preset === 'csv') {
    emit('update', {
      encoding: 'UTF8',
      frameMode: 'Line',
      lineEnding: 'CRLF',
      stripDelimiter: true,
      sampleResponse: '0.00,0.00,0.00,OK',
    });
    pushToast('已应用通用机器人 CSV（按行/CRLF）参数预设', 'info');
  } else {
    emit('update', {
      encoding: 'UTF8',
      frameMode: 'Line',
      lineEnding: 'LF',
      stripDelimiter: true,
      sampleResponse: '{"x":0,"y":0,"rz":0,"ok":true}',
    });
    pushToast('已应用通用机器人 JSON（按行/LF）参数预设', 'info');
  }
}

function toggleOperation(op: TcpOperation): void {
  if (!props.canUpdateProfiles) return;
  const current = props.profile.allowedOperations;
  const next = current.includes(op)
    ? current.filter((item) => item !== op)
    : TCP_OPERATIONS.filter((item) => item === op || current.includes(item));
  emit('update', { allowedOperations: next });
}

function onNumberInput(
  field: 'remotePort' | 'localPort' | 'timeoutMs' | 'fixedLength',
  event: Event
): void {
  const parsed = Number.parseInt((event.target as HTMLInputElement).value, 10);
  emit('update', { [field]: Number.isFinite(parsed) ? parsed : 0 });
}

function onModeChange(mode: TcpProfileMode): void {
  emit('update', { mode });
}

async function copyProfileId(): Promise<void> {
  if (!props.profile.id) return;
  try {
    await navigator.clipboard.writeText(props.profile.id);
    pushToast(`已复制连接标识：${props.profile.id}`, 'success');
  } catch {
    pushToast(`连接标识：${props.profile.id}`, 'info');
  }
}
</script>

<template>
  <section
    class="rounded-lg border border-border bg-surface cv-shadow-card"
    data-testid="tcp-config-section"
  >
    <div class="flex flex-wrap items-center justify-between gap-2 border-b border-[var(--cv-hairline)] px-5 py-3.5">
      <div class="flex min-w-0 items-center gap-2">
        <h3 class="truncate text-[14px] font-semibold text-fg">
          配置参数 · {{ profile.name || '未命名设备连接' }}
        </h3>
        <span
          class="rounded-full border border-transparent px-2.5 py-0.5 text-[11.5px] font-medium"
          :class="
            isServer
              ? 'bg-action-soft text-action-soft-fg'
              : 'bg-info-soft text-info-soft-fg'
          "
        >
          {{ isServer ? '服务端监听' : '客户端连接' }}
        </span>
      </div>

      <div class="flex flex-wrap items-center gap-2">
        <UiButton
          variant="ghost"
          size="xs"
          :disabled="!canUpdateProfiles"
          data-testid="btn-tcp-preset-robot-csv"
          @click="applyRobotPreset('csv')"
        >
          机器人 CSV 预设
        </UiButton>
        <UiButton
          variant="ghost"
          size="xs"
          :disabled="!canUpdateProfiles"
          data-testid="btn-tcp-preset-robot-json"
          @click="applyRobotPreset('json')"
        >
          机器人 JSON 预设
        </UiButton>
        <label class="inline-flex items-center gap-2 text-xs text-fg select-none cursor-pointer">
          <input
            type="checkbox"
            :checked="profile.enabled"
            :disabled="!canUpdateProfiles"
            class="cv-mac-switch cv-mac-switch-sm accent-action cursor-pointer"
            data-testid="input-tcp-enabled"
            @change="emit('update', { enabled: ($event.target as HTMLInputElement).checked })"
          />
          <span>启用连接</span>
        </label>
      </div>
    </div>

    <div class="space-y-4 p-5">
      <!-- Basic Identity & Role -->
      <div class="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <label class="space-y-1">
          <span class="block text-xs font-medium text-fg-muted">连接标识</span>
          <div class="flex items-center gap-1.5">
            <input
              type="text"
              :value="profile.id"
              :disabled="!canUpdateProfiles"
              data-testid="input-tcp-id"
              class="h-9 min-w-0 flex-1 rounded-md border border-border bg-toolbar px-2.5 font-mono text-xs text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
              @input="emit('update', { id: ($event.target as HTMLInputElement).value.trim() })"
            />
            <button
              type="button"
              title="复制连接标识"
              aria-label="复制连接标识"
              data-testid="btn-copy-tcp-id"
              class="inline-flex size-9 shrink-0 items-center justify-center rounded-[10px] border border-transparent bg-toolbar text-fg-muted transition-colors hover:bg-surface-2 hover:text-fg cursor-pointer"
              @click="copyProfileId"
            >
              <Copy class="size-3.5" />
            </button>
          </div>
        </label>

        <label class="space-y-1">
          <span class="block text-xs font-medium text-fg-muted">连接名称</span>
          <input
            type="text"
            :value="profile.name"
            :disabled="!canUpdateProfiles"
            data-testid="input-tcp-name"
            class="h-9 w-full rounded-md border border-border bg-toolbar px-2.5 text-[13px] text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
            @input="emit('update', { name: ($event.target as HTMLInputElement).value })"
          />
        </label>

        <div class="space-y-1">
          <span class="block text-xs font-medium text-fg-muted">通讯角色</span>
          <div class="cv-mac-segment-track grid h-9 grid-cols-2 rounded-[10px] border border-border bg-toolbar p-1 text-xs">
            <button
              type="button"
              :disabled="!canUpdateProfiles"
              class="rounded-[7px] transition-all cursor-pointer disabled:cursor-not-allowed disabled:opacity-60"
              :class="!isServer ? 'cv-mac-segment-thumb bg-surface font-semibold text-fg shadow-xs' : 'font-medium text-fg-muted hover:text-fg'"
              data-testid="btn-tcp-mode-client"
              @click="onModeChange('Client')"
            >
              客户端 (Client)
            </button>
            <button
              type="button"
              :disabled="!canUpdateProfiles"
              class="rounded-[7px] transition-all cursor-pointer disabled:cursor-not-allowed disabled:opacity-60"
              :class="isServer ? 'cv-mac-segment-thumb bg-surface font-semibold text-fg shadow-xs' : 'font-medium text-fg-muted hover:text-fg'"
              data-testid="btn-tcp-mode-server"
              @click="onModeChange('Server')"
            >
              服务端 (Server)
            </button>
          </div>
        </div>

        <label class="space-y-1">
          <span class="block text-xs font-medium text-fg-muted">超时时间 (ms)</span>
          <input
            type="number"
            min="100"
            max="600000"
            :value="profile.timeoutMs"
            :disabled="!canUpdateProfiles"
            data-testid="input-tcp-timeout"
            class="h-9 w-full rounded-md border border-border bg-toolbar px-2.5 font-mono text-[13px] text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
            @input="onNumberInput('timeoutMs', $event)"
          />
        </label>
      </div>

      <!-- Role-Specific Endpoint Config -->
      <div class="rounded-xl bg-toolbar/45 p-4">
        <div class="mb-2.5 flex items-center justify-between gap-2">
          <span class="text-xs font-medium text-fg">
            {{ isServer ? '服务端监听地址与选项' : '客户端目标主机与连接选项' }}
          </span>
          <span class="text-xs text-fg-subtle">
            {{ isServer ? '本机将监听该地址和端口等待设备连入' : '作为客户端主动连接目标设备或机器人' }}
          </span>
        </div>

        <div v-if="!isServer" class="grid grid-cols-1 gap-3 sm:grid-cols-2" data-testid="tcp-client-fields">
          <label class="space-y-1">
            <span class="block text-xs font-medium text-fg-muted">目标远端主机 (RemoteHost)</span>
            <input
              type="text"
              :value="profile.remoteHost"
              :disabled="!canUpdateProfiles"
              placeholder="127.0.0.1"
              data-testid="input-tcp-remote-host"
              class="h-9 w-full rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
              @input="emit('update', { remoteHost: ($event.target as HTMLInputElement).value })"
            />
          </label>
          <label class="space-y-1">
            <span class="block text-xs font-medium text-fg-muted">目标远端端口 (RemotePort)</span>
            <input
              type="number"
              min="1"
              max="65535"
              :value="profile.remotePort"
              :disabled="!canUpdateProfiles"
              data-testid="input-tcp-remote-port"
              class="h-9 w-full rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
              @input="onNumberInput('remotePort', $event)"
            />
          </label>
        </div>

        <div v-else class="grid grid-cols-1 gap-3 sm:grid-cols-2" data-testid="tcp-server-fields">
          <label class="space-y-1">
            <span class="block text-xs font-medium text-fg-muted">本地监听地址 (LocalHost)</span>
            <input
              type="text"
              :value="profile.localHost"
              :disabled="!canUpdateProfiles"
              placeholder="127.0.0.1 或 0.0.0.0"
              data-testid="input-tcp-local-host"
              class="h-9 w-full rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
              @input="emit('update', { localHost: ($event.target as HTMLInputElement).value })"
            />
          </label>
          <label class="space-y-1">
            <span class="block text-xs font-medium text-fg-muted">本地监听端口 (LocalPort)</span>
            <input
              type="number"
              min="1"
              max="65535"
              :value="profile.localPort"
              :disabled="!canUpdateProfiles"
              data-testid="input-tcp-local-port"
              class="h-9 w-full rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
              @input="onNumberInput('localPort', $event)"
            />
          </label>
        </div>

        <div class="mt-3 flex flex-wrap items-center gap-4 text-xs text-fg-muted">
          <label class="inline-flex items-center gap-1.5 select-none cursor-pointer">
            <input
              type="checkbox"
              :checked="profile.keepAlive"
              :disabled="!canUpdateProfiles"
              class="size-3.5 accent-action"
              @change="emit('update', { keepAlive: ($event.target as HTMLInputElement).checked })"
            />
            <span>KeepAlive</span>
          </label>
          <label v-if="!isServer" class="inline-flex items-center gap-1.5 select-none cursor-pointer">
            <input
              type="checkbox"
              :checked="profile.reconnect"
              :disabled="!canUpdateProfiles"
              class="size-3.5 accent-action"
              @change="emit('update', { reconnect: ($event.target as HTMLInputElement).checked })"
            />
            <span>断线自动重连 (Reconnect)</span>
          </label>
          <label class="inline-flex items-center gap-1.5 select-none cursor-pointer">
            <input
              type="checkbox"
              :checked="profile.connectOnStartup"
              :disabled="!canUpdateProfiles"
              class="size-3.5 accent-action"
              @change="emit('update', { connectOnStartup: ($event.target as HTMLInputElement).checked })"
            />
            <span>{{ isServer ? '启动时自动监听' : '启动时自动连接' }}</span>
          </label>
        </div>
      </div>

      <!-- Framing & Encoding (FrameMode = Raw / Line / Delimiter / FixedLength; HEX belongs solely to Encoding) -->
      <div class="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <div class="space-y-1">
          <span class="block text-xs font-medium text-fg-muted">报文编码</span>
          <UiSelect
            :model-value="profile.encoding"
            :options="encodingOptions"
            :disabled="!canUpdateProfiles"
            aria-label="报文编码"
            test-id="select-tcp-encoding"
            @update:model-value="(val) => emit('update', { encoding: val as TcpEncoding })"
          />
        </div>

        <div class="space-y-1">
          <span class="block text-xs font-medium text-fg-muted">报文分帧模式</span>
          <UiSelect
            :model-value="profile.frameMode"
            :options="frameModeOptions"
            :disabled="!canUpdateProfiles"
            aria-label="报文分帧模式"
            test-id="select-tcp-frame-mode"
            @update:model-value="(val) => emit('update', { frameMode: val as TcpFrameMode })"
          />
        </div>

        <div class="space-y-1">
          <span class="block text-xs font-medium text-fg-muted">行结束符</span>
          <UiSelect
            :model-value="profile.lineEnding"
            :options="lineEndingOptions"
            :disabled="!canUpdateProfiles || profile.frameMode !== 'Line'"
            aria-label="行结束符"
            test-id="select-tcp-line-ending"
            @update:model-value="(val) => emit('update', { lineEnding: val as TcpLineEnding })"
          />
        </div>

        <label class="space-y-1">
          <span class="block text-xs font-medium text-fg-muted">固定字节长度</span>
          <input
            type="number"
            min="1"
            max="1048576"
            :value="profile.fixedLength || ''"
            :disabled="!canUpdateProfiles || profile.frameMode !== 'FixedLength'"
            placeholder="仅 FixedLength 生效"
            data-testid="input-tcp-fixed-length"
            class="h-9 w-full rounded-md border border-border bg-toolbar px-2.5 font-mono text-[13px] text-fg focus:border-action focus:bg-surface focus:outline-none disabled:opacity-50"
            @input="onNumberInput('fixedLength', $event)"
          />
        </label>

        <label class="space-y-1 sm:col-span-2">
          <span class="block text-xs font-medium text-fg-muted">自定义分隔符（仅 Delimiter 生效）</span>
          <input
            type="text"
            :value="profile.delimiter"
            :disabled="!canUpdateProfiles || profile.frameMode !== 'Delimiter'"
            placeholder="例如 \\r\\n 或 ;"
            data-testid="input-tcp-delimiter"
            class="h-9 w-full rounded-md border border-border bg-toolbar px-2.5 font-mono text-[13px] text-fg focus:border-action focus:bg-surface focus:outline-none disabled:opacity-50"
            @input="emit('update', { delimiter: ($event.target as HTMLInputElement).value })"
          />
        </label>

        <div class="flex items-end pb-2 sm:col-span-2">
          <label
            class="inline-flex items-center gap-1.5 text-xs select-none"
            :class="!canUpdateProfiles || !canStripDelimiter ? 'cursor-not-allowed text-fg-subtle' : 'cursor-pointer text-fg'"
          >
            <input
              type="checkbox"
              :checked="profile.stripDelimiter"
              :disabled="!canUpdateProfiles || !canStripDelimiter"
              class="size-3.5 accent-action"
              data-testid="checkbox-tcp-strip-delimiter"
              @change="emit('update', { stripDelimiter: ($event.target as HTMLInputElement).checked })"
            />
            <span>接收时自动去除行尾/分隔符</span>
          </label>
        </div>
      </div>

      <!-- Permissions & AI Sandbox Controls -->
      <div class="space-y-3 rounded-xl bg-toolbar/45 p-4">
        <div class="flex flex-wrap items-center justify-between gap-2">
          <div class="flex flex-wrap items-center gap-3 text-xs">
            <span class="font-medium text-fg-muted">允许操作权限</span>
            <label
              v-for="op in TCP_OPERATIONS"
              :key="op"
              class="inline-flex items-center gap-1.5 select-none"
              :class="canUpdateProfiles ? 'cursor-pointer text-fg' : 'cursor-not-allowed text-fg-subtle'"
            >
              <input
                type="checkbox"
                :checked="profile.allowedOperations.includes(op)"
                :disabled="!canUpdateProfiles"
                class="size-3.5 accent-action"
                :data-testid="`checkbox-tcp-op-${op}`"
                @change="toggleOperation(op)"
              />
              <span>{{ TCP_OPERATION_LABELS[op] }}</span>
            </label>
          </div>
          <span
            class="rounded-full border border-transparent bg-surface px-2.5 py-0.5 text-[11px] text-fg-muted"
            data-testid="tcp-allowed-ops-badge"
          >
            {{ isAllOperationsAllowed ? '全部允许（全不选或全选等效）' : `仅允许 ${profile.allowedOperations.length} 项` }}
          </span>
        </div>

        <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <label class="space-y-1">
            <span class="block text-xs font-medium text-fg-muted">沙盒模拟回包内容</span>
            <input
              type="text"
              :value="profile.sampleResponse"
              :disabled="!canUpdateProfiles"
              placeholder="例如：ACK\\r\\n"
              data-testid="input-tcp-sample-response"
              class="h-9 w-full rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
              @input="emit('update', { sampleResponse: ($event.target as HTMLInputElement).value })"
            />
          </label>
          <div class="flex items-end pb-2">
            <label
              class="inline-flex items-center gap-1.5 text-xs select-none"
              :class="!canUpdateProfiles || !loopbackAllowed ? 'cursor-not-allowed text-fg-subtle' : 'cursor-pointer text-fg'"
              :title="
                loopbackAllowed
                  ? '允许 AI 沙盒对该本地回环 TCP 通道发起联调收发'
                  : '仅支持本机回环地址（127.0.0.1 / localhost / ::1）启用沙盒虚拟联调'
              "
            >
              <input
                type="checkbox"
                :checked="profile.allowSandboxLiveTest"
                :disabled="!canUpdateProfiles || !loopbackAllowed"
                class="size-3.5 accent-action"
                data-testid="checkbox-tcp-sandbox"
                @change="emit('update', { allowSandboxLiveTest: ($event.target as HTMLInputElement).checked })"
              />
              <span>允许 AI 沙盒虚拟联调（仅本机回环）</span>
            </label>
          </div>
        </div>
      </div>

      <label class="block space-y-1">
        <span class="block text-xs font-medium text-fg-muted">备注说明</span>
        <input
          type="text"
          :value="profile.description"
          :disabled="!canUpdateProfiles"
          placeholder="例如：上料机械手通讯通道"
          data-testid="input-tcp-description"
          class="h-9 w-full rounded-md border border-border bg-toolbar px-2.5 text-[13px] text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
          @input="emit('update', { description: ($event.target as HTMLInputElement).value })"
        />
      </label>
    </div>

    <div class="flex flex-wrap items-center justify-between gap-2 border-t border-[var(--cv-hairline)] px-5 py-3">
      <UiButton
        variant="danger"
        size="xs"
        :disabled="!canUpdateProfiles || saving"
        :title="canUpdateProfiles ? '从待保存列表中删除当前设备连接' : '需要工程师或管理员权限'"
        data-testid="btn-delete-tcp-profile"
        @click="emit('remove')"
      >
        <Trash2 class="size-3" />
        <span>删除连接</span>
      </UiButton>

      <span class="text-xs text-fg-subtle">修改后请点击页面顶部「保存配置」统一提交。</span>
    </div>
  </section>
</template>
