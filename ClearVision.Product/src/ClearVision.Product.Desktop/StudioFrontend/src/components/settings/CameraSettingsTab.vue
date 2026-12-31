<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { Camera, FileImage, RefreshCw, Search, Trash2 } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useCameraStore } from '@/stores/camera';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import UiConfirmDialog from '@/components/ui/UiConfirmDialog.vue';
import UiDialog from '@/components/ui/UiDialog.vue';
import CameraDiscoveryPanel from '@/components/settings/CameraDiscoveryPanel.vue';
import CameraParametersPanel from '@/components/settings/CameraParametersPanel.vue';
import CameraPreviewPanel from '@/components/settings/CameraPreviewPanel.vue';
import PlanarCalibrationWizardDialog from '@/components/settings/PlanarCalibrationWizardDialog.vue';
import type { PlanarSavedEventPayload } from '@/types/planarCalibration';
import {
  createCameraBindingFromDevice,
  createFileCameraBinding,
  getCameraTriggerSummary,
  type CameraBindingConfig,
  type CameraVendor,
  type DiscoveredCameraInfo,
} from '@/types/camera';

const auth = useAuthStore();
const cameraStore = useCameraStore();
const projectsStore = useProjectsStore();
const workspaceStore = useWorkspaceStore();

const loadError = ref('');
const showDiscoveryPanel = ref(false);
const showPlanarWizard = ref(false);
const showFileCamDialog = ref(false);
const fileCamName = ref('');
const fileCamSource = ref('');
const pendingDeleteBinding = ref<CameraBindingConfig | null>(null);
const paramsPanelRef = ref<InstanceType<typeof CameraParametersPanel> | null>(null);

const canEditBindings = computed(() => auth.hasCapability(Capabilities.CAMERA_BINDINGS_UPDATE));
const canPreview = computed(() => auth.hasCapability(Capabilities.CAMERA_PREVIEW_OPERATE));
const canCapture = computed(() => auth.hasCapability(Capabilities.CAMERA_CAPTURE));
const canOperateTrigger = computed(() => auth.hasCapability(Capabilities.TRIGGER_INPUT_OPERATE));
const canAccessCamera = computed(
  () =>
    !auth.isAuthenticated ||
    canEditBindings.value ||
    canPreview.value ||
    canCapture.value ||
    canOperateTrigger.value
);

const boundSerials = computed(() => cameraStore.bindings.map((b) => b.serialNumber));

function getStatusBadge(binding: CameraBindingConfig): { label: string; cls: string } {
  if (binding.hasDuplicateDeviceId) {
    return { label: '设备号冲突', cls: 'bg-ng-soft text-ng-soft-fg' };
  }
  if (cameraStore.previewRunning && cameraStore.previewSession?.cameraBindingId === binding.id) {
    return { label: '预览中', cls: 'bg-ok-soft text-ok-soft-fg' };
  }
  if (binding.isOnline === true) {
    return { label: '在线', cls: 'bg-ok-soft text-ok-soft-fg' };
  }
  if (binding.isOnline === false) {
    return { label: '离线', cls: 'bg-ng-soft text-ng-soft-fg' };
  }
  const raw = String(binding.connectionStatus ?? '').trim();
  const low = raw.toLowerCase();
  if (['connected', 'online', 'ready', 'active'].includes(low)) {
    return { label: raw === 'Online' ? '在线' : '已连接', cls: 'bg-ok-soft text-ok-soft-fg' };
  }
  if (['disconnected', 'offline', 'error', 'disabled', 'unbound'].includes(low)) {
    const labelMap: Record<string, string> = {
      offline: '离线',
      disconnected: '已断开',
      disabled: '已禁用',
      unbound: '未绑定',
      error: '异常',
    };
    return { label: labelMap[low] ?? raw, cls: 'bg-ng-soft text-ng-soft-fg' };
  }
  return { label: raw || '待连接', cls: 'bg-toolbar text-fg-muted' };
}

function openFileCameraWizard(): void {
  fileCamName.value = `文件相机 ${cameraStore.bindings.length + 1}`;
  fileCamSource.value = '';
  showFileCamDialog.value = true;
}

async function handleCreateFileCamera(): Promise<void> {
  const newBinding = createFileCameraBinding({
    displayName: fileCamName.value,
    imagePathOrDeviceId: fileCamSource.value,
    existingCount: cameraStore.bindings.length,
  });
  const nextBindings = [...cameraStore.bindings, newBinding];
  try {
    await cameraStore.saveBindings({ bindings: nextBindings, activeCameraId: newBinding.id });
    cameraStore.selectBinding(newBinding.id);
    showFileCamDialog.value = false;
    pushToast(`已添加虚拟文件相机：${newBinding.displayName}`, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '添加文件相机失败'), 'error');
  }
}

async function refreshBindings(): Promise<void> {
  loadError.value = '';
  try {
    await cameraStore.loadBindings();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    loadError.value = describeApiError(err, '加载相机绑定列表失败');
    pushToast(loadError.value, 'error');
  }
}

async function handleDiscover(vendor: CameraVendor): Promise<void> {
  try {
    const res = await cameraStore.discoverCameras(vendor);
    showDiscoveryPanel.value = true;
    if (res.devices.length > 0) {
      pushToast(`发现 ${res.devices.length} 台在线相机`, 'success');
    } else {
      pushToast(res.diagnostics?.message || '未发现在线相机', 'warning');
    }
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '搜索相机失败'), 'error');
  }
}

async function handleBindDiscovered(payload: {
  device: DiscoveredCameraInfo;
  displayName: string;
}): Promise<void> {
  const newBinding = createCameraBindingFromDevice(payload.device, payload.displayName);
  const nextBindings = [...cameraStore.bindings, newBinding];
  try {
    await cameraStore.saveBindings({ bindings: nextBindings, activeCameraId: newBinding.id });
    cameraStore.selectBinding(newBinding.id);
    pushToast(`已绑定相机：${newBinding.displayName}`, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '添加相机绑定失败'), 'error');
  }
}

function handleRemoveBinding(binding: CameraBindingConfig): void {
  pendingDeleteBinding.value = binding;
}

async function confirmRemoveBinding(): Promise<void> {
  const binding = pendingDeleteBinding.value;
  if (!binding) return;
  if (cameraStore.previewRunning && cameraStore.previewSession?.cameraBindingId === binding.id) {
    await cameraStore.stopContinuousPreview();
  }
  const nextBindings = cameraStore.bindings.filter((b) => b.id !== binding.id);
  try {
    await cameraStore.saveBindings({
      bindings: nextBindings,
      activeCameraId: nextBindings[0]?.id ?? '',
    });
    pendingDeleteBinding.value = null;
    pushToast(`已删除相机绑定：${binding.displayName}`, 'success');
  } catch (err) {
    pendingDeleteBinding.value = null;
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '删除相机绑定失败'), 'error');
  }
}

async function handleSaveParameters(draft: CameraBindingConfig): Promise<void> {
  const nextBindings = cameraStore.bindings.map((b) => (b.id === draft.id ? { ...draft } : b));
  try {
    await cameraStore.saveBindings({ bindings: nextBindings, activeCameraId: draft.id });
    pushToast(`已保存相机配置：${draft.displayName}`, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '保存相机配置失败'), 'error');
  }
}

async function handleStartPreview(): Promise<void> {
  const target = cameraStore.selectedBinding;
  if (!target) return;
  try {
    await cameraStore.startContinuousPreview(target.id);
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '启动连续预览失败'), 'error');
  }
}

async function handleStopPreview(): Promise<void> {
  await cameraStore.stopContinuousPreview();
}

async function handleSoftCapture(): Promise<void> {
  const target = cameraStore.selectedBinding;
  if (!target) return;
  try {
    await cameraStore.softTriggerCapture(target.id);
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '软触发取图失败'), 'error');
  }
}

async function handleLearnEnterDevice(): Promise<void> {
  try {
    pushToast('请触发一次 USB 回车光电传感器...', 'info');
    const res = await cameraStore.learnEnterDevice();
    paramsPanelRef.value?.applyLearnedDeviceId(res.deviceId);
    pushToast('已学习 USB 回车光电设备，请点击“保存相机配置”生效', 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '学习 USB 回车设备失败'), 'error');
  }
}

async function handleRefreshSerialPorts(silent = false): Promise<void> {
  try {
    const ports = await cameraStore.loadSerialPorts();
    const rec = ports.find((p) => p.isRecommended) ?? ports[0];
    if (rec) paramsPanelRef.value?.applyRecommendedPort(rec.portName);
    if (!silent) {
      pushToast(rec ? `已识别推荐串口：${rec.displayName}` : '未发现可用串口设备', rec ? 'success' : 'warning');
    }
  } catch (err) {
    if (isStaleSessionError(err)) return;
    if (!silent) pushToast(describeApiError(err, '识别串口失败'), 'error');
  }
}

async function handleTestSerial(bindingId: string): Promise<void> {
  try {
    pushToast('等待传感器遮挡帧 01 11...', 'info');
    const res = await cameraStore.testSerialPhotoelectric(bindingId);
    pushToast(`串口光电测试成功：${res.portName} 已收到触发信号`, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '串口光电测试失败'), 'error');
  }
}

async function handlePlanarCalibrationSaved(payload: PlanarSavedEventPayload): Promise<void> {
  const assetId = payload.asset?.assetId || '平面标定资产';
  if (payload.projectId) {
    try {
      await projectsStore.refreshProjectDetail(payload.projectId);
    } catch (err) {
      if (isStaleSessionError(err)) return;
      pushToast(`标定资产「${assetId}」已保存，但同步工程详情失败：${describeApiError(err)}`, 'warning');
      return;
    }
  }
  pushToast(`已保存工程标定资产：${assetId}`, 'success');
}

onMounted(() => {
  if (!canAccessCamera.value) return;
  void refreshBindings();
  if (canOperateTrigger.value) {
    void handleRefreshSerialPorts(true);
  }
});

onBeforeUnmount(() => {
  void cameraStore.stopContinuousPreview();
});
</script>

<template>
  <div class="flex flex-1 flex-col gap-4" data-testid="camera-settings-tab">
    <!-- 顶部栏 -->
    <header class="cv-settings-page-header flex flex-wrap items-center justify-between gap-3 rounded-lg border border-border bg-surface px-5 py-4 cv-shadow-card">
      <div class="min-w-0 space-y-1">
        <div class="flex flex-wrap items-center gap-2">
          <Camera class="size-4 shrink-0 text-action" />
          <h2 class="text-[16px] font-semibold tracking-[-0.015em] text-fg">相机管理</h2>
        </div>
        <p class="text-xs text-fg-muted">
          管理已绑定工业相机、自动发现设备、配置曝光增益与光电触发，并进行画面预览校验。
        </p>
      </div>
      <div class="flex flex-wrap items-center gap-2">
        <UiButton
          variant="secondary"
          size="sm"
          :disabled="!canEditBindings || cameraStore.discovering"
          :title="canEditBindings ? '自动扫描所有厂商在线工业相机' : '当前账号没有相机发现与绑定权限'"
          data-testid="btn-discover-all"
          @click="handleDiscover('all')"
        >
          <Search class="size-3.5" />
          <span>{{ cameraStore.discovering ? '扫描中...' : '扫描在线相机' }}</span>
        </UiButton>
        <UiButton
          variant="ghost"
          size="sm"
          :disabled="!canEditBindings || cameraStore.savingBindings"
          data-testid="btn-add-file-camera"
          @click="openFileCameraWizard"
        >
          <FileImage class="size-3.5" />
          <span>添加文件相机</span>
        </UiButton>
        <UiButton
          variant="secondary"
          size="sm"
          :disabled="cameraStore.loadingBindings"
          data-testid="btn-refresh-camera-bindings"
          @click="refreshBindings"
        >
          <RefreshCw class="size-3.5" :class="cameraStore.loadingBindings && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>
      </div>
    </header>

    <div
      v-if="loadError"
      class="rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg"
    >
      {{ loadError }}
    </div>

    <!-- 已绑定相机列表 -->
    <section class="overflow-hidden rounded-lg border border-border bg-surface cv-shadow-card" data-testid="camera-bindings-card">
      <div class="flex items-center justify-between border-b border-[var(--cv-hairline)] px-5 py-3.5">
        <div class="flex items-center gap-2">
          <Camera class="size-4 shrink-0 text-action" />
          <h3 class="text-[14px] font-semibold text-fg">已绑定相机列表</h3>
          <span class="rounded-full border border-transparent bg-toolbar px-2.5 py-0.5 font-mono text-[11.5px] tabular-nums text-fg-muted">
            {{ cameraStore.bindings.length }} 台
          </span>
        </div>
      </div>

      <div v-if="cameraStore.loadingBindings && cameraStore.bindings.length === 0" class="py-10 text-center text-xs text-fg-subtle">
        正在加载相机绑定配置...
      </div>
      <div v-else-if="cameraStore.bindings.length === 0" class="flex flex-col items-center justify-center px-5 py-10 text-center">
        <span class="mb-2.5 grid size-10 place-items-center rounded-full bg-toolbar text-fg-subtle">
          <Camera class="size-5" />
        </span>
        <p class="text-[13px] font-medium text-fg">暂无已绑定相机</p>
        <p class="mt-1 text-xs text-fg-subtle">请点击上方「扫描在线相机」发现设备，或点击「添加文件相机」快速配置离线模拟相机。</p>
      </div>
      <div v-else class="overflow-x-auto">
        <table class="w-full min-w-[680px] border-collapse text-left text-[13px]">
          <thead>
            <tr class="border-b border-[var(--cv-hairline)] text-[11.5px] text-fg-subtle">
              <th class="py-2.5 pl-5 pr-3.5 font-medium">逻辑名称 / 序列号</th>
              <th class="px-3.5 py-2.5 font-medium">IP 地址</th>
              <th class="px-3.5 py-2.5 font-medium">厂商 / 型号</th>
              <th class="px-3.5 py-2.5 font-medium">像素 / 触发</th>
              <th class="px-3.5 py-2.5 font-medium">状态</th>
              <th class="w-16 py-2.5 pl-3.5 pr-5 text-right font-medium">操作</th>
            </tr>
          </thead>
          <tbody class="divide-y divide-[var(--cv-hairline)]">
            <tr
              v-for="binding in cameraStore.bindings"
              :key="binding.id"
              :data-camera-id="binding.id"
              class="cursor-pointer transition-colors"
              :class="cameraStore.selectedBindingId === binding.id ? 'bg-action-soft/60' : 'hover:bg-toolbar/60'"
              @click="cameraStore.selectBinding(binding.id)"
            >
              <td class="py-3 pl-5 pr-3.5">
                <div class="font-medium text-fg">{{ binding.displayName }}</div>
                <div class="font-mono text-xs text-fg-subtle">{{ binding.serialNumber || '未绑定序列号' }}</div>
              </td>
              <td class="px-3.5 py-3 font-mono text-fg-muted">{{ binding.ipAddress || '—' }}</td>
              <td class="px-3.5 py-3 text-fg-muted">
                <div>{{ binding.manufacturer || '—' }}</div>
                <div class="text-xs text-fg-subtle">{{ binding.modelName || '—' }}</div>
              </td>
              <td class="px-3.5 py-3">
                <div class="font-mono text-fg">{{ binding.pixelFormat }}</div>
                <div class="text-xs text-fg-subtle">{{ getCameraTriggerSummary(binding) }}</div>
              </td>
              <td class="px-3.5 py-3">
                <span
                  class="inline-flex items-center rounded-full border border-transparent px-2.5 py-0.5 text-[11.5px] font-medium"
                  :class="getStatusBadge(binding).cls"
                  :title="binding.conflictReason || undefined"
                >
                  {{ getStatusBadge(binding).label }}
                </span>
                <p v-if="binding.conflictReason" class="mt-1 text-[11px] text-ng-soft-fg">{{ binding.conflictReason }}</p>
              </td>
              <td class="py-3 pl-3.5 pr-5 text-right" @click.stop>
                <button
                  type="button"
                  :disabled="!canEditBindings || cameraStore.savingBindings"
                  :title="canEditBindings ? '删除相机绑定' : '当前账号没有修改相机绑定的权限'"
                  class="inline-flex size-7 items-center justify-center rounded-lg border border-transparent text-fg-muted transition-colors hover:bg-ng-soft hover:text-ng cursor-pointer disabled:opacity-35 disabled:cursor-not-allowed"
                  @click="handleRemoveBinding(binding)"
                >
                  <Trash2 class="size-3.5" />
                </button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </section>

    <!-- 相机发现结果面板 -->
    <CameraDiscoveryPanel
      v-if="showDiscoveryPanel"
      :devices="cameraStore.discoveredDevices"
      :diagnostics="cameraStore.discoveryDiagnostics"
      :vendor="cameraStore.lastDiscoverVendor"
      :bound-serials="boundSerials"
      :existing-count="cameraStore.bindings.length"
      :can-edit="canEditBindings"
      :saving="cameraStore.savingBindings"
      @bind="handleBindDiscovered"
      @dismiss="showDiscoveryPanel = false"
    />

    <!-- 参数配置与实时预览 -->
    <div class="grid grid-cols-1 gap-5 xl:grid-cols-12">
      <CameraParametersPanel
        ref="paramsPanelRef"
        class="xl:col-span-7"
        :binding="cameraStore.selectedBinding"
        :can-edit="canEditBindings"
        :can-operate-trigger="canOperateTrigger"
        :saving="cameraStore.savingBindings"
        :learning-enter="cameraStore.learningEnterDevice"
        :loading-serial-ports="cameraStore.loadingSerialPorts"
        :testing-serial="cameraStore.testingSerialPhotoelectric"
        :serial-ports="cameraStore.serialPorts"
        :serial-ports-loaded="cameraStore.serialPortsLoaded"
        @save="handleSaveParameters"
        @learn-enter="handleLearnEnterDevice"
        @refresh-serial-ports="handleRefreshSerialPorts(false)"
        @test-serial="handleTestSerial"
      />

      <CameraPreviewPanel
        class="xl:col-span-5"
        :binding="cameraStore.selectedBinding"
        :preview-running="cameraStore.previewRunning"
        :preview-session="cameraStore.previewSession"
        :preview-frame="cameraStore.previewFrame"
        :preview-error="cameraStore.previewError"
        :actual-fps="cameraStore.actualFps"
        :capturing="cameraStore.capturing"
        :can-preview="canPreview"
        :can-capture="canCapture"
        @start-preview="handleStartPreview"
        @stop-preview="handleStopPreview"
        @soft-capture="handleSoftCapture"
        @open-planar-calibration="showPlanarWizard = true"
      />
    </div>

    <PlanarCalibrationWizardDialog
      v-model:open="showPlanarWizard"
      :binding="cameraStore.selectedBinding"
      :preview-frame="cameraStore.previewFrame"
      :capturing="cameraStore.capturing"
      :can-capture="canCapture"
      :project-id="workspaceStore.currentProject?.id ?? null"
      :project-name="workspaceStore.currentProject?.name ?? null"
      :persistence-revision="workspaceStore.persistenceRevision"
      :can-edit-project="auth.canEditProject"
      @capture-frame="handleSoftCapture"
      @saved="handlePlanarCalibrationSaved"
    />

    <UiConfirmDialog
      :open="Boolean(pendingDeleteBinding)"
      title="删除相机绑定"
      :message="`确定删除相机绑定「${pendingDeleteBinding?.displayName || pendingDeleteBinding?.serialNumber || ''}」吗？`"
      detail="删除后将同步移除该相机的绑定配置，正在运行的实时预览也会自动停止。"
      tone="danger"
      confirm-label="确认删除"
      :loading="cameraStore.savingBindings"
      test-id="camera-delete-confirm-dialog"
      confirm-test-id="btn-camera-delete-confirm"
      cancel-test-id="btn-camera-delete-cancel"
      @update:open="(v) => { if (!v) pendingDeleteBinding = null; }"
      @confirm="confirmRemoveBinding"
    />

    <UiDialog v-model:open="showFileCamDialog" title="添加虚拟文件相机" description="使用本地图像文件模拟工业相机取图，便于无物理硬件时联调工程流程。" size="sm" test-id="file-camera-dialog">
      <div class="grid gap-3 py-1">
        <label class="grid gap-1 text-xs">
          <span class="font-medium text-fg-muted">相机显示名称</span>
          <input
            v-model="fileCamName"
            type="text"
            placeholder="例如：虚拟文件相机 1"
            data-testid="file-camera-name-input"
            class="h-9 w-full rounded-md border border-border bg-surface px-3 text-[13px] text-fg focus:border-action focus:outline-none"
          />
        </label>
        <label class="grid gap-1 text-xs">
          <span class="font-medium text-fg-muted">模拟样本图目录或标识（选填）</span>
          <input
            v-model="fileCamSource"
            type="text"
            placeholder="留空自动分配标识，或填入本地图片路径"
            data-testid="file-camera-source-input"
            class="h-9 w-full rounded-md border border-border bg-surface px-3 font-mono text-[13px] text-fg focus:border-action focus:outline-none"
          />
        </label>
      </div>
      <template #footer>
        <UiButton variant="secondary" size="sm" @click="showFileCamDialog = false">取消</UiButton>
        <UiButton variant="primary" size="sm" :disabled="cameraStore.savingBindings" data-testid="btn-file-camera-submit" @click="handleCreateFileCamera">
          确认添加
        </UiButton>
      </template>
    </UiDialog>
  </div>
</template>
