<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { useRouter } from 'vue-router';
import webMessageBridge from '@/engine/core/messaging/webMessageBridge.js';
import UiConfirmDialog from '@/components/ui/UiConfirmDialog.vue';
import UnsupervisedEvaluatePanel from '@/components/unsupervised/UnsupervisedEvaluatePanel.vue';
import UnsupervisedModelList from '@/components/unsupervised/UnsupervisedModelList.vue';
import UnsupervisedTrainWizard from '@/components/unsupervised/UnsupervisedTrainWizard.vue';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import {
  FILE_PICKED_EVENT,
  PICK_FILE_COMMAND,
  extractPickedFilePaths,
  isWebView2HostAvailable,
  unwrapBridgePayload,
} from '@/lib/filePicker';
import { pushToast } from '@/lib/toast';
import { useConfirmDialog } from '@/lib/useConfirmDialog';
import { useAuthStore } from '@/stores/auth';
import { useUnsupervisedModelsStore } from '@/stores/unsupervisedModels';
import { useWorkspaceStore } from '@/stores/workspace';
import type { UnsupervisedModelRecord, UnsupervisedTrainRequest } from '@/types/unsupervised';

type FolderPickTarget = 'ok' | 'valNg' | 'evalOk' | 'evalNg';

const router = useRouter();
const authStore = useAuthStore();
const workspaceStore = useWorkspaceStore();
const store = useUnsupervisedModelsStore();

const mode = ref<'wizard' | 'detail'>('wizard');
const busyImporting = ref(false);
const wizardRef = ref<InstanceType<typeof UnsupervisedTrainWizard> | null>(null);
const evalPanelRef = ref<InstanceType<typeof UnsupervisedEvaluatePanel> | null>(null);
const { state: confirmState, requestConfirm, resolve: resolveConfirm } = useConfirmDialog();

const isDesktopHost = computed(() => isWebView2HostAvailable(webMessageBridge.mockMode));

let pickSeq = 0;
let pendingFolderParam: { paramName: string; target: FolderPickTarget } | null = null;
let offFilePicked: (() => void) | null = null;

onMounted(async () => {
  try {
    const list = await store.loadModels();
    if (list.length > 0 && !store.selectedModelId && !store.isTraining) {
      store.selectedModelId = list[0]!.id;
      mode.value = 'detail';
    }
  } catch (error) {
    if (isStaleSessionError(error)) return;
    pushToast(describeApiError(error, '加载全局无监督模型库失败'), 'error');
  }

  if (store.isTraining) {
    mode.value = 'wizard';
    void store.resumeActiveJobPolling(handleJobFinished);
  }

  offFilePicked = webMessageBridge.on(FILE_PICKED_EVENT, (event) => {
    const payload = unwrapBridgePayload(event);
    const paramName = String(payload.ParameterName ?? payload.parameterName ?? '').trim();
    if (!pendingFolderParam || (paramName && paramName !== pendingFolderParam.paramName)) return;
    const target = pendingFolderParam.target;
    pendingFolderParam = null;
    if (Boolean(payload.IsCancelled ?? payload.isCancelled)) return;
    const picked = extractPickedFilePaths(payload);
    if (picked.length > 0) {
      void handleScanFolderPath({ target, folderPath: picked[0]!, recursive: false });
    }
  });
});

onBeforeUnmount(() => {
  offFilePicked?.();
  offFilePicked = null;
  pendingFolderParam = null;
  store.stopPolling();
});

function handleSelectModel(id: string): void {
  store.selectedModelId = id;
  mode.value = 'detail';
}

function handleStartCreate(): void {
  mode.value = 'wizard';
}

function handlePickFolder(target: FolderPickTarget): void {
  if (!isDesktopHost.value || !authStore.canEditProject) return;
  const paramName = `unsupFolder-${target}-${++pickSeq}`;
  pendingFolderParam = { paramName, target };
  void webMessageBridge.sendMessage(PICK_FILE_COMMAND, {
    parameterName: paramName,
    pickFolder: true,
    multiselect: false,
  });
}

async function handleScanFolderPath(payload: {
  target: FolderPickTarget;
  folderPath: string;
  recursive: boolean;
}): Promise<void> {
  busyImporting.value = true;
  try {
    const scanned = await store.scanFolder(payload.folderPath, payload.recursive);
    if (scanned.length === 0) {
      pushToast('所选文件夹内未找到支持的图像文件（PNG/JPG/BMP/WEBP/TIFF）', 'warning');
      return;
    }
    const added =
      payload.target === 'ok' || payload.target === 'valNg'
        ? wizardRef.value?.appendSamples(payload.target, scanned) ?? 0
        : evalPanelRef.value?.appendEvalSamples(payload.target, scanned) ?? 0;
    pushToast(`已扫描并导入 ${added} 张样本图（目录共 ${scanned.length} 张）`, 'success');
  } catch (error) {
    if (isStaleSessionError(error)) return;
    pushToast(describeApiError(error, '扫描文件夹失败'), 'error');
  } finally {
    busyImporting.value = false;
  }
}

async function handleUploadFiles(payload: { target: FolderPickTarget; files: File[] }): Promise<void> {
  busyImporting.value = true;
  try {
    const uploaded = await store.uploadSamples(payload.files);
    const added =
      payload.target === 'ok' || payload.target === 'valNg'
        ? wizardRef.value?.appendSamples(payload.target, uploaded) ?? 0
        : evalPanelRef.value?.appendEvalSamples(payload.target, uploaded) ?? 0;
    pushToast(`已导入 ${added} 张样本图`, 'success');
  } catch (error) {
    if (isStaleSessionError(error)) return;
    pushToast(describeApiError(error, '导入样本图失败'), 'error');
  } finally {
    busyImporting.value = false;
  }
}

function handleJobFinished(finished: {
  status: string;
  model?: UnsupervisedModelRecord | null;
  errorMessage?: string | null;
}): void {
  if (finished.status === 'completed' && finished.model) {
    mode.value = 'detail';
    pushToast(`模型「${finished.model.name}」建库完成，已归档至全局模型库`, 'success');
  } else if (finished.status === 'failed') {
    pushToast(finished.errorMessage || '无监督模型建库失败', 'error');
  } else if (finished.status === 'cancelled') {
    pushToast('建库任务已取消', 'info');
  }
}

async function handleStartTrain(request: UnsupervisedTrainRequest): Promise<void> {
  try {
    await store.startTraining(request, handleJobFinished);
  } catch (error) {
    if (isStaleSessionError(error)) return;
    pushToast(describeApiError(error, '启动建库任务失败'), 'error');
  }
}

async function handleEvaluate(payload: {
  okImagePaths: string[];
  ngImagePaths: string[];
  threshold: number;
}): Promise<void> {
  const model = store.selectedModel;
  if (!model) return;
  try {
    const res = await store.evaluateModel(model.id, {
      ...payload,
      includePreviews: true,
      persistSummary: true,
    });
    pushToast(
      `抽测完成（共 ${res.samples.length} 张），推荐阈值 ${res.recommendation.recommendedThreshold.toFixed(3)}`,
      'success'
    );
  } catch (error) {
    if (isStaleSessionError(error)) return;
    pushToast(describeApiError(error, '验证抽测失败'), 'error');
  }
}

async function handleSaveThreshold(threshold: number): Promise<void> {
  const model = store.selectedModel;
  if (!model) return;
  try {
    await store.updateModel(model.id, { activeThreshold: threshold });
    pushToast(`已将模型「${model.name}」默认阈值更新为 ${threshold.toFixed(3)}`, 'success');
  } catch (error) {
    if (isStaleSessionError(error)) return;
    pushToast(describeApiError(error, '保存阈值失败'), 'error');
  }
}

async function handleDeleteModel(model: UnsupervisedModelRecord): Promise<void> {
  const confirmed = await requestConfirm({
    title: '删除无监督模型',
    message: `确定永久删除全局模型「${model.name}」及其本地资产文件吗？已绑定该路径的工程在重新打包前将无法加载。`,
    tone: 'danger',
    confirmLabel: '确认删除',
  });
  if (!confirmed) return;
  try {
    await store.deleteModel(model.id);
    if (!store.selectedModel) mode.value = 'wizard';
    pushToast(`已删除模型「${model.name}」`, 'info');
  } catch (error) {
    if (isStaleSessionError(error)) return;
    pushToast(describeApiError(error, '删除模型失败'), 'error');
  }
}

async function handleApplyToCanvas(applyMode: 'update_or_append' | 'append_new'): Promise<void> {
  const model = store.selectedModel;
  if (!model) return;
  try {
    const { projectId, result } = await store.applyModelToCanvas(model, { mode: applyMode });
    const verb =
      result.action === 'updated_existing'
        ? '已更新画布中现有推理节点'
        : result.action === 'created_chain'
          ? '已自动生成标准检测流程'
          : '已追加推理节点并连接图像输入';
    pushToast(`${verb}，正在跳转画布工作台`, 'success');
    void router.push({ name: 'workspace', params: { id: projectId } });
  } catch (error) {
    if (isStaleSessionError(error)) return;
    pushToast(describeApiError(error, '应用模型到画布失败'), 'error');
  }
}
</script>

<template>
  <div class="flex h-full min-h-0 w-full overflow-hidden bg-bg" data-testid="unsupervised-models-view">
    <UnsupervisedModelList
      :models="store.models"
      :selected-model-id="mode === 'detail' ? store.selectedModelId : null"
      :loading="store.loading"
      :can-edit="authStore.canEditProject"
      @select="handleSelectModel"
      @create="handleStartCreate"
      @refresh="void store.loadModels()"
      @delete="handleDeleteModel"
    />

    <main class="min-w-0 flex-1 overflow-y-auto">
      <UnsupervisedEvaluatePanel
        v-if="mode === 'detail' && store.selectedModel"
        ref="evalPanelRef"
        :model="store.selectedModel"
        :evaluation="store.lastEvaluation"
        :evaluating="store.evaluating"
        :applying="store.applyingModelId === store.selectedModel.id"
        :can-edit="authStore.canEditProject"
        :is-desktop-host="isDesktopHost"
        :current-project-name="workspaceStore.currentProject?.name ?? null"
        @pick-eval-folder="handlePickFolder"
        @upload-eval-files="handleUploadFiles"
        @evaluate="handleEvaluate"
        @save-threshold="handleSaveThreshold"
        @apply-to-canvas="handleApplyToCanvas"
      />
      <UnsupervisedTrainWizard
        v-else
        ref="wizardRef"
        :can-edit="authStore.canEditProject"
        :is-training="store.isTraining"
        :active-job="store.activeJob"
        :busy-importing="busyImporting"
        :is-desktop-host="isDesktopHost"
        @pick-folder="handlePickFolder"
        @scan-folder-path="handleScanFolderPath"
        @upload-files="handleUploadFiles"
        @start-train="handleStartTrain"
        @cancel-train="void store.cancelActiveJob()"
      />
    </main>

    <UiConfirmDialog
      :open="confirmState.open"
      :title="confirmState.title"
      :message="confirmState.message"
      :detail="confirmState.detail"
      :tone="confirmState.tone"
      :confirm-label="confirmState.confirmLabel"
      @confirm="resolveConfirm(true)"
      @cancel="resolveConfirm(false)"
    />
  </div>
</template>
