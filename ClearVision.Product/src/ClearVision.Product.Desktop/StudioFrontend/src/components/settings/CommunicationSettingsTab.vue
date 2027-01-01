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

const canEdit = computed(
  () =>
    auth.hasCapability(Capabilities.SETTINGS_UPDATE) ||
    auth.hasCapability(Capabilities.PLC_SETTINGS_UPDATE) ||
    auth.hasCapability(Capabilities.TCP_PROFILES_UPDATE) ||
    auth.hasCapability(Capabilities.CAMERA_BINDINGS_UPDATE) ||
    auth.hasCapability(Capabilities.PLC_CONNECTION_TEST) ||
    auth.hasCapability(Capabilities.TCP_CONNECTIONS_OPERATE)
);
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
  if (!(error instanceof ApiError)) return [];
  const detailsObj = (error.payload?.details ?? error.details) as Record<string, unknown> | null | undefined;
  const rawErrors = Array.isArray(detailsObj?.errors)
    ? detailsObj.errors
    : Array.isArray(error.payload?.errors)
      ? error.payload.errors
      : null;
  if (!rawErrors) return [];
  return rawErrors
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
    loadError.value = describeApiError(err, '加载设备通讯配置失败');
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
        '配置版本冲突：服务端配置已被其他会话更新，当前表单修改已保留，请先重新加载最新配置后再合并保存。';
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
  <div class="flex flex-1 flex-col gap-4" data-testid="communication-settings-tab">
    <!-- Unified Header Toolbar -->
    <header class="cv-settings-page-header flex flex-wrap items-center justify-between gap-3 rounded-lg border border-border bg-surface px-5 py-4 cv-shadow-card">
      <div class="min-w-0 space-y-1">
        <div class="flex flex-wrap items-center gap-2">
          <Network class="size-4 shrink-0 text-action" />
          <h2 class="text-[16px] font-semibold tracking-[-0.015em] text-fg">设备通讯</h2>
          <span
            v-if="store.dirty"
            class="rounded-full border border-transparent bg-warn-soft px-2.5 py-0.5 text-[11.5px] font-medium text-warn-soft-fg"
            data-testid="comm-dirty-badge"
          >
            有未保存修改
          </span>
        </div>
        <p class="text-xs text-fg-muted">
          统一管理 PLC / Modbus、TCP 与串口设备连接，支持快速连通性测试与 TCP 在线调试。
        </p>
      </div>

      <div class="flex flex-wrap items-center gap-2">
        <UiButton
          variant="secondary"
          size="sm"
          :disabled="store.loading"
          data-testid="btn-comm-reload"
          @click="handleLoad"
        >
          <RefreshCw class="size-3.5" :class="store.loading && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>
        <UiButton
          variant="secondary"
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
          :title="canEdit ? '统一保存全部设备通讯配置到服务端' : '需要工程师或管理员权限'"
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
      class="flex items-center gap-2 rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg"
      data-testid="comm-load-error"
    >
      <AlertCircle class="size-4 shrink-0" />
      <span>{{ loadError }}</span>
    </div>

    <div
      v-if="conflictMessage"
      class="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-transparent bg-warn-soft px-4 py-3 text-xs text-warn-soft-fg"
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
      class="rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg"
      data-testid="comm-validation-errors"
    >
      <p class="font-medium">配置校验未通过：</p>
      <ul class="mt-1 list-disc space-y-0.5 pl-4">
        <li v-for="(msg, idx) in validationErrors" :key="idx">{{ msg }}</li>
      </ul>
    </div>

    <!-- Sub-view Switcher (macOS Segmented Control) -->
    <div class="cv-mac-segment-track inline-flex w-fit items-center gap-1 rounded-xl border border-border bg-toolbar p-1" role="tablist">
      <button
        type="button"
        role="tab"
        :aria-selected="activeSection === 'plc'"
        data-testid="comm-subtab-plc"
        class="inline-flex items-center gap-1.5 rounded-[9px] px-3.5 py-1.5 text-xs transition-all cursor-pointer"
        :class="activeSection === 'plc' ? 'cv-mac-segment-thumb bg-surface font-semibold text-fg shadow-xs' : 'font-medium text-fg-muted hover:text-fg'"
        @click="selectSection('plc')"
      >
        <Cpu class="size-3.5" />
        <span>PLC / Modbus</span>
        <span
          class="rounded-full px-1.5 py-0.25 font-mono text-[11px] tabular-nums"
          :class="activeSection === 'plc' ? 'bg-action-soft text-action-soft-fg' : 'bg-surface-2 text-fg-muted'"
        >
          {{ store.draft.plcProfiles.length }}
        </span>
      </button>
      <button
        type="button"
        role="tab"
        :aria-selected="activeSection === 'tcp'"
        data-testid="comm-subtab-tcp"
        class="inline-flex items-center gap-1.5 rounded-[9px] px-3.5 py-1.5 text-xs transition-all cursor-pointer"
        :class="activeSection === 'tcp' ? 'cv-mac-segment-thumb bg-surface font-semibold text-fg shadow-xs' : 'font-medium text-fg-muted hover:text-fg'"
        @click="selectSection('tcp')"
      >
        <Network class="size-3.5" />
        <span>TCP 通讯</span>
        <span
          class="rounded-full px-1.5 py-0.25 font-mono text-[11px] tabular-nums"
          :class="activeSection === 'tcp' ? 'bg-action-soft text-action-soft-fg' : 'bg-surface-2 text-fg-muted'"
        >
          {{ store.draft.tcpProfiles.length }}
        </span>
      </button>
      <button
        type="button"
        role="tab"
        :aria-selected="activeSection === 'serial'"
        data-testid="comm-subtab-serial"
        class="inline-flex items-center gap-1.5 rounded-[9px] px-3.5 py-1.5 text-xs transition-all cursor-pointer"
        :class="activeSection === 'serial' ? 'cv-mac-segment-thumb bg-surface font-semibold text-fg shadow-xs' : 'font-medium text-fg-muted hover:text-fg'"
        @click="selectSection('serial')"
      >
        <Cable class="size-3.5" />
        <span>串口通讯</span>
        <span
          class="rounded-full px-1.5 py-0.25 font-mono text-[11px] tabular-nums"
          :class="activeSection === 'serial' ? 'bg-action-soft text-action-soft-fg' : 'bg-surface-2 text-fg-muted'"
        >
          {{ store.draft.serialProfiles.length }}
        </span>
      </button>
    </div>

    <!-- Section 1: PLC / Modbus -->
    <PlcProfilesSection v-if="activeSection === 'plc'" :can-edit="canEdit" :can-test="canTestPlc" />

    <!-- Section 2: TCP Communication -->
    <div
      v-else-if="activeSection === 'tcp'"
      class="grid flex-1 grid-cols-1 gap-5 lg:grid-cols-[276px_minmax(0,1fr)]"
      data-testid="tcp-profiles-section"
    >
      <aside class="flex flex-col overflow-hidden rounded-lg border border-border bg-surface cv-shadow-card">
        <div class="flex flex-wrap items-center justify-between gap-1.5 border-b border-[var(--cv-hairline)] px-4 py-3">
          <span class="text-[13px] font-semibold text-fg">TCP 设备连接 ({{ store.draft.tcpProfiles.length }})</span>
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
          class="flex flex-1 flex-col items-center justify-center px-5 py-10 text-center"
          data-testid="tcp-empty-list"
        >
          <span class="mb-2.5 grid size-10 place-items-center rounded-full bg-toolbar text-fg-subtle">
            <Server class="size-5" />
          </span>
          <p class="text-[13px] font-medium text-fg">暂无 TCP 设备连接</p>
          <p class="mt-1 text-xs text-fg-subtle">点击右上角「新增」创建客户端或服务端通讯配置。</p>
        </div>

        <div v-else class="flex-1 overflow-y-auto py-1.5" data-testid="tcp-profile-list">
          <button
            v-for="item in store.draft.tcpProfiles"
            :key="item.id"
            type="button"
            class="mx-2 my-0.5 flex w-[calc(100%-1rem)] flex-col gap-1 rounded-[10px] px-3 py-2.5 text-left transition-colors cursor-pointer"
            :class="
              selectedTcp?.id === item.id
                ? 'bg-action-soft text-fg'
                : 'hover:bg-toolbar/70'
            "
            :data-testid="`tcp-profile-item-${item.id}`"
            @click="handleSelectTcpProfile(item.id)"
          >
            <div class="flex items-center justify-between gap-2">
              <span class="truncate text-xs font-semibold text-fg" :title="item.name">
                {{ item.name || '未命名设备连接' }}
              </span>
              <span class="inline-flex shrink-0 items-center gap-1 text-xs font-medium" :class="getTcpStatusMeta(item).textClass">
                <span class="size-1.5 rounded-full" :class="getTcpStatusMeta(item).dotClass" />
                {{ getTcpStatusMeta(item).label }}
              </span>
            </div>
            <div class="flex items-center justify-between gap-2 text-xs text-fg-muted">
              <span class="inline-flex items-center gap-1.5 truncate font-mono">
                <span
                  class="rounded-full border border-transparent px-2 py-0.25 font-sans text-[11px] font-medium"
                  :class="
                    item.mode === 'Server'
                      ? 'bg-action-soft text-action-soft-fg'
                      : 'bg-info-soft text-info-soft-fg'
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

      <section
        v-else
        class="flex flex-col items-center justify-center rounded-xl border border-border bg-surface px-6 py-10 text-center cv-shadow-card"
      >
        <div class="mb-3 grid size-10 place-items-center rounded-full bg-toolbar text-fg-subtle">
          <Network class="size-5" />
        </div>
        <p class="text-[14px] font-semibold text-fg">尚未选择 TCP 设备连接</p>
        <p class="mt-1 text-xs text-fg-subtle">请从左侧选择一个设备连接，或新增配置后开始调试。</p>
      </section>
    </div>

    <!-- Section 3: Serial Communication -->
    <SerialProfilesSection v-else :can-edit="canEdit" :can-test="canTestPlc" />
  </div>
</template>
