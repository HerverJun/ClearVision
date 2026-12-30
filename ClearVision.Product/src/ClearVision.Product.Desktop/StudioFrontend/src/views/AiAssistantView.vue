<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { AlertTriangle, RefreshCw, Settings } from 'lucide-vue-next';
import webMessageBridge from '@/engine/core/messaging/webMessageBridge.js';
import AgentAttachmentBar from '@/components/ai/AgentAttachmentBar.vue';
import AgentComposer from '@/components/ai/AgentComposer.vue';
import AgentLightbox from '@/components/ai/AgentLightbox.vue';
import AgentMessageCard from '@/components/ai/AgentMessageCard.vue';
import AgentTopbarActions from '@/components/ai/AgentTopbarActions.vue';
import AgentWelcomeHero from '@/components/ai/AgentWelcomeHero.vue';
import UiButton from '@/components/ui/UiButton.vue';
import UiConfirmDialog from '@/components/ui/UiConfirmDialog.vue';
import UiDialog from '@/components/ui/UiDialog.vue';
import {
  analyzeFlowHardwareDiff, buildApplyHardwareGuardPrompt,
  useAgentCameraCaptureBridge, useFlowApplyHardwareGuard,
} from '@/lib/agentV2ApplyGuard';
import { QUICK_PROMPTS, getTurnBoundImageIds, resolveUnavailabilityBanner } from '@/lib/agentV2Format';
import { describeApiError, isPersistenceConflictError } from '@/lib/apiClient';
import {
  FILE_PICKED_EVENT, IMAGE_FILE_FILTER, PICK_FILE_COMMAND,
  extractPickedFilePaths, isWebView2HostAvailable, unwrapBridgePayload,
} from '@/lib/filePicker';
import { pushToast } from '@/lib/toast';
import { useConfirmDialog } from '@/lib/useConfirmDialog';
import { useAiAgentStore } from '@/stores/aiAgent';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import type { AgentV2LightboxImage } from '@/types/agentV2';

const router = useRouter();
const authStore = useAuthStore();
const workspaceStore = useWorkspaceStore();
const aiStore = useAiAgentStore();

const inputText = ref('');
const composerRef = ref<InstanceType<typeof AgentComposer> | null>(null);
const messagesContainerRef = ref<HTMLElement | null>(null);
const dragActive = ref(false);
const pendingAttachmentOps = ref(0);
const attachmentBusy = computed(() => pendingAttachmentOps.value > 0);
const lightboxOpen = ref(false);
const lightboxImage = ref<AgentV2LightboxImage | null>(null);
const { state: confirmState, requestConfirm, resolve: resolveConfirm } = useConfirmDialog();
const { state: applyGuard, requestChoice: requestApplyGuard, resolve: resolveApplyGuard } = useFlowApplyHardwareGuard();

let pickCounter = 0;
let pendingPickParamName: string | null = null;
let offFilePicked: (() => void) | null = null;

const isWelcomeStage = computed(() => aiStore.turns.length === 0);
const projectBadgeText = computed(() => {
  const project = workspaceStore.currentProject;
  if (!project) return '未打开工程（应用时自动创建）';
  return workspaceStore.persistenceRevision !== null ? `${project.name} · rev #${workspaceStore.persistenceRevision}` : project.name;
});
const isForbidden = computed(() => aiStore.availabilityState === 'forbidden');
const unavailabilityBanner = computed(() => resolveUnavailabilityBanner(aiStore.availabilityState, aiStore.modelsError));
const canSend = computed(
  () => !isForbidden.value && Boolean(inputText.value.trim()) && !aiStore.streaming && !attachmentBusy.value && Boolean(aiStore.selectedModelId)
);
const attachmentControlDisabled = computed(() => isForbidden.value || aiStore.streaming || attachmentBusy.value);
const { showCameraCapture, refreshCameraBindings } = useAgentCameraCaptureBridge({
  isDisabled: attachmentControlDisabled,
  runUpload: (task, fallback) => runAttachmentBatch([task], fallback),
  uploadFile: (file) => aiStore.uploadAttachmentFile(file),
});
const composerBindings = computed(() => ({
  isForbidden: isForbidden.value,
  streaming: aiStore.streaming,
  attachmentBusy: attachmentBusy.value,
  canSend: canSend.value,
  models: aiStore.models,
  modelsLoading: aiStore.modelsLoading,
  modelsLoaded: aiStore.modelsLoaded,
  supportedModelsCount: aiStore.supportedModels.length,
  attachments: aiStore.attachments,
  activeAttachment: aiStore.activeAttachment,
  quickPrompts: QUICK_PROMPTS,
  onSend: handleSend,
  onCancel: () => { void aiStore.cancelStream(); },
  onPickImage: handlePickImageClick,
  onFileChange: handleFileInputChange,
  onPaste: handlePaste,
  onSelectAttachment: (imageId: string) => { aiStore.activeAttachmentId = imageId; },
  onRemoveAttachment: handleRemoveAttachment,
  onPreviewAttachment: openLightbox,
  onSelectPrompt: handleSelectPrompt,
}));

const latestAssistantTurnId = computed(() => {
  for (let i = aiStore.turns.length - 1; i >= 0; i -= 1) {
    const item = aiStore.turns[i];
    if (item?.role === 'assistant') return item.id;
  }
  return null;
});

const isSupportedImageFile = (file: File): boolean =>
  file.type.startsWith('image/') || /\.(png|jpe?g|bmp|webp|tiff?)$/i.test(file.name);

function scrollToBottom(force = false): void {
  void nextTick(() => {
    const el = messagesContainerRef.value;
    if (!el || (!force && el.scrollHeight - el.scrollTop - el.clientHeight > 160)) return;
    if (typeof el.scrollTo === 'function') el.scrollTo({ top: el.scrollHeight, behavior: force ? 'auto' : 'smooth' });
    else el.scrollTop = el.scrollHeight;
  });
}

watch(() => aiStore.turns.length, () => scrollToBottom(true));
watch(
  () => {
    const last = aiStore.turns.at(-1);
    const tlLen = last?.timeline?.length ?? 0;
    const lastTl = last?.timeline?.[tlLen - 1];
    const lastTlLen = lastTl && 'text' in lastTl ? lastTl.text.length : 0;
    return last ? `${last.id}:${last.text.length}:${tlLen}:${lastTlLen}:${last.runs.length}:${last.images.length}:${last.status}` : '';
  },
  () => scrollToBottom(false)
);

onMounted(() => {
  void aiStore.loadModels();
  refreshCameraBindings();
  offFilePicked = webMessageBridge.on(FILE_PICKED_EVENT, (event) => {
    const payload = unwrapBridgePayload(event);
    const paramName = String(payload.ParameterName ?? payload.parameterName ?? '').trim();
    if (!pendingPickParamName || (paramName && paramName !== pendingPickParamName)) return;
    pendingPickParamName = null;
    if (Boolean(payload.IsCancelled ?? payload.isCancelled)) return;
    const filePaths = extractPickedFilePaths(payload);
    if (filePaths.length > 0 && !aiStore.streaming && !attachmentBusy.value) {
      void runAttachmentBatch(
        filePaths.map((filePath) => () => aiStore.attachFilePath(filePath)),
        '加载本地样本图失败'
      );
    }
  });
});

onBeforeUnmount(() => { offFilePicked?.(); offFilePicked = null; pendingPickParamName = null; });

const gotoAiSettings = () => { void router.push({ path: '/settings', query: { tab: 'ai' } }); };
const gotoCanvas = (projectId: string | null) => {
  const targetId = projectId || workspaceStore.currentProject?.id;
  void router.push(targetId ? { name: 'workspace', params: { id: targetId } } : { name: 'projects' });
};
const openLightbox = (image: AgentV2LightboxImage) => { lightboxImage.value = image; lightboxOpen.value = true; };

async function runAttachmentBatch(
  tasks: Array<() => Promise<{ fileName: string; width: number; height: number }>>,
  errorFallback: string
): Promise<void> {
  if (tasks.length === 0) return;
  pendingAttachmentOps.value += 1;
  const succeeded: Array<{ fileName: string; width: number; height: number }> = [];
  let firstError: unknown = null;
  try {
    for (const task of tasks) {
      try {
        succeeded.push(await task());
      } catch (error) {
        if (!firstError) firstError = error;
      }
    }
    if (succeeded.length === 1) {
      const att = succeeded[0]!;
      pushToast(`已添加样本图：${att.fileName} (${att.width}×${att.height})`, 'success');
    } else if (succeeded.length > 1) {
      pushToast(`已添加 ${succeeded.length} 张样本图：${succeeded.map((a) => a.fileName).join('、')}`, 'success');
    }
    if (firstError) {
      pushToast(describeApiError(firstError, errorFallback), 'error');
    }
  } finally {
    pendingAttachmentOps.value = Math.max(0, pendingAttachmentOps.value - 1);
  }
}

function handlePickImageClick(): void {
  if (attachmentControlDisabled.value) return;
  if (isWebView2HostAvailable(webMessageBridge.mockMode) && authStore.canEditProject) {
    pendingPickParamName = `aiV2SampleImage-${++pickCounter}`;
    void webMessageBridge.sendMessage(PICK_FILE_COMMAND, { parameterName: pendingPickParamName, filter: IMAGE_FILE_FILTER, multiselect: true });
    return;
  }
  composerRef.value?.openFileInput();
}

function handleSelectPrompt(text: string): void {
  if (isForbidden.value || aiStore.streaming) return;
  inputText.value = text;
  void nextTick(() => composerRef.value?.focus());
}

function uploadSelectedImageFiles(files: File[], invalidNotice: string, errorFallback: string): void {
  if (files.length === 0) return;
  const validFiles = files.filter(isSupportedImageFile);
  if (validFiles.length === 0) { pushToast(invalidNotice, 'warning'); return; }
  if (validFiles.length < files.length) pushToast(`已忽略 ${files.length - validFiles.length} 个不支持的非图片文件`, 'warning');
  void runAttachmentBatch(validFiles.map((file) => () => aiStore.uploadAttachmentFile(file)), errorFallback);
}

function handleFileInputChange(event: Event): void {
  if (attachmentControlDisabled.value) return;
  uploadSelectedImageFiles(Array.from((event.target as HTMLInputElement | null)?.files ?? []), '仅支持 PNG/JPG/BMP/WEBP 图片文件作为样本图', '上传样本图失败');
}

async function handlePaste(event: ClipboardEvent): Promise<void> {
  if (attachmentControlDisabled.value) return;
  const imageFiles = Array.from(event.clipboardData?.items ?? [])
    .filter((item) => item.type.startsWith('image/'))
    .map((item) => item.getAsFile())
    .filter((file): file is File => Boolean(file));
  if (imageFiles.length === 0) return;
  event.preventDefault();
  await runAttachmentBatch(imageFiles.map((file) => () => aiStore.uploadAttachmentFile(file)), '粘贴样本图失败');
}

function handleDrop(event: DragEvent): void {
  dragActive.value = false;
  if (attachmentControlDisabled.value) return;
  uploadSelectedImageFiles(Array.from(event.dataTransfer?.files ?? []), '仅支持拖入 PNG/JPG/BMP/WEBP 图片文件作为样本图', '上传样本图失败');
}

async function handleRemoveAttachment(imageId: string): Promise<void> {
  if (aiStore.streaming || attachmentBusy.value) return;
  pendingAttachmentOps.value += 1;
  try {
    await aiStore.removeAttachment(imageId);
  } catch (error) {
    pushToast(describeApiError(error, '移除样本图失败'), 'error');
  } finally {
    pendingAttachmentOps.value = Math.max(0, pendingAttachmentOps.value - 1);
  }
}

async function handleRetryTurn(turnId: string): Promise<void> {
  if (aiStore.streaming || attachmentBusy.value) return;
  const turn = aiStore.turns.find((item) => item.id === turnId && item.role === 'assistant');
  const needsRebind = getTurnBoundImageIds(turn).some((id) => !aiStore.attachments.some((a) => a.imageId === id));
  if (needsRebind && aiStore.activeAttachment) {
    const sampleDesc = aiStore.attachments.length > 1
      ? `当前已加载的 ${aiStore.attachments.length} 张样本图`
      : `当前选中的样本图「${aiStore.activeAttachment.fileName}」`;
    const confirmed = await requestConfirm({
      title: '切换样本图并重试',
      message: `原样本图已失效或被移除，是否改用${sampleDesc}重试本轮？`,
      tone: 'default',
      confirmLabel: '确认重试',
    });
    if (!confirmed) return;
    await aiStore.retryTurn(turnId, { useActiveAttachment: true });
    return;
  }
  await aiStore.retryTurn(turnId);
}

async function handleContinueTurn(turnId: string): Promise<void> {
  if (aiStore.streaming || attachmentBusy.value) return;
  await aiStore.continueTurn(turnId);
  scrollToBottom(true);
}

async function handleSend(): Promise<void> {
  if (!canSend.value) return;
  const text = inputText.value.trim();
  inputText.value = '';
  await aiStore.sendMessage(text);
  scrollToBottom();
}

async function handleNewSession(): Promise<void> {
  if (attachmentBusy.value) return;
  await aiStore.startNewSession();
  pushToast('已新建视觉助手会话', 'info');
}

async function handleRefreshModels(): Promise<void> {
  await aiStore.loadModels();
  if (aiStore.modelInvalidatedNotice) pushToast(aiStore.modelInvalidatedNotice, 'warning');
  else if (!aiStore.modelsError) pushToast(`已刷新模型列表（可用 ${aiStore.supportedModels.length} 个）`, 'success');
}

async function confirmOverwriteUnsavedWorkspace(actionLabel: string): Promise<boolean> {
  const project = workspaceStore.currentProject;
  if (!project) return true;
  const hasLocalDraft = workspaceStore.pendingLocalDraft?.projectId === project.id;
  if (!workspaceStore.dirty && !hasLocalDraft) return true;
  return requestConfirm({
    title: '覆盖未保存修改',
    message: `工程「${project.name}」当前存在未保存修改或本机草稿，${actionLabel}将覆盖服务端流程并丢弃未保存内容，是否继续？`,
    tone: 'warning',
    confirmLabel: '继续覆盖',
  });
}

async function handleApplyFlow(turnId: string): Promise<void> {
  const turn = aiStore.turns.find((item) => item.id === turnId);
  const currentProject = workspaceStore.currentProject;
  let preserveCamera = false;
  if (currentProject && turn?.flow) {
    const isCrossProject = Boolean(turn.sourceProjectId && turn.sourceProjectId !== currentProject.id);
    const diff = analyzeFlowHardwareDiff(currentProject.flow, turn.flow);
    const guardPrompt = buildApplyHardwareGuardPrompt({ projectName: currentProject.name, isCrossProject, diff });
    if (guardPrompt) {
      if (guardPrompt.canPreserveCamera) {
        const choice = await requestApplyGuard(guardPrompt);
        if (choice === 'cancel') return;
        preserveCamera = choice === 'preserve-camera';
      } else {
        const confirmed = await requestConfirm({ ...guardPrompt, tone: 'warning' });
        if (!confirmed) return;
      }
    }
  }
  if (!(await confirmOverwriteUnsavedWorkspace('应用 AI 流程'))) return;
  try {
    const rec = await aiStore.applyTurnFlow(
      turnId,
      preserveCamera && currentProject ? { preserveCameraFromFlow: currentProject.flow } : {}
    );
    const revText = rec.appliedRevision !== null ? `（rev #${rec.appliedRevision}）` : '';
    const cameraHint = preserveCamera ? '，已保留原相机绑定' : '';
    const sampleHint = rec.boundSamplePath ? '，已自动绑定参考样本图' : '';
    pushToast(`流程已应用到工程${revText}${cameraHint}${sampleHint}，支持一次撤销`, 'success');
  } catch (error) {
    const msg = describeApiError(error, '应用流程失败');
    const cleanMsg = msg.replace(/[。！!，,]+$/, '');
    pushToast(isPersistenceConflictError(error) ? `${cleanMsg}，草稿已保留` : msg, isPersistenceConflictError(error) ? 'warning' : 'error');
  }
}

async function handleUndoFlow(turnId: string): Promise<void> {
  if (!(await confirmOverwriteUnsavedWorkspace('撤销本次 AI 流程应用'))) return;
  try {
    const undone = await aiStore.undoAppliedTurn(turnId);
    pushToast(undone ? '已撤销本次 AI 流程应用，恢复至先前版本' : '工程已有后续保存或切换，无法撤销本次应用', undone ? 'info' : 'warning');
  } catch (error) {
    pushToast(describeApiError(error, '撤销应用失败'), 'error');
  }
}
</script>

<template>
  <div
    class="relative flex h-full flex-col overflow-hidden"
    :class="isWelcomeStage ? 'cv-ai-hero-stage' : 'bg-bg'"
    data-testid="ai-assistant-view"
    @dragover.prevent="!isForbidden && (dragActive = true)"
    @dragleave.self="dragActive = false"
    @drop.prevent="handleDrop"
  >
    <!-- Ambient Welcome Stage Aura + Subtle Optical Dot Grid -->
    <div
      v-if="isWelcomeStage"
      aria-hidden="true"
      class="pointer-events-none absolute inset-0 overflow-hidden"
    >
      <div class="cv-ai-hero-aura absolute -inset-12" />
      <div class="cv-ai-hero-grid absolute inset-0" />
    </div>

    <!-- Unified macOS Topbar Actions Teleport / Classic Header Fallback -->
    <AgentTopbarActions
      :has-project="Boolean(workspaceStore.currentProject)"
      :project-badge-text="projectBadgeText"
      :is-welcome-stage="isWelcomeStage"
      :models-loading="aiStore.modelsLoading"
      :new-session-disabled="isForbidden || attachmentBusy"
      @refresh-models="handleRefreshModels"
      @new-session="handleNewSession"
    />

    <!-- Welcome Stage or Messages Timeline -->
    <section
      ref="messagesContainerRef"
      aria-label="视觉助手对话记录"
      class="relative z-10 flex-1 overflow-y-auto px-5"
      :class="isWelcomeStage ? 'flex flex-col py-6' : 'py-5'"
    >
      <Transition name="cv-ai-stage" mode="out-in">
        <div v-if="isWelcomeStage" key="welcome" class="my-auto w-full">
          <AgentWelcomeHero
            :prompts="QUICK_PROMPTS"
            :disabled="isForbidden"
            :has-active-project="Boolean(workspaceStore.currentProject)"
            @select-prompt="handleSelectPrompt"
          >
            <template #composer>
              <div class="mx-auto w-full max-w-[740px] space-y-2.5">
                <!-- Scoped Model Status Strip (docked cleanly above Composer, zero full-bleed banner) -->
                <div
                  v-if="unavailabilityBanner"
                  class="cv-mac-glass-pill flex flex-wrap items-center justify-between gap-2 rounded-[14px] px-3.5 py-2 text-xs text-warn-soft-fg"
                  role="alert"
                  data-testid="ai-models-unavailable-banner"
                >
                  <div class="flex min-w-0 items-center gap-2">
                    <AlertTriangle class="size-3.5 shrink-0 text-warn" />
                    <span class="font-medium text-fg">{{ unavailabilityBanner.title }}</span>
                    <span class="hidden sm:inline truncate text-fg-muted">· {{ unavailabilityBanner.detail }}</span>
                  </div>
                  <div v-if="unavailabilityBanner.showRetryAction || unavailabilityBanner.showSettingsAction" class="flex shrink-0 items-center gap-1.5">
                    <UiButton v-if="unavailabilityBanner.showRetryAction" variant="ghost" size="xs" class="h-6.5 rounded-full px-2.5" :disabled="aiStore.modelsLoading" @click="handleRefreshModels">
                      <RefreshCw class="size-3" />
                      <span>重试</span>
                    </UiButton>
                    <UiButton v-if="unavailabilityBanner.showSettingsAction" variant="secondary" size="xs" class="h-6.5 rounded-full px-2.5" data-testid="btn-goto-ai-settings" @click="gotoAiSettings">
                      <Settings class="size-3" />
                      <span>AI 模型设置</span>
                    </UiButton>
                  </div>
                </div>
                <div
                  v-else-if="aiStore.modelInvalidatedNotice"
                  class="cv-mac-glass-pill flex flex-wrap items-center justify-between gap-2 rounded-[14px] px-3.5 py-2 text-xs text-warn-soft-fg"
                  role="alert"
                  data-testid="ai-model-invalidated-banner"
                >
                  <div class="flex min-w-0 items-center gap-2">
                    <AlertTriangle class="size-3.5 shrink-0 text-warn" />
                    <span class="truncate text-fg">{{ aiStore.modelInvalidatedNotice }}</span>
                  </div>
                  <UiButton variant="secondary" size="xs" class="h-6.5 rounded-full px-2.5" data-testid="btn-goto-ai-settings-invalidated" @click="gotoAiSettings">
                    <Settings class="size-3" />
                    <span>管理模型</span>
                  </UiButton>
                </div>

                <AgentAttachmentBar
                  v-if="!aiStore.activeAttachment && showCameraCapture"
                  :attachments="aiStore.attachments"
                  :active-attachment="null"
                  :disabled="attachmentControlDisabled"
                />
                <AgentComposer
                  ref="composerRef"
                  v-model="inputText"
                  v-model:selected-model-id="aiStore.selectedModelId"
                  mode="hero"
                  v-bind="composerBindings"
                />
              </div>
            </template>
          </AgentWelcomeHero>
        </div>

        <div v-else key="timeline" class="mx-auto max-w-[840px] space-y-6 pb-4">
          <AgentMessageCard
            v-for="turn in aiStore.turns"
            :key="turn.id"
            :turn="turn"
            :is-latest-assistant="turn.id === latestAssistantTurnId"
            :can-edit-project="authStore.canEditProject"
            :can-undo="aiStore.canUndoTurn(turn.id)"
            :applying="aiStore.applyingTurnId === turn.id"
            :undoing="aiStore.undoingTurnId === turn.id"
            :streaming="aiStore.streaming"
            :attachment-busy="attachmentBusy"
            :selected-model-id="aiStore.selectedModelId"
            :has-active-project="Boolean(workspaceStore.currentProject)"
            :current-project-id="workspaceStore.currentProject?.id ?? null"
            @retry="handleRetryTurn"
            @continue="handleContinueTurn"
            @apply="handleApplyFlow"
            @undo="handleUndoFlow"
            @goto-canvas="gotoCanvas"
            @open-lightbox="openLightbox"
          />
        </div>
      </Transition>
    </section>

    <!-- Floating Liquid Glass Composer Footer (shown after first message) -->
    <footer
      v-if="!isWelcomeStage"
      class="relative z-10 shrink-0 bg-gradient-to-t from-bg via-bg/92 to-transparent px-5 pt-2 pb-4"
    >
      <div class="mx-auto w-full max-w-[840px] space-y-2">
        <div
          v-if="unavailabilityBanner"
          class="cv-mac-glass-pill flex flex-wrap items-center justify-between gap-2 rounded-[14px] px-3.5 py-2 text-xs text-warn-soft-fg"
          role="alert"
          data-testid="ai-models-unavailable-banner"
        >
          <div class="flex min-w-0 items-center gap-2">
            <AlertTriangle class="size-3.5 shrink-0 text-warn" />
            <span class="font-medium text-fg">{{ unavailabilityBanner.title }}</span>
            <span class="hidden sm:inline truncate text-fg-muted">· {{ unavailabilityBanner.detail }}</span>
          </div>
          <div v-if="unavailabilityBanner.showRetryAction || unavailabilityBanner.showSettingsAction" class="flex shrink-0 items-center gap-1.5">
            <UiButton v-if="unavailabilityBanner.showRetryAction" variant="ghost" size="xs" class="h-6.5 rounded-full px-2.5" :disabled="aiStore.modelsLoading" @click="handleRefreshModels">
              <RefreshCw class="size-3" />
              <span>重试</span>
            </UiButton>
            <UiButton v-if="unavailabilityBanner.showSettingsAction" variant="secondary" size="xs" class="h-6.5 rounded-full px-2.5" data-testid="btn-goto-ai-settings" @click="gotoAiSettings">
              <Settings class="size-3" />
              <span>AI 模型设置</span>
            </UiButton>
          </div>
        </div>
        <div
          v-else-if="aiStore.modelInvalidatedNotice"
          class="cv-mac-glass-pill flex flex-wrap items-center justify-between gap-2 rounded-[14px] px-3.5 py-2 text-xs text-warn-soft-fg"
          role="alert"
          data-testid="ai-model-invalidated-banner"
        >
          <div class="flex min-w-0 items-center gap-2">
            <AlertTriangle class="size-3.5 shrink-0 text-warn" />
            <span class="truncate text-fg">{{ aiStore.modelInvalidatedNotice }}</span>
          </div>
          <UiButton variant="secondary" size="xs" class="h-6.5 rounded-full px-2.5" data-testid="btn-goto-ai-settings-invalidated" @click="gotoAiSettings">
            <Settings class="size-3" />
            <span>管理模型</span>
          </UiButton>
        </div>

        <AgentAttachmentBar
          v-if="!aiStore.activeAttachment && showCameraCapture"
          :attachments="aiStore.attachments"
          :active-attachment="null"
          :disabled="attachmentControlDisabled"
        />
        <AgentComposer
          ref="composerRef"
          v-model="inputText"
          v-model:selected-model-id="aiStore.selectedModelId"
          mode="docked"
          v-bind="composerBindings"
        />
      </div>
    </footer>

    <div v-if="dragActive" class="cv-modal-backdrop pointer-events-none fixed inset-0 z-[var(--cv-z-overlay)] grid place-items-center">
      <div class="rounded-2xl border-2 border-dashed border-action bg-surface px-6 py-4 text-sm font-medium text-fg cv-shadow-float">
        松开鼠标即可作为样本图加入当前 AI 会话
      </div>
    </div>

    <AgentLightbox v-model:open="lightboxOpen" :image="lightboxImage" />
    <UiConfirmDialog
      :open="confirmState.open"
      :title="confirmState.title"
      :message="confirmState.message"
      :detail="confirmState.detail"
      :tone="confirmState.tone"
      :confirm-label="confirmState.confirmLabel"
      test-id="ai-confirm-dialog"
      confirm-test-id="btn-ai-confirm-proceed"
      cancel-test-id="btn-ai-confirm-cancel"
      @confirm="resolveConfirm(true)"
      @cancel="resolveConfirm(false)"
    />
    <UiDialog
      :open="applyGuard.open"
      :title="applyGuard.title"
      size="sm"
      test-id="ai-hardware-guard-dialog"
      @update:open="(open) => { if (!open) resolveApplyGuard('cancel'); }"
    >
      <div class="flex items-start gap-3">
        <div class="mt-0.5 grid size-10 shrink-0 place-items-center rounded-[12px] bg-warn-soft text-warn" aria-hidden="true">
          <AlertTriangle class="size-5" />
        </div>
        <div class="min-w-0 flex-1 space-y-2">
          <p class="whitespace-pre-line text-[13px] leading-relaxed text-fg">{{ applyGuard.message }}</p>
          <p v-if="applyGuard.detail" class="whitespace-pre-line rounded-xl border border-[var(--cv-hairline)] bg-toolbar/70 px-3 py-2 text-xs leading-relaxed text-fg-muted">
            {{ applyGuard.detail }}
          </p>
        </div>
      </div>
      <template #footer>
        <UiButton variant="ghost" size="sm" class="rounded-full px-3.5" data-testid="btn-apply-guard-cancel" @click="resolveApplyGuard('cancel')">取消</UiButton>
        <UiButton variant="secondary" size="sm" class="rounded-full px-3.5" data-testid="btn-apply-guard-overwrite" @click="resolveApplyGuard('overwrite')">按草稿覆盖应用</UiButton>
        <UiButton variant="primary" size="sm" class="rounded-full px-4" data-testid="btn-apply-guard-preserve-camera" @click="resolveApplyGuard('preserve-camera')">保留原相机绑定并应用</UiButton>
      </template>
    </UiDialog>
  </div>
</template>
