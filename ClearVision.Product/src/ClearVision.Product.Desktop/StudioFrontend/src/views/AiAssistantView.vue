<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import {
  AlertTriangle, Bot, FolderGit2, ImagePlus, Loader2,
  Plus, RefreshCw, Send, Settings, Square, Trash2, Upload,
} from 'lucide-vue-next';
import webMessageBridge from '@/engine/core/messaging/webMessageBridge.js';
import AgentLightbox from '@/components/ai/AgentLightbox.vue';
import AgentMessageCard from '@/components/ai/AgentMessageCard.vue';
import UiButton from '@/components/ui/UiButton.vue';
import UiConfirmDialog from '@/components/ui/UiConfirmDialog.vue';
import { QUICK_PROMPTS, flowHasCameraSource } from '@/lib/agentV2Format';
import { describeApiError, isPersistenceConflictError } from '@/lib/apiClient';
import {
  FILE_PICKED_EVENT, IMAGE_FILE_FILTER, PICK_FILE_COMMAND,
  isWebView2HostAvailable, unwrapBridgePayload,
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
const fileInputRef = ref<HTMLInputElement | null>(null);
const messagesContainerRef = ref<HTMLElement | null>(null);
const dragActive = ref(false);
const pendingAttachmentOps = ref(0);
const attachmentBusy = computed(() => pendingAttachmentOps.value > 0);
const lightboxOpen = ref(false);
const lightboxImage = ref<AgentV2LightboxImage | null>(null);
const { state: confirmState, requestConfirm, resolve: resolveConfirm } = useConfirmDialog();

let pickCounter = 0;
let pendingPickParamName: string | null = null;
let offFilePicked: (() => void) | null = null;

const projectBadgeText = computed(() => {
  const project = workspaceStore.currentProject;
  if (!project) return '未打开工程（应用时自动创建）';
  const rev = workspaceStore.persistenceRevision;
  return rev !== null ? `当前工程：${project.name} · Rev ${rev}` : `当前工程：${project.name}`;
});

const isForbidden = computed(() => aiStore.availabilityState === 'forbidden');

const unavailabilityBanner = computed<{ title: string; detail: string; showSettingsAction?: boolean; showRetryAction?: boolean } | null>(() => {
  if (isForbidden.value) {
    return {
      title: '当前账号无权使用 AI 视觉助手',
      detail: '当前角色仅支持只读查看，无权创建 AI 会话或上传样本图，如需使用请联系管理员。',
      showSettingsAction: false,
      showRetryAction: false,
    };
  }
  if (aiStore.availabilityState === 'offline') {
    return {
      title: '无法连接 AI 模型服务',
      detail: aiStore.modelsError || '加载模型列表失败，请确认本地服务在线或前往 AI 模型设置检查配置。',
      showSettingsAction: true,
      showRetryAction: true,
    };
  }
  if (aiStore.availabilityState === 'no-models') {
    return {
      title: '尚未配置可用 AI 模型',
      detail: '请先前往「设置 → AI 模型」添加并启用支持 OpenAI 兼容协议的视觉模型。',
      showSettingsAction: true,
    };
  }
  if (aiStore.availabilityState === 'no-v2-models') {
    return {
      title: '当前没有兼容 Agent V2 的模型',
      detail: 'Agent V2 需要 OpenAI 兼容协议模型（Responses 或 Chat Completions），请前往 AI 模型设置启用兼容模型。',
      showSettingsAction: true,
    };
  }
  return null;
});

const canSend = computed(
  () => !isForbidden.value && Boolean(inputText.value.trim()) && !aiStore.streaming && !attachmentBusy.value && Boolean(aiStore.selectedModelId)
);

const isSupportedImageFile = (file: File): boolean =>
  file.type.startsWith('image/') || /\.(png|jpe?g|bmp|webp|tiff?)$/i.test(file.name);

function scrollToBottom(force = false): void {
  void nextTick(() => {
    const el = messagesContainerRef.value;
    if (!el) return;
    const distanceToBottom = el.scrollHeight - el.scrollTop - el.clientHeight;
    if (force || distanceToBottom <= 160) {
      if (typeof el.scrollTo === 'function') {
        el.scrollTo({ top: el.scrollHeight, behavior: force ? 'auto' : 'smooth' });
      } else {
        el.scrollTop = el.scrollHeight;
      }
    }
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
  offFilePicked = webMessageBridge.on(FILE_PICKED_EVENT, (event) => {
    const payload = unwrapBridgePayload(event);
    const paramName = String(payload.ParameterName ?? payload.parameterName ?? '').trim();
    if (!pendingPickParamName || (paramName && paramName !== pendingPickParamName)) return;
    pendingPickParamName = null;
    if (Boolean(payload.IsCancelled ?? payload.isCancelled)) return;
    const filePath = String(payload.FilePath ?? payload.filePath ?? '').trim();
    if (filePath && !aiStore.streaming && !attachmentBusy.value) void runAttachmentTask(() => aiStore.attachFilePath(filePath), '加载本地样本图失败');
  });
});

onBeforeUnmount(() => {
  offFilePicked?.();
  offFilePicked = null;
  pendingPickParamName = null;
});

function gotoAiSettings(): void {
  void router.push({ path: '/settings', query: { tab: 'ai' } });
}

function gotoCanvas(projectId: string | null): void {
  const targetId = projectId || workspaceStore.currentProject?.id;
  void router.push(targetId ? { name: 'workspace', params: { id: targetId } } : { name: 'projects' });
}

function openLightbox(image: AgentV2LightboxImage): void {
  lightboxImage.value = image;
  lightboxOpen.value = true;
}

async function runAttachmentTask(
  task: () => Promise<{ fileName: string; width: number; height: number }>,
  errorFallback: string
): Promise<void> {
  pendingAttachmentOps.value += 1;
  try {
    const att = await task();
    pushToast(`已添加样本图：${att.fileName} (${att.width}×${att.height})`, 'success');
  } catch (error) {
    pushToast(describeApiError(error, errorFallback), 'error');
  } finally {
    pendingAttachmentOps.value = Math.max(0, pendingAttachmentOps.value - 1);
  }
}

function handlePickImageClick(): void {
  if (isForbidden.value || aiStore.streaming || attachmentBusy.value) return;
  if (isWebView2HostAvailable(webMessageBridge.mockMode) && authStore.canEditProject) {
    pendingPickParamName = `aiV2SampleImage-${++pickCounter}`;
    void webMessageBridge.sendMessage(PICK_FILE_COMMAND, {
      parameterName: pendingPickParamName,
      filter: IMAGE_FILE_FILTER,
    });
    return;
  }
  if (fileInputRef.value) {
    fileInputRef.value.value = '';
    fileInputRef.value.click();
  }
}

function handleFileInputChange(event: Event): void {
  if (isForbidden.value || aiStore.streaming || attachmentBusy.value) return;
  const file = (event.target as HTMLInputElement | null)?.files?.[0];
  if (!file) return;
  if (!isSupportedImageFile(file)) {
    pushToast('仅支持 PNG/JPG/BMP/WEBP 图片文件作为样本图', 'warning');
    return;
  }
  void runAttachmentTask(() => aiStore.uploadAttachmentFile(file), '上传样本图失败');
}

async function handlePaste(event: ClipboardEvent): Promise<void> {
  if (isForbidden.value || aiStore.streaming || attachmentBusy.value) return;
  const imageItem = Array.from(event.clipboardData?.items ?? []).find((item) => item.type.startsWith('image/'));
  const file = imageItem?.getAsFile();
  if (!file) return;
  event.preventDefault();
  await runAttachmentTask(() => aiStore.uploadAttachmentFile(file), '粘贴样本图失败');
}

function handleDrop(event: DragEvent): void {
  dragActive.value = false;
  if (isForbidden.value || aiStore.streaming || attachmentBusy.value) return;
  const files = Array.from(event.dataTransfer?.files ?? []);
  if (files.length === 0) return;
  const imageFile = files.find(isSupportedImageFile);
  if (!imageFile) {
    pushToast('仅支持拖入 PNG/JPG/BMP/WEBP 图片文件作为样本图', 'warning');
    return;
  }
  void runAttachmentTask(() => aiStore.uploadAttachmentFile(imageFile), '上传样本图失败');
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
  const needsRebind = Boolean(
    turn?.imageId && !aiStore.attachments.some((a) => a.imageId === turn.imageId)
  );
  if (needsRebind && aiStore.activeAttachment) {
    const confirmed = await requestConfirm({
      title: '切换样本图并重试',
      message: `原样本图已失效或被移除，是否改用当前选中的样本图「${aiStore.activeAttachment.fileName}」重试本轮？`,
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

function handleInputKeydown(event: KeyboardEvent): void {
  if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
    event.preventDefault();
    if (!canSend.value) return;
    void handleSend();
  }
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
  if (turn?.sourceProjectId && currentProject && turn.sourceProjectId !== currentProject.id) {
    const cameraWarning = flowHasCameraSource(currentProject.flow)
      ? '注意：目标工程当前使用相机采集源（Camera），应用此草稿可能覆盖原相机绑定配置。'
      : '';
    const confirmed = await requestConfirm({
      title: '跨工程覆盖确认',
      message: `该 AI 草稿生成于另一工程，继续应用将覆盖当前打开的工程「${currentProject.name}」的流程，是否继续？`,
      detail: cameraWarning,
      tone: 'warning',
      confirmLabel: '确认应用',
    });
    if (!confirmed) return;
  }
  if (!(await confirmOverwriteUnsavedWorkspace('应用 AI 流程'))) return;
  try {
    const rec = await aiStore.applyTurnFlow(turnId);
    const revText = rec.appliedRevision !== null ? `（Rev ${rec.appliedRevision}）` : '';
    const sampleHint = rec.boundSamplePath ? '，已自动绑定参考样本图' : '';
    pushToast(`流程已应用到工程${revText}${sampleHint}，支持一次撤销`, 'success');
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
    class="relative flex h-full flex-col overflow-hidden bg-bg"
    data-testid="ai-assistant-view"
    @dragover.prevent="!isForbidden && (dragActive = true)"
    @dragleave.self="dragActive = false"
    @drop.prevent="handleDrop"
  >
    <!-- Top Bar -->
    <header class="flex shrink-0 flex-wrap items-center justify-between gap-3 border-b border-border bg-surface px-4 py-3">
      <div class="flex min-w-0 items-center gap-3">
        <div class="grid size-9 shrink-0 place-items-center rounded-md border border-action/30 bg-action-soft text-action">
          <Bot class="size-5" />
        </div>
        <div class="min-w-0">
          <div class="flex flex-wrap items-center gap-2">
            <h1 class="text-base font-semibold text-fg">视觉流程助手</h1>
            <span class="rounded border border-info/30 bg-info-soft px-2 py-0.5 font-mono text-xs font-medium text-info-soft-fg">Agent V2</span>
            <span class="inline-flex max-w-[400px] items-center gap-1.5 truncate rounded border border-border bg-toolbar px-2.5 py-0.5 text-xs text-fg-muted" data-testid="ai-project-status-badge">
              <FolderGit2 class="size-3.5 shrink-0 text-fg-subtle" />
              <span class="truncate">{{ projectBadgeText }}</span>
            </span>
          </div>
          <p class="mt-0.5 truncate text-xs text-fg-subtle">上传样本图并描述检测目标，自动查算子、沙盒试跑与视觉调参，确认后手动应用到工程</p>
        </div>
      </div>

      <div class="flex flex-wrap items-center gap-2">
        <select
          v-model="aiStore.selectedModelId"
          :disabled="aiStore.streaming || aiStore.modelsLoading || aiStore.supportedModels.length === 0"
          aria-label="选择 V2 模型"
          data-testid="ai-model-select"
          class="cv-native-select h-9 max-w-[320px] rounded-md border border-border bg-surface px-3 text-[13px] text-fg focus:border-action focus:outline-none disabled:opacity-50 cursor-pointer"
        >
          <option v-if="aiStore.modelsLoading && !aiStore.modelsLoaded" value="">正在加载模型...</option>
          <option v-else-if="aiStore.supportedModels.length === 0" value="">无可用 V2 模型</option>
          <option v-else-if="!aiStore.selectedModelId" value="" disabled>请选择可用模型...</option>
          <option v-for="item in aiStore.models" :key="item.id" :value="item.id" :disabled="!item.supportedByV2">
            {{ item.name || item.model }} ({{ item.model }}{{ item.supportedByV2 ? (item.isActive ? ' · 默认' : '') : ' · 暂不支持协议' }})
          </option>
        </select>

        <UiButton variant="ghost" size="sm" :disabled="aiStore.modelsLoading" title="刷新模型列表" data-testid="btn-refresh-models" @click="handleRefreshModels">
          <RefreshCw class="size-3.5" :class="{ 'animate-spin': aiStore.modelsLoading }" />
        </UiButton>
        <UiButton variant="secondary" size="sm" :disabled="isForbidden || attachmentBusy" data-testid="btn-new-session" @click="handleNewSession">
          <Plus class="size-3.5" />
          <span>新建会话</span>
        </UiButton>
      </div>
    </header>

    <!-- Model Unavailable / Offline Banner -->
    <div
      v-if="unavailabilityBanner"
      class="flex shrink-0 flex-wrap items-center justify-between gap-2.5 border-b border-warn/35 bg-warn-soft px-4 py-2.5 text-xs text-warn-soft-fg"
      role="alert"
      data-testid="ai-models-unavailable-banner"
    >
      <div class="flex min-w-0 items-start gap-2">
        <AlertTriangle class="mt-0.5 size-4 shrink-0" />
        <div class="min-w-0">
          <div class="font-semibold">{{ unavailabilityBanner.title }}</div>
          <div class="text-xs opacity-90">{{ unavailabilityBanner.detail }}</div>
        </div>
      </div>
      <div v-if="unavailabilityBanner.showRetryAction || unavailabilityBanner.showSettingsAction" class="flex shrink-0 items-center gap-2">
        <UiButton v-if="unavailabilityBanner.showRetryAction" variant="secondary" size="xs" :disabled="aiStore.modelsLoading" @click="handleRefreshModels">
          <RefreshCw class="size-3" />
          <span>重试连接</span>
        </UiButton>
        <UiButton v-if="unavailabilityBanner.showSettingsAction" variant="primary" size="xs" data-testid="btn-goto-ai-settings" @click="gotoAiSettings">
          <Settings class="size-3" />
          <span>前往 AI 模型设置</span>
        </UiButton>
      </div>
    </div>

    <!-- Selected Model Invalidated Banner -->
    <div
      v-else-if="aiStore.modelInvalidatedNotice"
      class="flex shrink-0 flex-wrap items-center justify-between gap-2.5 border-b border-warn/35 bg-warn-soft px-4 py-2 text-xs text-warn-soft-fg"
      role="alert"
      data-testid="ai-model-invalidated-banner"
    >
      <div class="flex min-w-0 items-center gap-2">
        <AlertTriangle class="size-4 shrink-0" />
        <span>{{ aiStore.modelInvalidatedNotice }}</span>
      </div>
      <UiButton variant="secondary" size="xs" data-testid="btn-goto-ai-settings-invalidated" @click="gotoAiSettings">
        <Settings class="size-3" />
        <span>管理 AI 模型</span>
      </UiButton>
    </div>

    <!-- Messages Timeline -->
    <section ref="messagesContainerRef" aria-label="视觉助手对话记录" class="flex-1 overflow-y-auto px-5 py-5">
      <div
        v-if="aiStore.turns.length === 0"
        class="cv-ai-step-enter mx-auto mt-12 max-w-3xl rounded-xl border border-border bg-surface p-8 text-center cv-shadow-card"
      >
        <div class="mx-auto grid size-12 place-items-center rounded-xl border border-border bg-toolbar text-fg-muted">
          <ImagePlus class="size-6" />
        </div>
        <h2 class="mt-3.5 text-lg font-semibold text-fg">给一张样本图，描述你的视觉检测目标</h2>
        <p class="mt-2 text-[13px] text-fg-muted">
          支持点击「选择样本图」、拖拽本地图片到窗口，或在输入框按 <kbd class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-xs">Ctrl+V</kbd> 粘贴截图。
        </p>
        <div class="mt-5 flex flex-wrap justify-center gap-2">
          <button
            v-for="prompt in QUICK_PROMPTS"
            :key="prompt.label"
            type="button"
            :disabled="isForbidden"
            class="cursor-pointer rounded-full border border-border bg-toolbar px-3.5 py-1.5 text-[13px] text-fg-muted transition-colors hover:border-action/40 hover:bg-action-soft/40 hover:text-fg disabled:cursor-not-allowed disabled:opacity-45"
            @click="inputText = prompt.text"
          >
            {{ prompt.label }}
          </button>
        </div>
      </div>

      <div v-else class="mx-auto max-w-[1200px] space-y-4">
        <AgentMessageCard
          v-for="turn in aiStore.turns"
          :key="turn.id"
          :turn="turn"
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
    </section>

    <!-- Composer Footer (ClearVision Quiet Precision Elevated Container) -->
    <footer class="shrink-0 border-t border-border/80 bg-bg/90 px-5 py-3">
      <div class="cv-ai-composer mx-auto max-w-[1200px] overflow-hidden rounded-xl border border-border bg-surface cv-shadow-card">
        <div class="space-y-2 p-2.5">
          <div v-if="aiStore.activeAttachment" class="space-y-1.5" data-testid="ai-active-attachment-bar">
            <div class="flex items-center justify-between gap-2.5 rounded-lg border border-border/80 bg-toolbar/70 px-2.5 py-1.5">
              <button
                type="button"
                class="flex min-w-0 cursor-pointer items-center gap-2.5 text-left"
                @click="aiStore.activeAttachment.previewUrl && openLightbox({ src: aiStore.activeAttachment.previewUrl, title: aiStore.activeAttachment.fileName, meta: `样本原图 · ${aiStore.activeAttachment.width}×${aiStore.activeAttachment.height}` })"
              >
                <img v-if="aiStore.activeAttachment.previewUrl" :src="aiStore.activeAttachment.previewUrl" :alt="aiStore.activeAttachment.fileName" class="size-9 shrink-0 rounded border border-border object-cover" />
                <div class="min-w-0">
                  <div class="truncate text-xs font-medium text-fg">{{ aiStore.activeAttachment.fileName }}</div>
                  <div class="font-mono text-[11px] text-fg-subtle tabular-nums">{{ aiStore.activeAttachment.width }}×{{ aiStore.activeAttachment.height }} · 本轮及后续试跑默认使用此样本图</div>
                </div>
              </button>
              <UiButton variant="ghost" size="xs" :disabled="isForbidden || aiStore.streaming || attachmentBusy" data-testid="btn-remove-attachment" @click="handleRemoveAttachment(aiStore.activeAttachment.imageId)">
                <Trash2 class="size-3" />
                <span>移除</span>
              </UiButton>
            </div>
            <div v-if="aiStore.attachments.length > 1" class="flex flex-wrap items-center gap-1.5 px-0.5" data-testid="ai-attachment-switcher">
              <span class="text-[11px] text-fg-subtle">已上传样本（{{ aiStore.attachments.length }}）：</span>
              <button
                v-for="att in aiStore.attachments"
                :key="att.imageId"
                type="button"
                :disabled="aiStore.streaming || attachmentBusy"
                :data-testid="`ai-attachment-chip-${att.imageId}`"
                class="inline-flex max-w-[180px] cursor-pointer items-center gap-1.5 rounded-full border px-2 py-0.5 text-xs transition-colors disabled:opacity-50"
                :class="att.imageId === aiStore.activeAttachment.imageId ? 'border-action bg-action-soft text-action-soft-fg font-medium' : 'border-border bg-surface text-fg-muted hover:border-border-strong hover:text-fg'"
                @click="aiStore.activeAttachmentId = att.imageId"
              >
                <img v-if="att.previewUrl" :src="att.previewUrl" :alt="att.fileName" class="size-4 shrink-0 rounded-full object-cover" />
                <span class="truncate">{{ att.fileName }}</span>
              </button>
            </div>
          </div>

          <textarea
            v-model="inputText"
            rows="2"
            :disabled="isForbidden || aiStore.streaming"
            :placeholder="isForbidden ? '当前角色无权使用 AI 视觉助手' : '例如：统计图中所有零件数量并滤除噪点，试跑后把标注图发给我看...'"
            data-testid="ai-prompt-input"
            class="min-h-[54px] max-h-44 w-full resize-y bg-transparent px-1.5 py-1 text-sm text-fg placeholder:text-fg-subtle focus:outline-none disabled:opacity-55"
            @keydown="handleInputKeydown"
            @paste="handlePaste"
          />

          <div class="flex flex-wrap items-center justify-between gap-2 border-t border-border/60 pt-2">
            <div class="flex flex-wrap items-center gap-1.5">
              <UiButton variant="secondary" size="xs" :disabled="isForbidden || aiStore.streaming || attachmentBusy" data-testid="btn-pick-sample-image" @click="handlePickImageClick">
                <Loader2 v-if="attachmentBusy" class="size-3 animate-spin" />
                <Upload v-else class="size-3" />
                <span>选择样本图</span>
              </UiButton>
              <input ref="fileInputRef" type="file" accept="image/png,image/jpeg,image/bmp,image/webp,image/*" class="hidden" data-testid="ai-sample-file-input" @change="handleFileInputChange" />
              <template v-if="aiStore.turns.length > 0">
                <button
                  v-for="prompt in QUICK_PROMPTS"
                  :key="prompt.label"
                  type="button"
                  :disabled="isForbidden || aiStore.streaming"
                  class="cursor-pointer rounded-full border border-border bg-toolbar px-2.5 py-0.5 text-xs text-fg-muted transition-colors hover:border-border-strong hover:text-fg disabled:opacity-45"
                  @click="inputText = prompt.text"
                >
                  {{ prompt.label }}
                </button>
              </template>
            </div>

            <div class="flex items-center gap-2.5">
              <span class="hidden text-[11px] text-fg-subtle md:inline">Enter 发送 · Shift+Enter 换行 · 支持拖拽或 Ctrl+V 贴图</span>
              <UiButton v-if="aiStore.streaming" variant="danger" size="sm" class="rounded-lg px-3.5" data-testid="btn-cancel-stream" @click="aiStore.cancelStream()">
                <Square class="size-3.5 fill-current" />
                <span>停止</span>
              </UiButton>
              <UiButton v-else variant="primary" size="sm" class="rounded-lg px-4" :disabled="!canSend" data-testid="btn-send-message" @click="handleSend">
                <Send class="size-3.5" />
                <span>发送</span>
              </UiButton>
            </div>
          </div>
        </div>
      </div>
    </footer>

    <div v-if="dragActive" class="pointer-events-none fixed inset-0 z-[150] grid place-items-center bg-bg/75 backdrop-blur-[1px]">
      <div class="rounded-lg border-2 border-dashed border-action bg-surface px-6 py-4 text-sm font-medium text-fg cv-shadow-float">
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
  </div>
</template>
