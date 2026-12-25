import { defineStore } from 'pinia';
import { computed, ref, shallowRef, watch } from 'vue';
import {
  attachAgentV2FilePath, bindAndInjectTurnSampleImages, cancelAgentV2Turn,
  createAgentV2Session, deleteAgentV2Attachment, listAgentV2Models,
  notifyAgentV2FlowApplied, streamAgentV2Chat, uploadAgentV2AttachmentFile,
} from '@/lib/agentV2Client';
import { createAgentV2ImagePool } from '@/lib/agentV2ImagePool';
import { appendTimelineEvent } from '@/lib/agentV2Timeline';
import {
  cloneAgentFlowData, computeCanvasFlowHash, createAgentV2Turn,
  getTurnBoundImageIds, pickTurnAttachments, preservePrimaryCameraBindingInFlow, resolveTurnAttachmentSelection,
} from '@/lib/agentV2Format';
import { ApiError, apiClient, describeApiError, isNotFoundError, isStaleSessionError } from '@/lib/apiClient';
import { readPersistenceRevision, toUpdateFlowRequest } from '@/lib/utils';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import type {
  AgentV2Attachment, AgentV2ImageArtifact, AgentV2ModelItem,
  AgentV2SseEvent, AgentV2Turn, AppliedAiTurnRecord,
} from '@/types/agentV2';
import type { ProjectDetail, ProjectFlowData } from '@/types/studio';

export type AgentV2AvailabilityState = 'loading' | 'forbidden' | 'offline' | 'no-models' | 'no-v2-models' | 'ready';

const SESSION_EXPIRED_HINT = 'AI 会话已过期，请点击重试重新建立会话；若包含样本图请重新选择。';
const EXPIRED_IMAGE_RETRY_HINT = '原样本图已随旧会话失效，请重新选择样本图后再重试。';
const REMOVED_IMAGE_RETRY_HINT = '原样本图已被手动移除，请重新选择样本图后再重试。';
const MODEL_INVALIDATED_HINT = '此前选择的 AI 模型已停用、删除或不兼容，请重新选择可用模型后再发送。';
const RETRY_MODEL_INVALIDATED_HINT = '原轮次使用的模型已失效，请重新选择可用模型后再重试。';
const MAX_TURN_SAMPLE_IMAGES = 6;
const isModelInvalidatedError = (msg: string): boolean => /模型.*(不存在|删除|停用|不兼容|不可用|失效)/.test(msg);

export const useAiAgentStore = defineStore('aiAgent', () => {
  const models = ref<AgentV2ModelItem[]>([]);
  const modelsLoaded = ref(false);
  const modelsLoading = ref(false);
  const modelsError = ref<string | null>(null);
  const modelsForbidden = ref(false);
  const selectedModelId = ref('');
  const modelInvalidatedNotice = ref('');
  const sessionId = ref<string | null>(null);
  const boundProjectId = ref<string | null>(null);
  const attachments = ref<AgentV2Attachment[]>([]);
  const activeAttachmentId = ref<string | null>(null);
  const turns = ref<AgentV2Turn[]>([]);
  const streaming = ref(false);
  const activeAbortController = shallowRef<AbortController | null>(null);
  let activeClientTurnId: string | null = null;
  const lastApplied = ref<AppliedAiTurnRecord | null>(null);
  const applyingTurnId = ref<string | null>(null);
  const undoingTurnId = ref<string | null>(null);
  const latestTurnSequence = ref(0);

  let sessionPromise: Promise<string> | null = null;
  const imagePool = createAgentV2ImagePool();
  const removedAttachmentIds = new Set<string>();

  const supportedModels = computed(() => models.value.filter((m) => m.supportedByV2));
  const isSupportedModel = (id: string): boolean => Boolean(id) && supportedModels.value.some((m) => m.id === id);

  watch(selectedModelId, (id) => {
    if (isSupportedModel(id)) modelInvalidatedNotice.value = '';
  });
  const activeAttachment = computed<AgentV2Attachment | null>(
    () => attachments.value.find((a) => a.imageId === activeAttachmentId.value) ?? attachments.value.at(-1) ?? null
  );
  const availabilityState = computed<AgentV2AvailabilityState>(() => {
    if (modelsLoading.value && !modelsLoaded.value) return 'loading';
    if (modelsForbidden.value) return 'forbidden';
    if (modelsError.value) return 'offline';
    if (modelsLoaded.value && models.value.length === 0) return 'no-models';
    if (modelsLoaded.value && supportedModels.value.length === 0) return 'no-v2-models';
    return 'ready';
  });

  const revokeAllObjectUrls = (): void => imagePool.revokeAll();
  const loadAuthenticatedImage = (imageUrl: string): Promise<string> => imagePool.loadAuthenticatedImage(imageUrl);

  function getFlowContext() {
    const project = useWorkspaceStore().currentProject;
    const flow = project?.flow ?? null;
    return { projectId: project?.id ?? null, currentFlow: flow, canvasFlowHash: flow ? computeCanvasFlowHash(flow) : null };
  }

  async function loadModels(): Promise<AgentV2ModelItem[]> {
    modelsLoading.value = true;
    modelsError.value = null;
    modelsForbidden.value = false;
    const hadLoadedBefore = modelsLoaded.value;
    const hadSupportedBefore = supportedModels.value.length > 0;
    const prevSelectedId = selectedModelId.value;
    try {
      const list = await listAgentV2Models();
      models.value = list;
      modelsLoaded.value = true;
      const supported = list.filter((m) => m.supportedByV2);
      if (prevSelectedId) {
        if (supported.some((m) => m.id === prevSelectedId)) {
          modelInvalidatedNotice.value = '';
        } else {
          selectedModelId.value = '';
          modelInvalidatedNotice.value = MODEL_INVALIDATED_HINT;
        }
      } else if (!hadLoadedBefore || !hadSupportedBefore) {
        const initial = supported.find((m) => m.isActive) ?? supported[0];
        selectedModelId.value = initial ? initial.id : '';
        modelInvalidatedNotice.value = '';
      }
      return list;
    } catch (error) {
      if (isStaleSessionError(error)) return models.value;
      if (error instanceof ApiError && error.status === 403) {
        modelsForbidden.value = true;
        modelsError.value = describeApiError(error, '当前账号没有执行该操作的权限。');
        return models.value;
      }
      modelsError.value = describeApiError(error, '无法加载 AI 模型列表');
      return models.value;
    } finally {
      modelsLoading.value = false;
    }
  }

  async function ensureSession(): Promise<string> {
    if (sessionId.value) return sessionId.value;
    if (sessionPromise) return await sessionPromise;
    const ctx = getFlowContext();
    const promise = createAgentV2Session(ctx)
      .then((info) => {
        if (!info?.sessionId) throw new ApiError('后端未返回有效的 AI 会话 ID', { status: 502, code: 'AI_V2_INVALID_SESSION' });
        sessionId.value = info.sessionId;
        boundProjectId.value = info.projectId ?? ctx.projectId;
        return info.sessionId;
      })
      .finally(() => { if (sessionPromise === promise) sessionPromise = null; });
    sessionPromise = promise;
    return await promise;
  }

  const isPreviewReferencedByTurns = (url: string): boolean =>
    turns.value.some((t) => t.attachment?.previewUrl === url || (t.attachments?.some((a) => a.previewUrl === url) ?? false));

  const releaseUnreferencedLocalPreview = (url?: string): void =>
    imagePool.releaseUnreferencedLocal(url, isPreviewReferencedByTurns);

  function invalidateExpiredSession(): void {
    sessionId.value = null;
    sessionPromise = null;
    for (const item of attachments.value) releaseUnreferencedLocalPreview(item.previewUrl);
    attachments.value = [];
    activeAttachmentId.value = null;
  }

  function syncProjectAttachmentScope(currentProjectId: string | null): void {
    if (!sessionId.value || boundProjectId.value === currentProjectId) return;
    for (const item of attachments.value) releaseUnreferencedLocalPreview(item.previewUrl);
    attachments.value = []; activeAttachmentId.value = null; boundProjectId.value = currentProjectId;
  }
  async function registerAttachment(
    executor: (sid: string, projectId: string | null) => Promise<AgentV2Attachment>,
    localPreviewUrl?: string
  ): Promise<AgentV2Attachment> {
    const projectId = useWorkspaceStore().currentProject?.id ?? null;
    syncProjectAttachmentScope(projectId);
    let uploaded: AgentV2Attachment;
    try {
      uploaded = await executor(await ensureSession(), projectId);
    } catch (error) {
      if (!isNotFoundError(error)) throw error;
      invalidateExpiredSession();
      uploaded = await executor(await ensureSession(), projectId);
    }
    const previewUrl = localPreviewUrl || (uploaded.imageUrl ? await loadAuthenticatedImage(uploaded.imageUrl).catch(() => '') : '');
    const record: AgentV2Attachment = { ...uploaded, previewUrl };
    attachments.value = [...attachments.value.filter((a) => a.imageId !== record.imageId), record];
    activeAttachmentId.value = record.imageId;
    return record;
  }
  async function uploadAttachmentFile(file: File): Promise<AgentV2Attachment> {
    const localUrl = URL.createObjectURL(file);
    imagePool.trackLocalUrl(localUrl);
    try {
      return await registerAttachment((sid, projectId) => uploadAgentV2AttachmentFile(sid, file, { projectId }), localUrl);
    } catch (error) {
      imagePool.revokeLocalUrl(localUrl);
      throw error;
    }
  }
  const attachFilePath = (filePath: string, fileName?: string | null) =>
    registerAttachment((sid, projectId) => attachAgentV2FilePath(sid, filePath, fileName, projectId));

  async function removeAttachment(imageId: string): Promise<void> {
    let serverDefaultId: string | null | undefined;
    let serverAvailableIds: string[] | null = null;
    if (sessionId.value) {
      try {
        const res = await deleteAgentV2Attachment(sessionId.value, imageId);
        serverDefaultId = res?.defaultSampleImageId ?? null;
        if (Array.isArray(res?.availableSampleImageIds)) serverAvailableIds = res.availableSampleImageIds;
      } catch (error) {
        if (isStaleSessionError(error)) return;
        if (!isNotFoundError(error)) throw error;
      }
    }
    const target = attachments.value.find((item) => item.imageId === imageId);
    removedAttachmentIds.add(imageId);
    releaseUnreferencedLocalPreview(target?.previewUrl);
    let remaining = attachments.value.filter((item) => item.imageId !== imageId);
    if (serverAvailableIds) {
      const allowed = new Set(serverAvailableIds);
      for (const item of remaining) {
        if (!allowed.has(item.imageId)) releaseUnreferencedLocalPreview(item.previewUrl);
      }
      remaining = remaining.filter((item) => allowed.has(item.imageId));
    }
    attachments.value = remaining;
    if (serverDefaultId !== undefined) {
      activeAttachmentId.value = serverDefaultId && remaining.some((a) => a.imageId === serverDefaultId)
        ? serverDefaultId
        : (remaining.at(-1)?.imageId ?? null);
    } else if (activeAttachmentId.value === imageId) {
      activeAttachmentId.value = remaining.at(-1)?.imageId ?? null;
    }
  }

  const nowTime = (): string => new Date().toLocaleTimeString('zh-CN', { hour12: false });
  const appendStep = (turn: AgentV2Turn, kind: string, message: string, ts = nowTime()): void => {
    if (message) turn.steps.push({ kind, message, ts });
  };

  function upsertTurnImage(turn: AgentV2Turn, img: AgentV2ImageArtifact, sentToModel: boolean): void {
    if (!img?.imageId) return;
    const existing = turn.images.find((item) => item.imageId === img.imageId);
    if (existing) { Object.assign(existing, img); if (sentToModel) existing.sentToModel = true; return; }
    turn.images.push({ ...img, sentToModel, objectUrl: '', loading: Boolean(img.imageUrl), loadError: false });
    const record = turn.images[turn.images.length - 1]!;
    if (img.imageUrl) {
      void loadAuthenticatedImage(img.imageUrl)
        .then((url) => { record.objectUrl = url; record.loading = false; record.loadError = !url; })
        .catch(() => { record.loading = false; record.loadError = true; });
    }
  }

  function handleSseEvent(turn: AgentV2Turn, event: AgentV2SseEvent): void {
    const ts = nowTime();
    if (event.kind !== 'error') appendTimelineEvent(turn, event, ts);
    switch (event.kind) {
      case 'reasoning_delta':
        break;
      case 'flow_draft_updated': {
        const draftRev = (event.data as { draftRevision?: unknown } | undefined)?.draftRevision;
        if (typeof draftRev === 'number' && Number.isFinite(draftRev)) turn.draftRevision = draftRev;
        appendStep(turn, event.kind, event.message, ts);
        break;
      }
      case 'canvas_synced': case 'user_image_attached': case 'tool_call':
        appendStep(turn, event.kind, event.message, ts); break;
      case 'parameter_changed':
        if (event.change) turn.parameterChanges.push(event.change);
        appendStep(turn, event.kind, event.message || '已调整节点参数', ts); break;
      case 'sandbox_run_completed':
        if (event.run) { turn.runs.push(event.run); }
        appendStep(turn, event.kind, event.message || '沙盒试跑完成', ts); break;
      case 'vision_image_sent':
        if (event.image) upsertTurnImage(turn, event.image, true);
        appendStep(turn, event.kind, event.message || '已将结果图发送给视觉模型审阅', ts); break;
      case 'text_delta':
        turn.text += event.message; break;
      case 'done':
        turn.status = 'done'; turn.retryable = false;
        if (event.data) {
          turn.modelName = event.data.model || '';
          turn.commitId = event.data.commitId ?? null;
          turn.flow = event.data.flow ?? null;
          turn.nodeSampleBindings = event.data.nodeSampleBindings ?? undefined;
          turn.draftRevision = event.data.draftRevision ?? turn.draftRevision ?? 0;
          turn.effectiveParameters = Array.isArray(event.data.effectiveParameters) ? event.data.effectiveParameters : [];
          turn.lintWarnings = Array.isArray(event.data.lintWarnings) ? event.data.lintWarnings : [];
          turn.completionStatus = event.data.completionStatus ?? 'completed';
          turn.completionNotice = event.data.completionNotice ?? null;
          if (typeof event.data.turnSequence === 'number' && event.data.turnSequence > latestTurnSequence.value) {
            latestTurnSequence.value = event.data.turnSequence;
          }
          turn.toolIterationsUsed = event.data.toolIterationsUsed ?? 0;
          turn.maxToolIterations = event.data.maxToolIterations ?? 0;
          turn.sourceProjectId = event.data.projectId ?? turn.sourceProjectId ?? null;
          if (!turn.text && event.data.assistantText) turn.text = event.data.assistantText;
        }
        break;
      case 'cancelled':
        turn.status = 'cancelled'; turn.retryable = true; appendStep(turn, event.kind, event.message || '已停止当前生成。', ts); break;
      case 'error': {
        const errMsg = event.message || '发生未知错误';
        markTurnError(turn, errMsg);
        if (isModelInvalidatedError(errMsg)) void loadModels();
        break;
      }
    }
  }

  const markTurnError = (turn: AgentV2Turn, message: string): void => {
    const ts = nowTime();
    turn.status = 'error';
    turn.errorMessage = message;
    turn.retryable = true;
    appendTimelineEvent(turn, { kind: 'error', message }, ts);
    appendStep(turn, 'error', message, ts);
  };

  async function executeTurnStream(turn: AgentV2Turn, allowRecreateSession = false): Promise<void> {
    const explicitModelId = (turn.modelId ?? '').trim();
    if (!explicitModelId) {
      markTurnError(turn, RETRY_MODEL_INVALIDATED_HINT);
      return;
    }
    const controller = new AbortController();
    const clientTurnId = `${turn.id}_${Date.now()}`;
    activeAbortController.value = controller;
    activeClientTurnId = clientTurnId;
    streaming.value = true;
    try {
      await streamAgentV2Chat(
        await ensureSession(),
        {
          message: turn.promptText ?? '',
          imageId: turn.imageId ?? null,
          ...(turn.imageIds && turn.imageIds.length > 0 ? { imageIds: turn.imageIds } : {}),
          ...getFlowContext(),
          modelId: explicitModelId,
          clientTurnId,
        },
        { signal: controller.signal, onEvent: (ev) => handleSseEvent(turn, ev) }
      );
    } catch (error) {
      if (isStaleSessionError(error)) return;
      if (isNotFoundError(error)) {
        invalidateExpiredSession();
        const hasBoundImage = getTurnBoundImageIds(turn).length > 0;
        if (allowRecreateSession && !hasBoundImage) {
          const ts = nowTime();
          appendTimelineEvent(turn, { kind: 'canvas_synced', message: '会话已过期，已自动重建会话并重新发送' }, ts);
          appendStep(turn, 'canvas_synced', '会话已过期，已自动重建会话并重新发送', ts);
          await executeTurnStream(turn, false);
          return;
        }
        markTurnError(turn, allowRecreateSession && hasBoundImage ? EXPIRED_IMAGE_RETRY_HINT : SESSION_EXPIRED_HINT);
        return;
      }
      if (error instanceof DOMException && error.name === 'AbortError') {
        if (turn.status === 'streaming') {
          const ts = nowTime();
          turn.status = 'cancelled';
          turn.retryable = true;
          appendTimelineEvent(turn, { kind: 'cancelled', message: '已主动停止当前生成。' }, ts);
          appendStep(turn, 'cancelled', '已主动停止当前生成。', ts);
        }
      } else {
        // 读流中途异常退出时先等待后端中止当前轮次再释放 streaming，附带 clientTurnId 防止延迟 /cancel 误杀紧随其后的重试
        if (turn.status === 'streaming' && sessionId.value) {
          await cancelAgentV2Turn(sessionId.value, clientTurnId).catch(() => {});
        }
        markTurnError(turn, describeApiError(error, '流式生成中断'));
      }
    } finally {
      if (activeAbortController.value === controller) { activeAbortController.value = null; activeClientTurnId = null; streaming.value = false; }
    }
  }

  async function sendMessage(text: string, options: { imageId?: string | null; imageIds?: string[]; modelId?: string } = {}): Promise<AgentV2Turn | null> {
    const trimmed = text.trim();
    const targetModelId = (options.modelId ?? selectedModelId.value).trim();
    if (!trimmed || streaming.value || !isSupportedModel(targetModelId)) return null;
    const currentProjectId = useWorkspaceStore().currentProject?.id ?? null;
    syncProjectAttachmentScope(currentProjectId);
    const { selected, primary } = resolveTurnAttachmentSelection(attachments.value, activeAttachment.value, options, MAX_TURN_SAMPLE_IMAGES);
    turns.value.push(createAgentV2Turn('user', {
      text: trimmed, attachment: primary ? { ...primary } : null, attachments: selected.map((a) => ({ ...a })),
    }));
    turns.value.push(createAgentV2Turn('assistant', {
      promptText: trimmed, imageId: primary?.imageId ?? null, imageIds: selected.map((a) => a.imageId),
      modelId: targetModelId, sourceProjectId: currentProjectId,
    }));
    const assistantTurn = turns.value[turns.value.length - 1]!;
    await executeTurnStream(assistantTurn, false);
    return assistantTurn;
  }

  async function continueTurn(turnId: string): Promise<AgentV2Turn | null> {
    if (streaming.value) return null;
    syncProjectAttachmentScope(useWorkspaceStore().currentProject?.id ?? null);
    const turn = turns.value.find((item) => item.id === turnId && item.role === 'assistant');
    const turnIds = getTurnBoundImageIds(turn);
    const validIds = turnIds.filter((id) => attachments.value.some((a) => a.imageId === id));
    const prompt = '请基于当前流程草稿继续完成尚未执行的调整与沙盒试跑验证，并输出最终实测结果与生效参数总结。';
    return validIds.length > 0
      ? await sendMessage(prompt, { imageIds: validIds })
      : await sendMessage(prompt, { imageId: turnIds.length > 0 ? null : (activeAttachment.value?.imageId ?? null) });
  }

  async function retryTurn(turnId: string, options: { useActiveAttachment?: boolean } = {}): Promise<AgentV2Turn | null> {
    if (streaming.value) return null;
    syncProjectAttachmentScope(useWorkspaceStore().currentProject?.id ?? null);
    const turnIndex = turns.value.findIndex((item) => item.id === turnId && item.role === 'assistant');
    const turn = turnIndex >= 0 ? turns.value[turnIndex] : undefined;
    if (!turn?.promptText) return null;
    const origModelId = (turn.modelId ?? '').trim();
    const currentSelected = selectedModelId.value.trim();
    if (isSupportedModel(currentSelected)) {
      turn.modelId = currentSelected;
    } else if (!isSupportedModel(origModelId)) {
      if (currentSelected) selectedModelId.value = '';
      modelInvalidatedNotice.value = RETRY_MODEL_INVALIDATED_HINT;
      markTurnError(turn, RETRY_MODEL_INVALIDATED_HINT);
      return turn;
    }
    const missingIds = getTurnBoundImageIds(turn).filter((id) => !attachments.value.some((a) => a.imageId === id));
    if (missingIds.length > 0) {
      if (options.useActiveAttachment && activeAttachment.value) {
        const rebound = pickTurnAttachments(attachments.value, activeAttachment.value, MAX_TURN_SAMPLE_IMAGES);
        const primary = rebound.find((a) => a.imageId === activeAttachment.value?.imageId) ?? rebound[0] ?? activeAttachment.value;
        turn.imageId = primary.imageId;
        turn.imageIds = rebound.map((a) => a.imageId);
        const prevTurn = turnIndex > 0 ? turns.value[turnIndex - 1] : undefined;
        if (prevTurn?.role === 'user') { prevTurn.attachment = { ...primary }; prevTurn.attachments = rebound.map((a) => ({ ...a })); }
      } else {
        markTurnError(turn, missingIds.some((id) => removedAttachmentIds.has(id)) ? REMOVED_IMAGE_RETRY_HINT : EXPIRED_IMAGE_RETRY_HINT);
        return turn;
      }
    }
    const wasBusyConflict = /正在运行中/.test(turn.errorMessage || '');
    Object.assign(turn, {
      status: 'streaming', errorMessage: '', retryable: false, text: '', steps: [], timeline: [],
      parameterChanges: [], runs: [], images: [], flow: null, commitId: null,
      draftRevision: 0, effectiveParameters: [], lintWarnings: [],
      completionStatus: undefined, completionNotice: null, toolIterationsUsed: 0, maxToolIterations: 0,
    });
    if (wasBusyConflict && sessionId.value) {
      streaming.value = true;
      try { await cancelAgentV2Turn(sessionId.value).catch(() => {}); } finally { streaming.value = false; }
    }
    await executeTurnStream(turn, true);
    return turn;
  }

  async function cancelStream(): Promise<void> {
    const turnIdToCancel = activeClientTurnId;
    if (activeAbortController.value && !activeAbortController.value.signal.aborted) activeAbortController.value.abort();
    if (sessionId.value) await cancelAgentV2Turn(sessionId.value, turnIdToCancel).catch(() => {});
  }

  async function putProjectFlowAndSync(baseProject: ProjectDetail, flow: ProjectFlowData, expectedRevision: number | null): Promise<number | null> {
    const updatedRaw = await apiClient.put<Record<string, unknown>>(`/projects/${baseProject.id}/flow`, toUpdateFlowRequest(flow, expectedRevision));
    const revision = readPersistenceRevision(updatedRaw) ?? readPersistenceRevision(baseProject as unknown as Record<string, unknown>);
    const nextFlow = (updatedRaw?.flow as ProjectFlowData | undefined) ?? (updatedRaw?.Flow as ProjectFlowData | undefined) ?? flow;
    const detail: ProjectDetail = {
      ...baseProject,
      ...(updatedRaw?.name ? { name: String(updatedRaw.name) } : {}),
      ...(updatedRaw?.description !== undefined ? { description: String(updatedRaw.description ?? '') } : {}),
      modifiedAt: String(updatedRaw?.modifiedAt ?? updatedRaw?.ModifiedAt ?? new Date().toISOString()),
      ...(revision !== null ? { persistenceRevision: revision } : {}),
      flow: nextFlow,
    };
    const workspace = useWorkspaceStore();
    if (workspace.currentProject?.id === baseProject.id) {
      workspace.discardUnsavedChanges();
    }
    workspace.syncCurrentProjectDetail(detail);
    useProjectsStore().upsertProjectSummary(detail);
    return revision;
  }

  async function applyTurnFlow(turnId: string, options: { preserveCameraFromFlow?: ProjectFlowData | null } = {}): Promise<AppliedAiTurnRecord> {
    const turn = turns.value.find((item) => item.id === turnId && item.role === 'assistant');
    if (!turn?.flow || !Array.isArray(turn.flow.operators) || turn.flow.operators.length === 0) {
      throw new ApiError('当前轮次没有可应用的有效流程草稿', { status: 400, code: 'AI_V2_EMPTY_FLOW' });
    }
    const workspace = useWorkspaceStore();
    const projectsStore = useProjectsStore();
    applyingTurnId.value = turnId;
    try {
      // 在任何异步绑定前捕获目标工程、持久化版本与会话轮次序号，防止等待期间切工程误覆写或乱序同步
      const targetProject = workspace.currentProject;
      const targetProjectId = targetProject?.id ?? null;
      const targetRevision = workspace.persistenceRevision;
      const syncSessionId = sessionId.value;
      const expectedTurnSequence = latestTurnSequence.value > 0 ? latestTurnSequence.value : null;
      let flowToApply = options.preserveCameraFromFlow
        ? preservePrimaryCameraBindingInFlow(options.preserveCameraFromFlow, turn.flow)
        : cloneAgentFlowData(turn.flow);
      let boundSamplePath: string | null = null;
      const preferredImageId = turn.imageId ?? turn.imageIds?.[0] ?? activeAttachmentId.value ?? null;
      if (syncSessionId) {
        const injected = await bindAndInjectTurnSampleImages(syncSessionId, flowToApply, {
          projectId: targetProjectId,
          nodeSampleBindings: turn.nodeSampleBindings,
          fallbackImageId: preferredImageId,
        });
        flowToApply = injected.flow;
        boundSamplePath = injected.boundSamplePath;
      }

      if ((workspace.currentProject?.id ?? null) !== targetProjectId) {
        throw new ApiError('应用过程中当前工程已切换，已取消写入以防误覆盖，请重新确认后再应用。', {
          status: 400,
          code: 'AI_V2_PROJECT_SWITCHED',
        });
      }

      const notifySessionApplied = async (appliedProjectId: string, syncedFlow: ProjectFlowData) => {
        if (!syncSessionId || sessionId.value !== syncSessionId) return;
        await notifyAgentV2FlowApplied(syncSessionId, {
          projectId: appliedProjectId,
          canvasFlowHash: computeCanvasFlowHash(syncedFlow),
          appliedFlow: syncedFlow,
          expectedTurnSequence,
        }).catch(() => {});
      };

      if (targetProject) {
        const previousFlow = cloneAgentFlowData(targetProject.flow);
        const appliedRevision = await putProjectFlowAndSync(targetProject, flowToApply, targetRevision);
        const record: AppliedAiTurnRecord = {
          turnId, projectId: targetProject.id, previousFlow,
          appliedRevision: appliedRevision ?? targetRevision, boundSamplePath,
        };
        lastApplied.value = record;
        turn.appliedProjectId = targetProject.id;
        boundProjectId.value = targetProject.id;
        await notifySessionApplied(targetProject.id, (workspace.currentProject?.id === targetProject.id ? workspace.currentProject.flow : null) ?? flowToApply);
        return record;
      }
      const created = await projectsStore.createProject({
        name: `AI流程_${new Date().toISOString().slice(0, 19).replace(/[:T]/g, '-')}`,
        description: '由 Vision Agent V2 生成并验证。',
        flow: flowToApply,
      });
      await workspace.openProject(created.id);
      const record: AppliedAiTurnRecord = {
        turnId, projectId: created.id, previousFlow: { operators: [], connections: [] },
        appliedRevision: workspace.persistenceRevision, boundSamplePath,
      };
      lastApplied.value = record;
      turn.appliedProjectId = created.id;
      boundProjectId.value = created.id;
      await notifySessionApplied(created.id, (useWorkspaceStore().currentProject as ProjectDetail | null)?.flow ?? flowToApply);
      return record;
    } finally {
      if (applyingTurnId.value === turnId) applyingTurnId.value = null;
    }
  }

  function canUndoTurn(turnId: string): boolean {
    const workspace = useWorkspaceStore();
    return (
      lastApplied.value !== null &&
      lastApplied.value.turnId === turnId &&
      workspace.currentProject?.id === lastApplied.value.projectId &&
      workspace.persistenceRevision === lastApplied.value.appliedRevision
    );
  }

  async function undoAppliedTurn(turnId: string): Promise<boolean> {
    const baseProject = canUndoTurn(turnId) && lastApplied.value ? useWorkspaceStore().currentProject : null;
    if (!baseProject || !lastApplied.value) return false;
    const record = lastApplied.value; undoingTurnId.value = turnId;
    try {
      await putProjectFlowAndSync(baseProject, record.previousFlow, record.appliedRevision);
      lastApplied.value = null;
      const turn = turns.value.find((item) => item.id === turnId); if (turn) turn.appliedProjectId = null;
      return true;
    } finally { if (undoingTurnId.value === turnId) undoingTurnId.value = null; }
  }

  function clearConversationState(nextProjectId: string | null): void {
    sessionId.value = null; sessionPromise = null; boundProjectId.value = nextProjectId; latestTurnSequence.value = 0;
    attachments.value = []; activeAttachmentId.value = null; removedAttachmentIds.clear(); turns.value = []; lastApplied.value = null; revokeAllObjectUrls();
  }
  async function startNewSession(): Promise<void> {
    if (streaming.value) await cancelStream();
    clearConversationState(useWorkspaceStore().currentProject?.id ?? null);
  }
  function reset(): void {
    activeAbortController.value?.abort(); activeAbortController.value = null; activeClientTurnId = null; streaming.value = false;
    models.value = []; modelsLoaded.value = false; modelsLoading.value = false; modelsError.value = null; modelsForbidden.value = false;
    selectedModelId.value = ''; modelInvalidatedNotice.value = ''; applyingTurnId.value = null; undoingTurnId.value = null;
    clearConversationState(null);
  }

  return {
    models, modelsLoaded, modelsLoading, modelsError, supportedModels, availabilityState,
    selectedModelId, modelInvalidatedNotice, sessionId, boundProjectId, attachments, activeAttachmentId, activeAttachment,
    turns, streaming, activeAbortController, lastApplied, applyingTurnId, undoingTurnId,
    loadModels, ensureSession, loadAuthenticatedImage, uploadAttachmentFile, attachFilePath,
    removeAttachment, sendMessage, continueTurn, retryTurn, cancelStream,
    applyTurnFlow, canUndoTurn, undoAppliedTurn, startNewSession, reset,
  };
});
