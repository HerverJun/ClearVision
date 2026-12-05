import { defineStore } from 'pinia';
import { computed, ref, type Ref } from 'vue';
import { apiClient, ApiError, isStaleSessionError } from '@/lib/apiClient';
import {
  buildCameraFrameFromHeaders, normalizeCameraBinding, normalizeCameraDiscoveryResult,
  normalizeContinuousPreviewSession, normalizeSerialPhotoelectricPortList, parseCameraRevision,
  syncSavedCameraBindings,
  type CameraBindingConfig, type CameraDiscoveryDiagnostics, type CameraDiscoveryResult,
  type CameraFrameResult, type CameraVendor, type ContinuousPreviewHeartbeatResponse,
  type ContinuousPreviewSession, type DiscoveredCameraInfo, type SerialPhotoelectricPortInfo,
  type SerialPhotoelectricTestResult, type TriggerDeviceLearnResult, type UpdateCameraBindingsResponse,
} from '@/types/camera';

const DISCOVER_ENDPOINTS: Readonly<Record<CameraVendor, string>> = {
  all: '/cameras/discover', huaray: '/cameras/discover/huaray', hikvision: '/cameras/discover/hikvision',
};

async function runWithFlag<T>(flag: Ref<boolean>, task: () => Promise<T>): Promise<T> {
  flag.value = true;
  try { return await task(); } finally { flag.value = false; }
}

export const useCameraStore = defineStore('camera', () => {
  const bindings = ref<CameraBindingConfig[]>([]);
  const activeCameraId = ref('');
  const selectedBindingId = ref<string | null>(null);
  const configRevision = ref<number | null>(null);
  const discoveredDevices = ref<DiscoveredCameraInfo[]>([]);
  const discoveryDiagnostics = ref<CameraDiscoveryDiagnostics | null>(null);
  const lastDiscoverVendor = ref<CameraVendor | null>(null);
  const serialPorts = ref<SerialPhotoelectricPortInfo[]>([]);
  const serialPortsLoaded = ref(false);
  const previewSession = ref<ContinuousPreviewSession | null>(null);
  const previewRunning = ref(false);
  const previewFrame = ref<CameraFrameResult | null>(null);
  const previewError = ref('');
  const actualFps = ref<number | null>(null);

  const loadingBindings = ref(false);
  const savingBindings = ref(false);
  const discovering = ref(false);
  const capturing = ref(false);
  const learningEnterDevice = ref(false);
  const loadingSerialPorts = ref(false);
  const testingSerialPhotoelectric = ref(false);
  const busyFlags = [
    loadingBindings, savingBindings, discovering, capturing,
    learningEnterDevice, loadingSerialPorts, testingSerialPhotoelectric,
  ];

  const timers: Record<'heartbeat' | 'poll', ReturnType<typeof setTimeout> | null> = { heartbeat: null, poll: null };
  let previewAbortController: AbortController | null = null;
  let previewRunToken = 0;
  let frameTimestamps: number[] = [];

  const selectedBinding = computed(() => bindings.value.find((item) => item.id === selectedBindingId.value) ?? null);

  function revokeCurrentFrameUrl(): void {
    const url = previewFrame.value?.imageUrl;
    if (url && typeof URL !== 'undefined' && typeof URL.revokeObjectURL === 'function') URL.revokeObjectURL(url);
  }

  function tearDownPreviewLocal(): string {
    previewRunToken += 1;
    if (timers.heartbeat !== null) { clearTimeout(timers.heartbeat); timers.heartbeat = null; }
    if (timers.poll !== null) { clearTimeout(timers.poll); timers.poll = null; }
    previewAbortController?.abort();
    previewAbortController = null;
    previewRunning.value = false;
    actualFps.value = null;
    frameTimestamps = [];
    const activeSessionId = previewSession.value?.sessionId ?? '';
    previewSession.value = null;
    return activeSessionId;
  }

  function resolveActiveId(list: CameraBindingConfig[], preferred?: string): string {
    const target = (preferred ?? activeCameraId.value ?? selectedBindingId.value ?? '').trim();
    return target && list.some((b) => b.id === target) ? target : (list[0]?.id ?? '');
  }

  async function ensureRevision(explicit?: number): Promise<number | undefined> {
    if (explicit !== undefined) return explicit;
    if (configRevision.value !== null) return configRevision.value;
    const rev = parseCameraRevision(await apiClient.get<Record<string, unknown>>('/settings').catch(() => null));
    if (rev !== null) configRevision.value = rev;
    return rev ?? undefined;
  }

  function applyFrameBlob(
    blob: Blob,
    headers: Headers,
    defaults: { cameraBindingId: string; triggerMode?: string; includeSequence?: boolean }
  ): CameraFrameResult {
    if (!blob || blob.size === 0) throw new ApiError('相机预览接口未返回图像数据');
    const imageUrl = URL.createObjectURL(blob);
    revokeCurrentFrameUrl();
    const frame = buildCameraFrameFromHeaders(imageUrl, headers, defaults);
    previewFrame.value = frame;
    previewError.value = '';
    return frame;
  }

  function loadBindings(): Promise<CameraBindingConfig[]> {
    return runWithFlag(loadingBindings, async () => {
      const [rawBindings, settings] = await Promise.all([
        apiClient.get<Record<string, unknown>[]>('/cameras/bindings'),
        apiClient.get<Record<string, unknown>>('/settings').catch(() => null),
      ]);
      const normalized = Array.isArray(rawBindings) ? rawBindings.map(normalizeCameraBinding) : [];
      bindings.value = normalized;
      const rev = parseCameraRevision(settings);
      if (rev !== null) configRevision.value = rev;
      const settingsActive = String(settings?.activeCameraId ?? settings?.ActiveCameraId ?? '').trim();
      activeCameraId.value = resolveActiveId(normalized, settingsActive || activeCameraId.value);
      if (selectedBindingId.value && !normalized.some((b) => b.id === selectedBindingId.value)) selectedBindingId.value = null;
      if (!selectedBindingId.value && normalized.length > 0) selectedBindingId.value = activeCameraId.value || normalized[0]!.id;
      return bindings.value;
    });
  }

  function saveBindings(options?: {
    bindings?: CameraBindingConfig[]; activeCameraId?: string; expectedRevision?: number;
  }): Promise<UpdateCameraBindingsResponse> {
    return runWithFlag(savingBindings, async () => {
      const nextList = (options?.bindings ?? bindings.value).map((item) =>
        normalizeCameraBinding(item as unknown as Record<string, unknown>)
      );
      const nextActiveId = resolveActiveId(nextList, options?.activeCameraId);
      const expectedRevision = await ensureRevision(options?.expectedRevision);
      const result = await apiClient.put<Record<string, unknown>>('/cameras/bindings', {
        bindings: nextList,
        activeCameraId: nextActiveId,
        ...(expectedRevision !== undefined ? { expectedRevision } : {}),
      });
      const rev = parseCameraRevision(result);
      if (rev !== null) configRevision.value = rev;
      const synced = syncSavedCameraBindings(result?.bindings ?? result?.Bindings, nextList, bindings.value);
      bindings.value = synced;
      activeCameraId.value = resolveActiveId(synced, String(result?.activeCameraId ?? result?.ActiveCameraId ?? nextActiveId).trim());
      if (selectedBindingId.value && !synced.some((b) => b.id === selectedBindingId.value)) selectedBindingId.value = synced[0]?.id ?? null;
      return {
        message: String(result?.message ?? result?.Message ?? ''),
        revision: rev ?? undefined,
        noOp: Boolean(result?.noOp ?? result?.NoOp ?? false),
        bindings: synced,
        activeCameraId: activeCameraId.value,
      };
    });
  }

  function discoverCameras(vendor: CameraVendor = 'all'): Promise<CameraDiscoveryResult> {
    return runWithFlag(discovering, async () => {
      const result = normalizeCameraDiscoveryResult(vendor, await apiClient.get<unknown>(DISCOVER_ENDPOINTS[vendor]));
      discoveredDevices.value = result.devices;
      discoveryDiagnostics.value = result.diagnostics;
      lastDiscoverVendor.value = vendor;
      return result;
    });
  }

  async function heartbeatPreview(sessionId?: string): Promise<ContinuousPreviewHeartbeatResponse> {
    const targetId = (sessionId ?? previewSession.value?.sessionId ?? '').trim();
    if (!targetId) throw new ApiError('当前没有活动的连续预览会话');
    const raw = await apiClient.post<Record<string, unknown>>('/cameras/continuous-preview/heartbeat', { sessionId: targetId });
    const res: ContinuousPreviewHeartbeatResponse = {
      sessionId: String(raw?.sessionId ?? raw?.SessionId ?? targetId),
      expiresAtUtc: String(raw?.expiresAtUtc ?? raw?.ExpiresAtUtc ?? ''),
    };
    if (previewSession.value?.sessionId === targetId && res.expiresAtUtc) {
      previewSession.value = { ...previewSession.value, expiresAtUtc: res.expiresAtUtc };
    }
    return res;
  }

  async function pollPreviewFrame(sessionId?: string, signal?: AbortSignal): Promise<CameraFrameResult | null> {
    const targetId = (sessionId ?? previewSession.value?.sessionId ?? '').trim();
    if (!targetId) throw new ApiError('当前没有活动的连续预览会话');
    const tokenAtStart = previewRunToken;
    const controller = new AbortController();
    previewAbortController = controller;
    const onExternalAbort = () => controller.abort();
    signal?.addEventListener('abort', onExternalAbort, { once: true });
    try {
      const cacheKey = `${Date.now()}-${Math.random().toString(36).slice(2, 8)}`;
      const { blob, headers } = await apiClient.getBlob(
        `/cameras/continuous-preview/frame/${encodeURIComponent(targetId)}?_=${cacheKey}`,
        { signal: controller.signal }
      );
      if (tokenAtStart !== previewRunToken) return null;
      const frame = applyFrameBlob(blob, headers, {
        cameraBindingId: previewSession.value?.cameraBindingId ?? '',
        triggerMode: previewSession.value?.triggerMode,
        includeSequence: true,
      });
      const now = Date.now();
      frameTimestamps.push(now);
      while (frameTimestamps.length > 1 && now - frameTimestamps[0]! > 3000) frameTimestamps.shift();
      const elapsed = frameTimestamps.length > 1 ? now - frameTimestamps[0]! : 0;
      actualFps.value = elapsed > 0 ? ((frameTimestamps.length - 1) * 1000) / elapsed : null;
      return frame;
    } finally {
      signal?.removeEventListener('abort', onExternalAbort);
      if (previewAbortController === controller) previewAbortController = null;
    }
  }

  function scheduleLoop(
    slot: 'heartbeat' | 'poll', delayMs: number, runToken: number,
    task: () => Promise<unknown>, options: { fallbackMsg: string; stopOnError?: boolean }
  ): void {
    if (runToken !== previewRunToken || !previewRunning.value) return;
    timers[slot] = setTimeout(async () => {
      timers[slot] = null;
      if (runToken !== previewRunToken || !previewRunning.value) return;
      try {
        await task();
      } catch (err) {
        if (runToken !== previewRunToken || isStaleSessionError(err) || (err instanceof DOMException && err.name === 'AbortError')) return;
        previewError.value = err instanceof Error ? err.message : options.fallbackMsg;
        if (options.stopOnError) { await stopContinuousPreview(); return; }
      }
      scheduleLoop(slot, delayMs, runToken, task, options);
    }, delayMs);
  }

  async function startContinuousPreview(
    cameraBindingId: string, options?: { autoPoll?: boolean; pollIntervalMs?: number }
  ): Promise<ContinuousPreviewSession> {
    await stopContinuousPreview();
    const runToken = ++previewRunToken;
    previewError.value = '';
    const raw = await apiClient.post<Record<string, unknown>>('/cameras/continuous-preview/start', { cameraBindingId });
    const session = normalizeContinuousPreviewSession(raw, cameraBindingId);
    if (runToken !== previewRunToken) {
      if (session.sessionId) await apiClient.post('/cameras/continuous-preview/stop', { sessionId: session.sessionId }).catch(() => {});
      return session;
    }
    previewSession.value = session;
    previewRunning.value = true;
    scheduleLoop('heartbeat', session.heartbeatIntervalMs, runToken, () => heartbeatPreview(session.sessionId), { fallbackMsg: '预览心跳失败' });
    if (options?.autoPoll !== false) {
      scheduleLoop('poll', Math.max(0, options?.pollIntervalMs ?? 80), runToken, () => pollPreviewFrame(session.sessionId), { fallbackMsg: '拉取预览帧失败', stopOnError: true });
    }
    return session;
  }

  async function stopContinuousPreview(): Promise<void> {
    const activeSessionId = tearDownPreviewLocal();
    if (activeSessionId) await apiClient.post('/cameras/continuous-preview/stop', { sessionId: activeSessionId }).catch(() => {});
  }

  async function softTriggerCapture(
    cameraBindingId: string, options?: { acceptPendingEnterSignalAfterUtc?: string | null; signal?: AbortSignal }
  ): Promise<CameraFrameResult> {
    if (previewRunning.value) await stopContinuousPreview();
    return runWithFlag(capturing, async () => {
      const body: Record<string, unknown> = {
        cameraBindingId,
        ...(options?.acceptPendingEnterSignalAfterUtc ? { acceptPendingEnterSignalAfterUtc: options.acceptPendingEnterSignalAfterUtc } : {}),
      };
      const { blob, headers } = await apiClient.postBlob('/cameras/soft-trigger-capture', body, {
        signal: options?.signal,
      });
      return applyFrameBlob(blob, headers, { cameraBindingId, triggerMode: 'Software' });
    });
  }

  function learnEnterDevice(timeoutMs = 10000): Promise<TriggerDeviceLearnResult> {
    return runWithFlag(learningEnterDevice, async () => {
      const raw = await apiClient.post<Record<string, unknown>>('/trigger-input/learn-enter-device', { timeoutMs });
      const deviceId = String(raw?.deviceId ?? raw?.DeviceId ?? '').trim();
      if (!deviceId) throw new ApiError('未获取到 USB 回车触发设备标识');
      return { deviceId, timestampUtc: String(raw?.timestampUtc ?? raw?.TimestampUtc ?? '') };
    });
  }

  function loadSerialPorts(): Promise<SerialPhotoelectricPortInfo[]> {
    return runWithFlag(loadingSerialPorts, async () => {
      serialPorts.value = normalizeSerialPhotoelectricPortList(await apiClient.get<unknown>('/trigger-input/serial-photoelectric-ports'));
      serialPortsLoaded.value = true;
      return serialPorts.value;
    });
  }

  function testSerialPhotoelectric(cameraBindingId: string, expectedRevision?: number): Promise<SerialPhotoelectricTestResult> {
    return runWithFlag(testingSerialPhotoelectric, async () => {
      const rev = await ensureRevision(expectedRevision);
      const raw = await apiClient.post<Record<string, unknown>>('/trigger-input/test-serial-photoelectric', {
        cameraBindingId, ...(rev !== undefined ? { expectedRevision: rev } : {}),
      });
      return {
        message: String(raw?.message ?? raw?.Message ?? ''),
        source: String(raw?.source ?? raw?.Source ?? ''),
        portName: String(raw?.portName ?? raw?.PortName ?? cameraBindingId),
        timestampUtc: String(raw?.timestampUtc ?? raw?.TimestampUtc ?? ''),
      };
    });
  }

  function selectBinding(bindingId: string | null): void {
    const prevCam = previewSession.value?.cameraBindingId ?? null;
    selectedBindingId.value = bindingId;
    if (bindingId && bindings.value.some((b) => b.id === bindingId)) activeCameraId.value = bindingId;
    if (previewRunning.value && prevCam && prevCam !== bindingId) void stopContinuousPreview();
    if (prevCam && prevCam !== bindingId) previewError.value = '';
  }

  function reset(): void {
    const activeSessionId = tearDownPreviewLocal();
    revokeCurrentFrameUrl();
    if (activeSessionId) void apiClient.post('/cameras/continuous-preview/stop', { sessionId: activeSessionId }).catch(() => {});
    bindings.value = []; activeCameraId.value = ''; selectedBindingId.value = null; configRevision.value = null;
    discoveredDevices.value = []; discoveryDiagnostics.value = null; lastDiscoverVendor.value = null;
    serialPorts.value = []; serialPortsLoaded.value = false; previewFrame.value = null; previewError.value = '';
    busyFlags.forEach((flag) => { flag.value = false; });
  }

  return {
    bindings, activeCameraId, selectedBindingId, selectedBinding, configRevision,
    discoveredDevices, discoveryDiagnostics, lastDiscoverVendor, serialPorts, serialPortsLoaded,
    previewSession, previewRunning, previewFrame, previewError, actualFps,
    loadingBindings, savingBindings, discovering, capturing, learningEnterDevice, loadingSerialPorts, testingSerialPhotoelectric,
    loadBindings, saveBindings, discoverCameras, startContinuousPreview, pollPreviewFrame, heartbeatPreview,
    stopContinuousPreview, softTriggerCapture, learnEnterDevice, loadSerialPorts, testSerialPhotoelectric,
    selectBinding, reset,
  };
});
