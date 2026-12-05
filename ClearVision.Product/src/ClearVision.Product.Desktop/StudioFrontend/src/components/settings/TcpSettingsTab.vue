<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import {
  AlertCircle,
  AlertTriangle,
  Network,
  Plus,
  RefreshCw,
  Save,
  Server,
} from 'lucide-vue-next';
import {
  ApiError,
  describeApiError,
  isPersistenceConflictError,
  isStaleSessionError,
} from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import { useAuthStore } from '@/stores/auth';
import { useTcpStore } from '@/stores/tcp';
import UiButton from '@/components/ui/UiButton.vue';
import TcpProfileForm from '@/components/settings/TcpProfileForm.vue';
import TcpDebugConsole from '@/components/settings/TcpDebugConsole.vue';
import type { TcpCommunicationProfile, TcpCommunicationValidationIssue } from '@/types/tcp';

const auth = useAuthStore();
const tcpStore = useTcpStore();

const loadError = ref('');
const conflictMessage = ref('');
const validationErrors = ref<string[]>([]);

const canUpdateProfiles = computed(() => auth.hasCapability(Capabilities.TCP_PROFILES_UPDATE));
const canOperate = computed(() => auth.hasCapability(Capabilities.TCP_CONNECTIONS_OPERATE));
const selected = computed(() => tcpStore.selectedProfile);

function getProfileEndpoint(profile: TcpCommunicationProfile): string {
  return profile.mode === 'Server'
    ? `${profile.localHost}:${profile.localPort}`
    : `${profile.remoteHost}:${profile.remotePort}`;
}

function getListStatusMeta(profile: TcpCommunicationProfile): {
  label: string;
  dotClass: string;
  textClass: string;
} {
  const status = tcpStore.statusById[profile.id];
  if (status?.isListening) {
    return { label: `监听中 ${status.connectedClients ?? 0}`, dotClass: 'bg-ok', textClass: 'text-ok-soft-fg' };
  }
  if (status?.isConnected) {
    return { label: '已连接', dotClass: 'bg-ok', textClass: 'text-ok-soft-fg' };
  }
  if (status?.lastError) {
    return { label: '异常', dotClass: 'bg-ng', textClass: 'text-ng-soft-fg' };
  }
  return {
    label: profile.mode === 'Server' ? '未监听' : '未连接',
    dotClass: 'bg-fg-subtle',
    textClass: 'text-fg-subtle',
  };
}

function extractValidationMessages(error: unknown): string[] {
  if (!(error instanceof ApiError) || !error.payload || !Array.isArray(error.payload.errors)) return [];
  return error.payload.errors
    .map((item) => {
      if (!item || typeof item !== 'object') return '';
      const issue = item as Partial<TcpCommunicationValidationIssue>;
      return typeof issue.message === 'string' ? issue.message.trim() : '';
    })
    .filter(Boolean);
}

async function hydrateStatuses(): Promise<void> {
  if (!canOperate.value || tcpStore.profiles.length === 0) return;
  await Promise.all(
    tcpStore.profiles.map((profile) => tcpStore.fetchStatus(profile.id).catch(() => null))
  );
  if (tcpStore.selectedProfile) {
    await tcpStore.fetchFrames(tcpStore.selectedProfile.id).catch(() => []);
  }
}

async function handleLoad(): Promise<void> {
  loadError.value = '';
  conflictMessage.value = '';
  validationErrors.value = [];
  try {
    await tcpStore.loadProfiles();
    await hydrateStatuses();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    loadError.value = describeApiError(err, '加载 TCP Profile 配置失败');
    pushToast(loadError.value, 'error');
  }
}

async function handleSelectProfile(id: string): Promise<void> {
  tcpStore.selectProfile(id);
  if (canOperate.value) {
    await tcpStore.refreshRuntime(id).catch(() => {});
  }
}

function handleAddProfile(): void {
  conflictMessage.value = '';
  validationErrors.value = [];
  tcpStore.addProfile();
}

function handleRemoveSelected(): void {
  if (!selected.value) return;
  conflictMessage.value = '';
  validationErrors.value = [];
  tcpStore.removeProfile(selected.value.id);
}

function handleUpdateSelected(patch: Partial<TcpCommunicationProfile>): void {
  if (!selected.value) return;
  validationErrors.value = [];
  tcpStore.updateProfile(selected.value.id, patch);
}

async function handleSave(): Promise<void> {
  conflictMessage.value = '';
  validationErrors.value = [];
  try {
    const res = await tcpStore.saveProfiles();
    pushToast(res?.message || 'TCP Profile 配置已保存', 'success');
    await hydrateStatuses();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    if (isPersistenceConflictError(err)) {
      conflictMessage.value =
        '配置版本冲突（409）：服务端 TCP 配置已被其他操作更新，当前表单修改已保留，请先重新加载最新配置后再修改保存。';
      pushToast('TCP 配置版本冲突，请先重新加载服务端最新配置', 'warning');
      return;
    }
    const issues = extractValidationMessages(err);
    if (issues.length > 0) validationErrors.value = issues;
    pushToast(describeApiError(err, '保存 TCP 配置失败'), 'error');
  }
}

onMounted(() => {
  void handleLoad();
});

onBeforeUnmount(() => {
  tcpStore.stopPolling();
});
</script>

<template>
  <div class="flex h-full flex-col gap-3 overflow-y-auto bg-bg p-4" data-testid="tcp-settings-tab">
    <!-- Top Header -->
    <div class="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border bg-surface px-4 py-3 cv-shadow-card">
      <div class="min-w-0">
        <div class="flex flex-wrap items-center gap-2">
          <Network class="size-4 text-action" />
          <h2 class="text-sm font-semibold text-fg">TCP 通讯</h2>
          <span
            v-if="tcpStore.revision !== null"
            class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-[10px] tabular-nums text-fg-muted"
            data-testid="tcp-config-revision"
          >
            rev #{{ tcpStore.revision }}
          </span>
          <span
            v-if="tcpStore.dirty"
            class="rounded border border-warn/30 bg-warn-soft px-1.5 py-0.5 text-[10px] font-medium text-warn-soft-fg"
            data-testid="tcp-dirty-badge"
          >
            有未保存修改
          </span>
        </div>
        <p class="mt-0.5 text-xs text-fg-muted">
          管理全局客户端 / 服务端 TCP 通讯 Profile，区分「配置保存」与「即时连接/收发调试」。
        </p>
      </div>

      <div class="flex items-center gap-2">
        <UiButton
          variant="secondary"
          size="sm"
          :disabled="tcpStore.loading"
          data-testid="btn-tcp-reload"
          @click="handleLoad"
        >
          <RefreshCw class="size-3.5" :class="tcpStore.loading && 'animate-spin'" />
          <span>重新加载</span>
        </UiButton>
        <UiButton
          variant="primary"
          size="sm"
          :disabled="!canUpdateProfiles"
          :title="canUpdateProfiles ? '新增一个 TCP Profile' : '需要管理员权限（TCP 配置更新）'"
          data-testid="btn-add-tcp-profile"
          @click="handleAddProfile"
        >
          <Plus class="size-3.5" />
          <span>新增 Profile</span>
        </UiButton>
      </div>
    </div>

    <!-- Load Error Banner -->
    <div
      v-if="loadError"
      class="flex items-center gap-2 rounded-md border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      data-testid="tcp-load-error"
    >
      <AlertCircle class="size-4 shrink-0" />
      <span>{{ loadError }}</span>
    </div>

    <!-- 409 Conflict Banner -->
    <div
      v-if="conflictMessage"
      class="flex flex-wrap items-center justify-between gap-2 rounded-md border border-warn/40 bg-warn-soft px-3.5 py-2.5 text-xs text-warn-soft-fg"
      data-testid="tcp-conflict-banner"
    >
      <div class="flex items-center gap-2">
        <AlertTriangle class="size-4 shrink-0" />
        <span>{{ conflictMessage }}</span>
      </div>
      <UiButton variant="secondary" size="xs" @click="handleLoad">加载服务端最新配置</UiButton>
    </div>

    <!-- 422 Validation Errors -->
    <div
      v-if="validationErrors.length > 0"
      class="rounded-md border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      data-testid="tcp-validation-errors"
    >
      <p class="font-medium">配置校验未通过：</p>
      <ul class="mt-1 list-disc space-y-0.5 pl-4">
        <li v-for="(msg, idx) in validationErrors" :key="idx">{{ msg }}</li>
      </ul>
    </div>

    <!-- Main Two-Column Layout -->
    <div class="grid flex-1 grid-cols-1 gap-4 lg:grid-cols-[270px_minmax(0,1fr)]">
      <!-- Left: Profile List -->
      <aside class="flex flex-col overflow-hidden rounded-lg border border-border bg-surface cv-shadow-card">
        <div class="flex items-center justify-between border-b border-border bg-toolbar px-3.5 py-2.5">
          <span class="text-xs font-semibold text-fg">Profile 列表 ({{ tcpStore.profiles.length }})</span>
        </div>

        <div
          v-if="tcpStore.loading && !tcpStore.loaded"
          class="flex flex-1 items-center justify-center p-6 text-xs text-fg-subtle"
        >
          正在加载 TCP Profile...
        </div>

        <div
          v-else-if="tcpStore.profiles.length === 0"
          class="flex flex-1 flex-col items-center justify-center p-6 text-center"
          data-testid="tcp-empty-list"
        >
          <Server class="mb-2 size-7 text-fg-subtle/60" />
          <p class="text-xs font-medium text-fg">暂无 TCP Profile</p>
          <p class="mt-1 text-[11px] text-fg-subtle">点击「新增 Profile」创建客户端或服务端通讯配置。</p>
        </div>

        <div v-else class="flex-1 divide-y divide-border/70 overflow-y-auto" data-testid="tcp-profile-list">
          <button
            v-for="item in tcpStore.profiles"
            :key="item.id"
            type="button"
            class="flex w-full flex-col gap-1 border-l-2 px-3.5 py-2.5 text-left transition-colors cursor-pointer"
            :class="
              selected?.id === item.id
                ? 'border-l-action bg-action-soft/70'
                : 'border-l-transparent hover:bg-toolbar/70'
            "
            :data-testid="`tcp-profile-item-${item.id}`"
            @click="handleSelectProfile(item.id)"
          >
            <div class="flex items-center justify-between gap-2">
              <span class="truncate text-xs font-semibold text-fg" :title="item.name">
                {{ item.name || '未命名 Profile' }}
              </span>
              <span class="inline-flex shrink-0 items-center gap-1 text-[10px] font-medium" :class="getListStatusMeta(item).textClass">
                <span class="size-1.5 rounded-full" :class="getListStatusMeta(item).dotClass" />
                {{ getListStatusMeta(item).label }}
              </span>
            </div>
            <div class="flex items-center justify-between gap-2 text-[11px] text-fg-muted">
              <span class="inline-flex items-center gap-1.5 truncate font-mono">
                <span
                  class="rounded border px-1 py-0.25 font-sans text-[10px] font-medium"
                  :class="
                    item.mode === 'Server'
                      ? 'border-action/30 bg-action-soft text-action-soft-fg'
                      : 'border-info/30 bg-info-soft text-info-soft-fg'
                  "
                >
                  {{ item.mode === 'Server' ? '服务端' : '客户端' }}
                </span>
                <span class="truncate">{{ getProfileEndpoint(item) }}</span>
              </span>
              <span v-if="!item.enabled" class="shrink-0 text-[10px] text-fg-subtle">已禁用</span>
            </div>
          </button>
        </div>
      </aside>

      <!-- Right: Config Editor + Instant Runtime Debug Console -->
      <div v-if="selected" class="flex min-w-0 flex-col gap-4">
        <TcpProfileForm
          :profile="selected"
          :can-update-profiles="canUpdateProfiles"
          :saving="tcpStore.saving"
          @update="handleUpdateSelected"
          @remove="handleRemoveSelected"
          @save="handleSave"
        />

        <TcpDebugConsole
          :profile="selected"
          :can-operate="canOperate"
          :has-unsaved-changes="tcpStore.dirty"
        />
      </div>

      <!-- Right Empty Placeholder -->
      <div
        v-else
        class="flex flex-col items-center justify-center rounded-lg border border-dashed border-border bg-surface p-10 text-center"
      >
        <Network class="mb-2.5 size-8 text-fg-subtle/60" />
        <p class="text-sm font-medium text-fg">
          {{ tcpStore.dirty ? 'Profile 列表已清空（待保存）' : '尚未选择 TCP Profile' }}
        </p>
        <p class="mt-1 text-xs text-fg-subtle">
          {{
            tcpStore.dirty
              ? '请点击下方「保存配置」提交删除，或重新新增 Profile。'
              : '请从左侧选择一个 Profile，或新增配置后开始调试。'
          }}
        </p>
        <div class="mt-4 flex items-center gap-2">
          <UiButton
            v-if="tcpStore.dirty"
            variant="primary"
            size="sm"
            :disabled="!canUpdateProfiles || tcpStore.saving"
            :title="canUpdateProfiles ? '保存清空后的 TCP 配置到服务端' : '需要管理员权限（TCP 配置更新）'"
            data-testid="btn-save-tcp-profiles"
            @click="handleSave"
          >
            <Save class="size-3.5" />
            <span>{{ tcpStore.saving ? '保存中...' : '保存配置' }}</span>
          </UiButton>
          <UiButton
            :variant="tcpStore.dirty ? 'secondary' : 'primary'"
            size="sm"
            :disabled="!canUpdateProfiles"
            :title="canUpdateProfiles ? '新增一个 TCP Profile' : '需要管理员权限（TCP 配置更新）'"
            @click="handleAddProfile"
          >
            <Plus class="size-3.5" />
            <span>新增 Profile</span>
          </UiButton>
        </div>
      </div>
    </div>
  </div>
</template>
