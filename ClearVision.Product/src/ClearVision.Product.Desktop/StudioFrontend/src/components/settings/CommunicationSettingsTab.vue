<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import {
  AlertCircle,
  AlertTriangle,
  Cable,
  Cpu,
  FlaskConical,
  Network,
  Plus,
  RefreshCw,
  RotateCcw,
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
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import UiButton from '@/components/ui/UiButton.vue';
import PlcProfilesSection from '@/components/settings/PlcProfilesSection.vue';
import SerialProfilesSection from '@/components/settings/SerialProfilesSection.vue';
import TcpProfileForm from '@/components/settings/TcpProfileForm.vue';
import TcpDebugConsole from '@/components/settings/TcpDebugConsole.vue';
import type {
  CommunicationValidationError,
  TcpCommunicationProfile,
} from '@/types/communicationProfiles';

type CommSection = 'plc' | 'tcp' | 'serial';

const props = defineProps<{
  section?: CommSection;
}>();

const emit = defineEmits<{
  'update:section': [section: CommSection];
}>();

const auth = useAuthStore();
const store = useCommunicationProfilesStore();

const activeSection = ref<CommSection>(props.section ?? 'plc');
const loadError = ref('');
const conflictMessage = ref('');
const validationErrors = ref<string[]>([]);

watch(
  () => props.section,
  (next) => {
    if (next && next !== activeSection.value) {
      activeSection.value = next;
    }
  }
);

function selectSection(next: CommSection): void {
  activeSection.value = next;
  emit('update:section', next);
}

const canEdit = computed(() => auth.hasCapability(Capabilities.SETTINGS_UPDATE));
const canTestPlc = computed(
  () => auth.hasCapability(Capabilities.PLC_CONNECTION_TEST) || canEdit.value
);
const canOperateTcp = computed(
  () => auth.hasCapability(Capabilities.TCP_CONNECTIONS_OPERATE) || canEdit.value
);
const canAccessProfiles = computed(
  () => !auth.isAuthenticated || canEdit.value || canTestPlc.value || canOperateTcp.value
);

const selectedTcp = computed(() => store.selectedTcpProfile);

function extractValidationMessages(error: unknown): string[] {
  if (!(error instanceof ApiError) || !error.payload || !Array.isArray(error.payload.errors)) return [];
  return error.payload.errors
    .map((item) => {
      if (!item || typeof item !== 'object') return '';
      const issue = item as Partial<CommunicationValidationError>;
      const msg = typeof issue.message === 'string' ? issue.message.trim() : '';
      const loc = typeof issue.field === 'string' ? issue.field : typeof issue.path === 'string' ? issue.path : '';
      return loc && msg ? `${loc}: ${msg}` : msg;
    })
    .filter(Boolean);
}

function getTcpEndpoint(profile: TcpCommunicationProfile): string {
  return profile.mode === 'Server'
    ? `${profile.localHost}:${profile.localPort}`
    : `${profile.remoteHost}:${profile.remotePort}`;
}

function getTcpStatusMeta(profile: TcpCommunicationProfile): {
  label: string;
  dotClass: string;
  textClass: string;
} {
  const status = store.tcpStatusById[profile.id];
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

async function hydrateTcpStatuses(): Promise<void> {
  if (!canOperateTcp.value || store.draft.tcpProfiles.length === 0) return;
  await Promise.all(
    store.draft.tcpProfiles.map((profile) => store.fetchTcpStatus(profile.id).catch(() => null))
  );
  if (store.selectedTcpProfile) {
    await store.fetchTcpFrames(store.selectedTcpProfile.id).catch(() => []);
  }
}

async function handleLoad(): Promise<void> {
  loadError.value = '';
  conflictMessage.value = '';
  validationErrors.value = [];
  try {
    await store.load();
    await hydrateTcpStatuses();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    loadError.value = describeApiError(err, '加载设备通讯 Profile 失败');
    pushToast(loadError.value, 'error');
  }
}

async function handleSave(): Promise<void> {
  if (store.saving || store.loading) return;
  conflictMessage.value = '';
  validationErrors.value = [];
  try {
    const res = await store.save();
    pushToast(res.message || '设备通讯配置已保存', 'success');
    await hydrateTcpStatuses();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    if (isPersistenceConflictError(err)) {
      conflictMessage.value =
        '配置版本冲突（409）：服务端配置已被其他会话更新，当前表单修改已保留，请先重新加载最新配置后再合并保存。';
      pushToast('配置版本冲突，请先重新加载最新配置', 'warning');
      return;
    }
    const issues = extractValidationMessages(err);
    if (issues.length > 0) validationErrors.value = issues;
    pushToast(describeApiError(err, '保存设备通讯配置失败'), 'error');
  }
}

async function handleSelectTcpProfile(id: string): Promise<void> {
  store.selectTcpProfile(id);
  if (canOperateTcp.value && store.saved.tcpProfiles.some((p) => p.id === id)) {
    await store.refreshTcpRuntime(id).catch(() => {});
  }
}

function handleAddTcpProfile(): void {
  conflictMessage.value = '';
  validationErrors.value = [];
  store.addTcpProfile();
}

function handleAddVirtualTcpPreset(): void {
  conflictMessage.value = '';
  validationErrors.value = [];
  const created = store.addVirtualTcpPreset();
  if (created) {
    pushToast('已添加虚拟 TCP 预设（lab-tcp）到草稿，请点击顶部「保存配置」生效', 'info');
  } else {
    store.selectTcpProfile('lab-tcp');
    pushToast('虚拟 TCP 预设（lab-tcp）已存在', 'info');
  }
}

function handleUpdateSelectedTcp(patch: Partial<TcpCommunicationProfile>): void {
  if (!selectedTcp.value) return;
  validationErrors.value = [];
  store.updateTcpProfile(selectedTcp.value.id, patch);
}

function handleRemoveSelectedTcp(): void {
  if (!selectedTcp.value) return;
  conflictMessage.value = '';
  validationErrors.value = [];
  store.removeTcpProfile(selectedTcp.value.id);
}

onMounted(() => {
  if (canAccessProfiles.value && (!store.loaded || !store.dirty)) {
    void handleLoad();
  }
});

onBeforeUnmount(() => {
  store.stopTcpPolling();
});
</script>

<template>
  <div class="flex h-full flex-col gap-3 overflow-y-auto bg-bg p-4" data-testid="communication-settings-tab">
    <!-- Unified Header Toolbar -->
    <header class="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-border bg-surface px-4 py-3 cv-shadow-card">
      <div class="min-w-0">
        <div class="flex flex-wrap items-center gap-2">
          <Network class="size-4 text-action" />
          <h2 class="text-base font-semibold text-fg">设备通讯</h2>
          <span
            v-if="store.revision !== null"
            class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-xs tabular-nums text-fg-muted"
            data-testid="comm-config-revision"
          >
            rev #{{ store.revision }}
          </span>
          <span
            v-if="store.dirty"
            class="rounded border border-warn/30 bg-warn-soft px-1.5 py-0.5 text-xs font-medium text-warn-soft-fg"
            data-testid="comm-dirty-badge"
          >
            有未保存修改
          </span>
        </div>
        <p class="mt-0.5 text-xs text-fg-muted">
          统一管理 PLC / Modbus、TCP 与串口通讯 Profile，支持乐观锁保存、PLC 连通性测试与 TCP 在线调试。
        </p>
      </div>

      <div class="flex flex-wrap items-center gap-2">
        <UiButton
          variant="ghost"
          size="sm"
          :disabled="store.loading"
          data-testid="btn-comm-reload"
          @click="handleLoad"
        >
          <RefreshCw class="size-3.5" :class="store.loading && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>
        <UiButton
          variant="ghost"
          size="sm"
          :disabled="!store.dirty || store.saving"
          data-testid="btn-comm-discard"
          @click="store.discardChanges()"
        >
          <RotateCcw class="size-3.5" />
          <span>撤销修改</span>
        </UiButton>
        <UiButton
          variant="primary"
          size="sm"
          data-testid="btn-comm-save"
          :disabled="!canEdit || !store.dirty || store.saving || store.loading"
          :title="canEdit ? '统一保存全部通讯 Profile 到服务端' : '需要管理员权限'"
          @click="handleSave"
        >
          <Save class="size-3.5" />
          <span>{{ store.saving ? '保存中...' : '保存配置' }}</span>
        </UiButton>
      </div>
    </header>

    <!-- Error / Conflict / Validation Banners -->
    <div
      v-if="loadError"
      class="flex items-center gap-2 rounded-md border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      data-testid="comm-load-error"
    >
      <AlertCircle class="size-4 shrink-0" />
      <span>{{ loadError }}</span>
    </div>

    <div
      v-if="conflictMessage"
      class="flex flex-wrap items-center justify-between gap-2 rounded-md border border-warn/40 bg-warn-soft px-3.5 py-2.5 text-xs text-warn-soft-fg"
      data-testid="comm-conflict-banner"
    >
      <div class="flex items-center gap-2">
        <AlertTriangle class="size-4 shrink-0" />
        <span>{{ conflictMessage }}</span>
      </div>
      <UiButton variant="secondary" size="xs" @click="handleLoad">重新加载最新配置</UiButton>
    </div>

    <div
      v-if="validationErrors.length > 0"
      class="rounded-md border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      data-testid="comm-validation-errors"
    >
      <p class="font-medium">配置校验未通过：</p>
      <ul class="mt-1 list-disc space-y-0.5 pl-4">
        <li v-for="(msg, idx) in validationErrors" :key="idx">{{ msg }}</li>
      </ul>
    </div>

    <!-- Sub-view Switcher -->
    <div class="inline-flex w-fit items-center gap-1 rounded-lg border border-border bg-surface p-1" role="tablist">
      <button
        type="button"
        role="tab"
        :aria-selected="activeSection === 'plc'"
        data-testid="comm-subtab-plc"
        class="inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 text-xs font-medium transition-colors cursor-pointer"
        :class="activeSection === 'plc' ? 'bg-action text-action-fg shadow-xs' : 'text-fg-muted hover:bg-toolbar hover:text-fg'"
        @click="selectSection('plc')"
      >
        <Cpu class="size-3.5" />
        <span>PLC / Modbus</span>
        <span class="rounded-full bg-black/15 px-1.5 py-0.25 font-mono text-[11px] tabular-nums">
          {{ store.draft.plcProfiles.length }}
        </span>
      </button>
      <button
        type="button"
        role="tab"
        :aria-selected="activeSection === 'tcp'"
        data-testid="comm-subtab-tcp"
        class="inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 text-xs font-medium transition-colors cursor-pointer"
        :class="activeSection === 'tcp' ? 'bg-action text-action-fg shadow-xs' : 'text-fg-muted hover:bg-toolbar hover:text-fg'"
        @click="selectSection('tcp')"
      >
        <Network class="size-3.5" />
        <span>TCP 通讯</span>
        <span class="rounded-full bg-black/15 px-1.5 py-0.25 font-mono text-[11px] tabular-nums">
          {{ store.draft.tcpProfiles.length }}
        </span>
      </button>
      <button
        type="button"
        role="tab"
        :aria-selected="activeSection === 'serial'"
        data-testid="comm-subtab-serial"
        class="inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 text-xs font-medium transition-colors cursor-pointer"
        :class="activeSection === 'serial' ? 'bg-action text-action-fg shadow-xs' : 'text-fg-muted hover:bg-toolbar hover:text-fg'"
        @click="selectSection('serial')"
      >
        <Cable class="size-3.5" />
        <span>串口通讯</span>
        <span class="rounded-full bg-black/15 px-1.5 py-0.25 font-mono text-[11px] tabular-nums">
          {{ store.draft.serialProfiles.length }}
        </span>
      </button>
    </div>

    <!-- Section 1: PLC / Modbus -->
    <PlcProfilesSection v-if="activeSection === 'plc'" :can-edit="canEdit" :can-test="canTestPlc" />

    <!-- Section 2: TCP Communication -->
    <div
      v-else-if="activeSection === 'tcp'"
      class="grid flex-1 grid-cols-1 gap-4 lg:grid-cols-[270px_minmax(0,1fr)]"
      data-testid="tcp-profiles-section"
    >
      <aside class="flex flex-col overflow-hidden rounded-lg border border-border bg-surface cv-shadow-card">
        <div class="flex flex-wrap items-center justify-between gap-1.5 border-b border-border bg-toolbar px-3 py-2.5">
          <span class="text-xs font-semibold text-fg">TCP Profile ({{ store.draft.tcpProfiles.length }})</span>
          <div class="flex items-center gap-1">
            <UiButton
              variant="ghost"
              size="xs"
              :disabled="!canEdit"
              title="添加本地回环虚拟 TCP 联调预设（lab-tcp -> 127.0.0.1:19000）"
              data-testid="btn-add-virtual-tcp-preset"
              @click="handleAddVirtualTcpPreset"
            >
              <FlaskConical class="size-3" />
              <span>虚拟预设</span>
            </UiButton>
            <UiButton
              variant="secondary"
              size="xs"
              :disabled="!canEdit"
              data-testid="btn-add-tcp-profile"
              @click="handleAddTcpProfile"
            >
              <Plus class="size-3" />
              <span>新增</span>
            </UiButton>
          </div>
        </div>

        <div
          v-if="store.draft.tcpProfiles.length === 0"
          class="flex flex-1 flex-col items-center justify-center p-6 text-center"
          data-testid="tcp-empty-list"
        >
          <Server class="mb-2 size-7 text-fg-subtle/60" />
          <p class="text-xs font-medium text-fg">暂无 TCP Profile</p>
          <p class="mt-1 text-xs text-fg-subtle">点击右上角「新增」创建客户端或服务端通讯配置。</p>
        </div>

        <div v-else class="flex-1 divide-y divide-border/70 overflow-y-auto" data-testid="tcp-profile-list">
          <button
            v-for="item in store.draft.tcpProfiles"
            :key="item.id"
            type="button"
            class="flex w-full flex-col gap-1 border-l-2 px-3.5 py-2.5 text-left transition-colors cursor-pointer"
            :class="
              selectedTcp?.id === item.id
                ? 'border-l-action bg-action-soft/70'
                : 'border-l-transparent hover:bg-toolbar/70'
            "
            :data-testid="`tcp-profile-item-${item.id}`"
            @click="handleSelectTcpProfile(item.id)"
          >
            <div class="flex items-center justify-between gap-2">
              <span class="truncate text-xs font-semibold text-fg" :title="item.name">
                {{ item.name || '未命名 Profile' }}
              </span>
              <span class="inline-flex shrink-0 items-center gap-1 text-xs font-medium" :class="getTcpStatusMeta(item).textClass">
                <span class="size-1.5 rounded-full" :class="getTcpStatusMeta(item).dotClass" />
                {{ getTcpStatusMeta(item).label }}
              </span>
            </div>
            <div class="flex items-center justify-between gap-2 text-xs text-fg-muted">
              <span class="inline-flex items-center gap-1.5 truncate font-mono">
                <span
                  class="rounded border px-1 py-0.25 font-sans text-xs font-medium"
                  :class="
                    item.mode === 'Server'
                      ? 'border-action/30 bg-action-soft text-action-soft-fg'
                      : 'border-info/30 bg-info-soft text-info-soft-fg'
                  "
                >
                  {{ item.mode === 'Server' ? '服务端' : '客户端' }}
                </span>
                <span class="truncate">{{ getTcpEndpoint(item) }}</span>
              </span>
              <span v-if="!item.enabled" class="shrink-0 text-xs text-fg-subtle">已禁用</span>
            </div>
          </button>
        </div>
      </aside>

      <div v-if="selectedTcp" class="flex min-w-0 flex-col gap-4">
        <TcpProfileForm
          :profile="selectedTcp"
          :can-update-profiles="canEdit"
          :saving="store.saving"
          @update="handleUpdateSelectedTcp"
          @remove="handleRemoveSelectedTcp"
        />
        <TcpDebugConsole
          :profile="selectedTcp"
          :can-operate="canOperateTcp"
          :has-unsaved-changes="!store.isTcpProfileSavedUnchanged(selectedTcp)"
        />
      </div>

      <div
        v-else
        class="flex flex-col items-center justify-center rounded-lg border border-dashed border-border bg-surface p-10 text-center"
      >
        <Network class="mb-2.5 size-8 text-fg-subtle/60" />
        <p class="text-sm font-medium text-fg">尚未选择 TCP Profile</p>
        <p class="mt-1 text-xs text-fg-subtle">请从左侧选择一个 Profile，或新增配置后开始调试。</p>
      </div>
    </div>

    <!-- Section 3: Serial Communication -->
    <SerialProfilesSection v-else :can-edit="canEdit" />
  </div>
</template>
