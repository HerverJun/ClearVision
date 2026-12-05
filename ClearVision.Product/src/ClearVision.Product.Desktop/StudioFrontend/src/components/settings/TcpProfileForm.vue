<script setup lang="ts">
import { computed } from 'vue';
import { Save, Trash2 } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import {
  TCP_ENCODINGS,
  TCP_FRAME_MODES,
  TCP_LINE_ENDINGS,
  type TcpCommunicationProfile,
  type TcpEncoding,
  type TcpFrameMode,
  type TcpLineEnding,
  type TcpProfileMode,
} from '@/types/tcp';

const props = defineProps<{
  profile: TcpCommunicationProfile;
  canUpdateProfiles: boolean;
  saving: boolean;
}>();

const emit = defineEmits<{
  update: [patch: Partial<TcpCommunicationProfile>];
  remove: [];
  save: [];
}>();

const isServer = computed(() => props.profile.mode === 'Server');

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
</script>

<template>
  <section
    class="rounded-lg border border-border bg-surface cv-shadow-card"
    data-testid="tcp-config-section"
  >
    <div class="flex flex-wrap items-center justify-between gap-2 border-b border-border px-4 py-3">
      <div class="flex min-w-0 items-center gap-2">
        <h3 class="truncate text-[13px] font-semibold text-fg">
          配置参数 · {{ profile.name || '未命名 Profile' }}
        </h3>
        <span
          class="rounded border px-1.5 py-0.5 text-[10px] font-medium"
          :class="
            isServer
              ? 'border-action/30 bg-action-soft text-action-soft-fg'
              : 'border-info/30 bg-info-soft text-info-soft-fg'
          "
        >
          {{ isServer ? 'Server 服务端监听' : 'Client 客户端连接' }}
        </span>
      </div>

      <label class="inline-flex items-center gap-1.5 text-xs text-fg select-none cursor-pointer">
        <input
          type="checkbox"
          :checked="profile.enabled"
          :disabled="!canUpdateProfiles"
          class="size-3.5 accent-action"
          data-testid="input-tcp-enabled"
          @change="emit('update', { enabled: ($event.target as HTMLInputElement).checked })"
        />
        <span>启用该 Profile</span>
      </label>
    </div>

    <div class="space-y-4 p-4">
      <!-- Basic Identity & Role -->
      <div class="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <label class="space-y-1">
          <span class="block text-[11px] font-medium text-fg-muted">Profile 名称</span>
          <input
            type="text"
            :value="profile.name"
            :disabled="!canUpdateProfiles"
            data-testid="input-tcp-name"
            class="h-8 w-full rounded-md border border-border bg-toolbar px-2.5 text-xs text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
            @input="emit('update', { name: ($event.target as HTMLInputElement).value })"
          />
        </label>

        <div class="space-y-1">
          <span class="block text-[11px] font-medium text-fg-muted">通讯角色</span>
          <div class="grid h-8 grid-cols-2 rounded-md border border-border bg-toolbar p-0.5 text-xs">
            <button
              type="button"
              :disabled="!canUpdateProfiles"
              class="rounded font-medium transition-colors cursor-pointer disabled:cursor-not-allowed disabled:opacity-60"
              :class="!isServer ? 'bg-surface text-fg cv-shadow-card' : 'text-fg-muted hover:text-fg'"
              data-testid="btn-tcp-mode-client"
              @click="onModeChange('Client')"
            >
              客户端 (Client)
            </button>
            <button
              type="button"
              :disabled="!canUpdateProfiles"
              class="rounded font-medium transition-colors cursor-pointer disabled:cursor-not-allowed disabled:opacity-60"
              :class="isServer ? 'bg-surface text-fg cv-shadow-card' : 'text-fg-muted hover:text-fg'"
              data-testid="btn-tcp-mode-server"
              @click="onModeChange('Server')"
            >
              服务端 (Server)
            </button>
          </div>
        </div>

        <label class="space-y-1">
          <span class="block text-[11px] font-medium text-fg-muted">超时时间 (ms)</span>
          <input
            type="number"
            min="100"
            max="600000"
            :value="profile.timeoutMs"
            :disabled="!canUpdateProfiles"
            data-testid="input-tcp-timeout"
            class="h-8 w-full rounded-md border border-border bg-toolbar px-2.5 font-mono text-xs text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
            @input="onNumberInput('timeoutMs', $event)"
          />
        </label>
      </div>

      <!-- Role-Specific Endpoint Config -->
      <div class="rounded-md border border-border bg-toolbar/60 p-3">
        <div class="mb-2.5 flex items-center justify-between gap-2">
          <span class="text-xs font-medium text-fg">
            {{ isServer ? '服务端监听地址与选项' : '客户端目标主机与连接选项' }}
          </span>
          <span class="text-[11px] text-fg-subtle">
            {{ isServer ? '本机将监听该地址和端口等待设备连入' : '作为客户端主动连接目标设备或机器人' }}
          </span>
        </div>

        <div v-if="!isServer" class="grid grid-cols-1 gap-3 sm:grid-cols-2" data-testid="tcp-client-fields">
          <label class="space-y-1">
            <span class="block text-[11px] font-medium text-fg-muted">目标远端主机 (RemoteHost)</span>
            <input
              type="text"
              :value="profile.remoteHost"
              :disabled="!canUpdateProfiles"
              placeholder="127.0.0.1"
              data-testid="input-tcp-remote-host"
              class="h-8 w-full rounded-md border border-border bg-surface px-2.5 font-mono text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
              @input="emit('update', { remoteHost: ($event.target as HTMLInputElement).value })"
            />
          </label>
          <label class="space-y-1">
            <span class="block text-[11px] font-medium text-fg-muted">目标远端端口 (RemotePort)</span>
            <input
              type="number"
              min="1"
              max="65535"
              :value="profile.remotePort"
              :disabled="!canUpdateProfiles"
              data-testid="input-tcp-remote-port"
              class="h-8 w-full rounded-md border border-border bg-surface px-2.5 font-mono text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
              @input="onNumberInput('remotePort', $event)"
            />
          </label>
        </div>

        <div v-else class="grid grid-cols-1 gap-3 sm:grid-cols-2" data-testid="tcp-server-fields">
          <label class="space-y-1">
            <span class="block text-[11px] font-medium text-fg-muted">本地监听地址 (LocalHost)</span>
            <input
              type="text"
              :value="profile.localHost"
              :disabled="!canUpdateProfiles"
              placeholder="127.0.0.1 或 0.0.0.0"
              data-testid="input-tcp-local-host"
              class="h-8 w-full rounded-md border border-border bg-surface px-2.5 font-mono text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
              @input="emit('update', { localHost: ($event.target as HTMLInputElement).value })"
            />
          </label>
          <label class="space-y-1">
            <span class="block text-[11px] font-medium text-fg-muted">本地监听端口 (LocalPort)</span>
            <input
              type="number"
              min="1"
              max="65535"
              :value="profile.localPort"
              :disabled="!canUpdateProfiles"
              data-testid="input-tcp-local-port"
              class="h-8 w-full rounded-md border border-border bg-surface px-2.5 font-mono text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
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

      <!-- Framing & Encoding -->
      <div class="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <label class="space-y-1">
          <span class="block text-[11px] font-medium text-fg-muted">字符编码</span>
          <select
            :value="profile.encoding"
            :disabled="!canUpdateProfiles"
            data-testid="select-tcp-encoding"
            class="h-8 w-full rounded-md border border-border bg-toolbar px-2 text-xs text-fg focus:border-action focus:bg-surface focus:outline-none disabled:opacity-60"
            @change="emit('update', { encoding: ($event.target as HTMLSelectElement).value as TcpEncoding })"
          >
            <option v-for="item in TCP_ENCODINGS" :key="item" :value="item">{{ item }}</option>
          </select>
        </label>

        <label class="space-y-1">
          <span class="block text-[11px] font-medium text-fg-muted">报文分帧模式</span>
          <select
            :value="profile.frameMode"
            :disabled="!canUpdateProfiles"
            data-testid="select-tcp-frame-mode"
            class="h-8 w-full rounded-md border border-border bg-toolbar px-2 text-xs text-fg focus:border-action focus:bg-surface focus:outline-none disabled:opacity-60"
            @change="emit('update', { frameMode: ($event.target as HTMLSelectElement).value as TcpFrameMode })"
          >
            <option v-for="item in TCP_FRAME_MODES" :key="item" :value="item">{{ item }}</option>
          </select>
        </label>

        <label class="space-y-1">
          <span class="block text-[11px] font-medium text-fg-muted">行结束符</span>
          <select
            :value="profile.lineEnding"
            :disabled="!canUpdateProfiles || profile.frameMode !== 'Line'"
            data-testid="select-tcp-line-ending"
            class="h-8 w-full rounded-md border border-border bg-toolbar px-2 text-xs text-fg focus:border-action focus:bg-surface focus:outline-none disabled:opacity-50"
            @change="emit('update', { lineEnding: ($event.target as HTMLSelectElement).value as TcpLineEnding })"
          >
            <option v-for="item in TCP_LINE_ENDINGS" :key="item" :value="item">{{ item }}</option>
          </select>
        </label>

        <label class="space-y-1">
          <span class="block text-[11px] font-medium text-fg-muted">固定字节长度</span>
          <input
            type="number"
            min="1"
            max="1048576"
            :value="profile.fixedLength || ''"
            :disabled="!canUpdateProfiles || profile.frameMode !== 'FixedLength'"
            placeholder="仅 FixedLength 生效"
            data-testid="input-tcp-fixed-length"
            class="h-8 w-full rounded-md border border-border bg-toolbar px-2.5 font-mono text-xs text-fg focus:border-action focus:bg-surface focus:outline-none disabled:opacity-50"
            @input="onNumberInput('fixedLength', $event)"
          />
        </label>
      </div>

      <label class="block space-y-1">
        <span class="block text-[11px] font-medium text-fg-muted">备注说明</span>
        <input
          type="text"
          :value="profile.description"
          :disabled="!canUpdateProfiles"
          placeholder="例如：上料机械手通讯通道"
          data-testid="input-tcp-description"
          class="h-8 w-full rounded-md border border-border bg-toolbar px-2.5 text-xs text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-60"
          @input="emit('update', { description: ($event.target as HTMLInputElement).value })"
        />
      </label>
    </div>

    <!-- Single Save Entry Footer -->
    <div class="flex flex-wrap items-center justify-between gap-2 border-t border-border bg-toolbar/50 px-4 py-2.5">
      <div class="flex items-center gap-2">
        <span class="font-mono text-[11px] text-fg-subtle">ID: {{ profile.id }}</span>
        <UiButton
          variant="danger"
          size="xs"
          :disabled="!canUpdateProfiles || saving"
          :title="canUpdateProfiles ? '从待保存列表中删除当前 Profile' : '需要管理员权限（TCP 配置更新）'"
          data-testid="btn-delete-tcp-profile"
          @click="emit('remove')"
        >
          <Trash2 class="size-3" />
          <span>删除 Profile</span>
        </UiButton>
      </div>

      <UiButton
        variant="primary"
        size="sm"
        :disabled="!canUpdateProfiles || saving"
        :title="canUpdateProfiles ? '保存全部 TCP Profile 配置到服务端' : '需要管理员权限（TCP 配置更新）'"
        data-testid="btn-save-tcp-profiles"
        @click="emit('save')"
      >
        <Save class="size-3.5" />
        <span>{{ saving ? '保存中...' : '保存配置' }}</span>
      </UiButton>
    </div>
  </section>
</template>
