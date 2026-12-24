import {
  ApiError,
  StaleSessionError,
  apiClient,
  getApiAuthToken,
  getApiSessionEpoch,
  getApiSessionSignal,
  resolveApiBaseUrl,
} from '@/lib/apiClient';
import {
  injectSampleImagePathsIntoFlow,
  listUnboundFileAcquisitionNodeIds,
  needsSampleImageBinding,
} from '@/lib/agentV2Format';
import { useAuthStore } from '@/stores/auth';
import type {
  AgentV2Attachment,
  AgentV2ChatRequestPayload,
  AgentV2ModelItem,
  AgentV2SessionInfo,
  AgentV2SseEvent,
  AgentV2SseEventKind,
  BindAgentV2SampleImageResponse,
  CreateAgentV2SessionPayload,
  DeleteAgentV2AttachmentResponse,
} from '@/types/agentV2';
import type { ProjectFlowData } from '@/types/studio';

function linkSignals(signals: Array<AbortSignal | undefined>): { signal: AbortSignal; cleanup: () => void } {
  const controller = new AbortController();
  const cleanups: Array<() => void> = [];
  for (const sig of signals) {
    if (!sig) continue;
    if (sig.aborted) {
      controller.abort(sig.reason);
      break;
    }
    const onAbort = () => controller.abort(sig.reason);
    sig.addEventListener('abort', onAbort, { once: true });
    cleanups.push(() => sig.removeEventListener('abort', onAbort));
  }
  return { signal: controller.signal, cleanup: () => cleanups.forEach((fn) => fn()) };
}

async function toApiError(response: Response): Promise<ApiError> {
  const rawText = await response.text().catch(() => '');
  let parsed: Record<string, unknown> | null = null;
  if (rawText) {
    try {
      parsed = JSON.parse(rawText) as Record<string, unknown>;
    } catch {
      parsed = null;
    }
  }
  const code = String(parsed?.code ?? parsed?.Code ?? parsed?.errorCode ?? '');
  const message = String(
    parsed?.error ?? parsed?.Error ?? parsed?.detail ?? parsed?.Detail ?? parsed?.message ??
      parsed?.Message ?? parsed?.title ?? (rawText ? rawText.slice(0, 300) : `请求失败 (HTTP ${response.status})`)
  );
  return new ApiError(message, { status: response.status, code, payload: parsed });
}

async function fetchWithSession(
  path: string,
  init: Omit<RequestInit, 'signal'>,
  callerSignal?: AbortSignal,
  networkFallback = '网络请求失败，请检查本地服务状态'
): Promise<{ response: Response; sessionSignal: AbortSignal; cleanup: () => void }> {
  const sessionSignal = getApiSessionSignal();
  const requestEpoch = getApiSessionEpoch();
  const linked = linkSignals([callerSignal, sessionSignal]);
  const headers: Record<string, string> = { ...(init.headers as Record<string, string> | undefined) };
  const token = getApiAuthToken();
  if (token) headers.Authorization = `Bearer ${token}`;

  let response: Response;
  try {
    response = await fetch(`${resolveApiBaseUrl()}${path}`, { ...init, headers, signal: linked.signal });
  } catch (err) {
    linked.cleanup();
    if (sessionSignal.aborted) throw new StaleSessionError();
    if (callerSignal?.aborted || (err instanceof DOMException && err.name === 'AbortError')) {
      throw new DOMException('已取消当前请求', 'AbortError');
    }
    throw new ApiError(err instanceof Error ? err.message : networkFallback);
  }

  if (sessionSignal.aborted) {
    linked.cleanup();
    throw new StaleSessionError();
  }
  if (!response.ok) {
    linked.cleanup();
    if (response.status === 401) {
      try {
        useAuthStore().handleUnauthorized({ status: 401, path, sessionEpoch: requestEpoch });
      } catch {
        // ignore if store is unavailable outside Pinia
      }
    }
    throw await toApiError(response);
  }
  return { response, sessionSignal, cleanup: linked.cleanup };
}

export async function listAgentV2Models(): Promise<AgentV2ModelItem[]> {
  const res = await apiClient.get<{ models?: AgentV2ModelItem[] }>('/ai-v2/models');
  return Array.isArray(res?.models) ? res.models : [];
}

export async function createAgentV2Session(payload: CreateAgentV2SessionPayload = {}): Promise<AgentV2SessionInfo> {
  return await apiClient.post<AgentV2SessionInfo>('/ai-v2/sessions', {
    projectId: payload.projectId ?? null,
    currentFlow: payload.currentFlow ?? null,
    canvasFlowHash: payload.canvasFlowHash ?? null,
    sampleImagePath: payload.sampleImagePath ?? null,
  });
}

export async function uploadAgentV2AttachmentFile(
  sessionId: string,
  file: File,
  options: { signal?: AbortSignal; projectId?: string | null } = {}
): Promise<AgentV2Attachment> {
  const formData = new FormData();
  formData.append('file', file, file.name || 'sample.png');
  formData.append('projectId', options.projectId ?? '');
  const { response, cleanup } = await fetchWithSession(
    `/ai-v2/sessions/${encodeURIComponent(sessionId)}/attachments`,
    { method: 'POST', body: formData },
    options.signal,
    '上传样本图失败，请检查本地服务状态'
  );
  try {
    return (await response.json()) as AgentV2Attachment;
  } finally {
    cleanup();
  }
}

export async function attachAgentV2FilePath(
  sessionId: string,
  filePath: string,
  fileName?: string | null,
  projectId?: string | null
): Promise<AgentV2Attachment> {
  return await apiClient.post<AgentV2Attachment>(
    `/ai-v2/sessions/${encodeURIComponent(sessionId)}/attachments`,
    { filePath, fileName: fileName ?? null, projectId: projectId ?? '' }
  );
}

export async function deleteAgentV2Attachment(
  sessionId: string,
  imageId: string
): Promise<DeleteAgentV2AttachmentResponse> {
  return await apiClient.delete<DeleteAgentV2AttachmentResponse>(
    `/ai-v2/sessions/${encodeURIComponent(sessionId)}/attachments/${encodeURIComponent(imageId)}`
  );
}

export async function cancelAgentV2Turn(sessionId: string, clientTurnId?: string | null): Promise<{ cancelled: boolean }> {
  if (!sessionId) return { cancelled: false };
  return await apiClient.post<{ cancelled: boolean }>(
    `/ai-v2/sessions/${encodeURIComponent(sessionId)}/cancel`,
    clientTurnId ? { clientTurnId } : {}
  );
}

export async function bindAgentV2SampleImage(
  sessionId: string,
  payload: { projectId?: string | null; imageId?: string | null } = {}
): Promise<BindAgentV2SampleImageResponse> {
  return await apiClient.post<BindAgentV2SampleImageResponse>(
    `/ai-v2/sessions/${encodeURIComponent(sessionId)}/bind-sample-image`,
    {
      projectId: payload.projectId ?? null,
      imageId: payload.imageId ?? null,
    }
  );
}

/** 按节点绑定映射（兼容单图回退）持久化解析样本路径并精准回填到空的 ImageAcquisition 节点。 */
export async function bindAndInjectTurnSampleImages(
  sessionId: string,
  flow: ProjectFlowData,
  options: {
    projectId: string | null;
    nodeSampleBindings?: Record<string, string> | null;
    fallbackImageId?: string | null;
  }
): Promise<{ flow: ProjectFlowData; boundSamplePath: string | null }> {
  if (!needsSampleImageBinding(flow)) return { flow, boundSamplePath: null };
  const unboundIds = listUnboundFileAcquisitionNodeIds(flow);
  const rawBindings = options.nodeSampleBindings ?? {};
  const bindingByLowerNode = new Map<string, string>();
  for (const [nodeId, imgId] of Object.entries(rawBindings)) {
    const nk = String(nodeId ?? '').trim().toLowerCase();
    const iv = String(imgId ?? '').trim();
    if (nk && iv) bindingByLowerNode.set(nk, iv);
  }

  const imageIdByNodeId = new Map<string, string>();
  let needsFallback = false;
  for (const nodeId of unboundIds) {
    const mapped = bindingByLowerNode.get(nodeId.toLowerCase());
    if (mapped) imageIdByNodeId.set(nodeId, mapped);
    else needsFallback = true;
  }

  // 防静默自比对门禁：多路未绑定采集节点禁止用单张 fallbackImageId 批量填充，须与 RunFlowOnImage 保持一致
  if (unboundIds.length >= 2 && needsFallback) {
    throw new ApiError(
      '当前多图流程存在未绑定样本图的图像采集节点，请先在 AI 助手中完成一次多图试跑后再应用到工程，避免多个采集节点误用同一张图。',
      { status: 400, code: 'AI_V2_MULTI_SAMPLE_BINDING_INCOMPLETE' }
    );
  }

  const fallbackImgId = needsFallback ? (options.fallbackImageId?.trim() || null) : null;
  const uniqueImageIds = Array.from(new Set([
    ...imageIdByNodeId.values(),
    ...(fallbackImgId ? [fallbackImgId] : []),
  ]));
  if (uniqueImageIds.length === 0) return { flow, boundSamplePath: null };

  const pathByImageId = new Map<string, string>();
  for (const imageId of uniqueImageIds) {
    const bound = await bindAgentV2SampleImage(sessionId, { projectId: options.projectId, imageId });
    if (!bound?.bound || !bound.filePath) {
      throw new ApiError(bound?.error || '参考样本图绑定失败，请重新选择样本图后再应用。', {
        status: 400,
        code: 'AI_V2_SAMPLE_BIND_FAILED',
      });
    }
    pathByImageId.set(imageId, bound.filePath);
  }

  const pathByNodeId: Record<string, string> = {};
  for (const [nodeId, imageId] of imageIdByNodeId.entries()) {
    const resolved = pathByImageId.get(imageId);
    if (resolved) pathByNodeId[nodeId] = resolved;
  }
  const fallbackPath = fallbackImgId ? (pathByImageId.get(fallbackImgId) ?? null) : null;
  const injected = injectSampleImagePathsIntoFlow(flow, pathByNodeId, fallbackPath);
  const firstBoundPath = Object.values(pathByNodeId)[0] ?? fallbackPath;
  return { flow: injected.flow, boundSamplePath: injected.updated ? firstBoundPath : null };
}

export async function notifyAgentV2FlowApplied(
  sessionId: string,
  payload: {
    projectId?: string | null;
    canvasFlowHash?: string | null;
    appliedFlow?: ProjectFlowData | null;
    expectedTurnSequence?: number | null;
  } = {}
): Promise<{ ok: boolean; synced?: boolean; projectId?: string | null; hasUnappliedDraft?: boolean }> {
  return await apiClient.post<{ ok: boolean; synced?: boolean; projectId?: string | null; hasUnappliedDraft?: boolean }>(
    `/ai-v2/sessions/${encodeURIComponent(sessionId)}/applied`,
    {
      projectId: payload.projectId ?? null,
      canvasFlowHash: payload.canvasFlowHash ?? null,
      appliedFlow: payload.appliedFlow ?? null,
      expectedTurnSequence: payload.expectedTurnSequence ?? null,
    }
  );
}

/** 按后端 /api/ai-v2/... 路径契约拉取带认证图像并生成 ObjectURL。 */
export async function fetchAgentV2ImageBlobUrl(imageUrl: string): Promise<string> {
  const trimmed = String(imageUrl ?? '').trim();
  if (!trimmed) return '';
  const path = trimmed.startsWith('/api/') ? trimmed.slice(4) : trimmed;
  if (!path.startsWith('/ai-v2/')) {
    throw new ApiError('非法的 Agent V2 图像路径，预期以 /api/ai-v2/ 开头');
  }
  const { blob } = await apiClient.getBlob(path);
  return URL.createObjectURL(blob);
}

function parseSseBlock(block: string): AgentV2SseEvent | null {
  if (!block || !block.trim()) return null;
  let eventName = 'message';
  const dataLines: string[] = [];
  for (const line of block.split(/\r?\n/)) {
    if (!line || line.startsWith(':')) continue;
    if (line.startsWith('event:')) eventName = line.slice(6).trim();
    else if (line.startsWith('data:')) dataLines.push(line.slice(5).trimStart());
  }
  if (dataLines.length === 0) return null;
  const rawData = dataLines.join('\n');
  let parsed: Record<string, unknown>;
  try {
    parsed = JSON.parse(rawData) as Record<string, unknown>;
  } catch {
    parsed = { kind: eventName, message: rawData };
  }
  const kind = String(parsed.kind ?? eventName) as AgentV2SseEventKind;
  return { ...parsed, kind, message: typeof parsed.message === 'string' ? parsed.message : '' } as AgentV2SseEvent;
}

export interface StreamAgentV2ChatOptions {
  signal?: AbortSignal;
  onEvent?: (event: AgentV2SseEvent) => void;
}

/** 单次 POST Fetch SSE 流消费（禁止自动重连，避免重跑多轮工具调用）。 */
export async function streamAgentV2Chat(
  sessionId: string,
  payload: AgentV2ChatRequestPayload,
  options: StreamAgentV2ChatOptions = {}
): Promise<void> {
  const { response, sessionSignal, cleanup } = await fetchWithSession(
    `/ai-v2/sessions/${encodeURIComponent(sessionId)}/chat/stream`,
    {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Accept: 'text/event-stream' },
      body: JSON.stringify(payload),
    },
    options.signal,
    '流式连接失败，请检查本地服务状态'
  );

  if (!response.body) {
    cleanup();
    throw new ApiError('后端未返回流式响应体。', { status: response.status });
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder('utf-8');
  let buffer = '';
  let receivedTerminal = false;

  const emitBlock = (block: string) => {
    const ev = parseSseBlock(block);
    if (!ev) return;
    if (ev.kind === 'done' || ev.kind === 'cancelled' || ev.kind === 'error') receivedTerminal = true;
    options.onEvent?.(ev);
  };

  try {
    while (true) {
      const { value, done } = await reader.read();
      if (sessionSignal.aborted) throw new StaleSessionError();
      if (done) break;
      buffer += decoder.decode(value, { stream: true });
      const blocks = buffer.split(/\r?\n\r?\n/);
      buffer = blocks.pop() ?? '';
      blocks.forEach(emitBlock);
    }
    const tail = buffer + decoder.decode();
    if (tail.trim()) emitBlock(tail);
    if (!receivedTerminal) {
      throw new ApiError('流式响应意外中断，未收到完成事件。请点击重试或查看服务端日志。', {
        status: 502,
        code: 'AI_V2_STREAM_INTERRUPTED',
      });
    }
  } catch (err) {
    if (err instanceof StaleSessionError || err instanceof ApiError) throw err;
    if (sessionSignal.aborted) throw new StaleSessionError();
    if (options.signal?.aborted || (err instanceof DOMException && err.name === 'AbortError')) {
      throw new DOMException('已取消当前流式请求', 'AbortError');
    }
    const detail = err instanceof Error && err.message ? `：${err.message}` : '';
    throw new ApiError(`流式响应读取中断${detail}`, {
      status: 502,
      code: 'AI_V2_STREAM_READ_ERROR',
    });
  } finally {
    cleanup();
    try {
      reader.releaseLock();
    } catch {
      // ignore
    }
  }
}
