export type CameraVendor = 'all' | 'huaray' | 'hikvision';

export type CameraTriggerMode = 'Software' | 'External' | 'Continuous';

export type CameraHardwareTriggerSource = 'Line0' | 'Line1' | 'Line2' | 'Line3';

export type CameraSoftwareTriggerSource =
  | 'Manual'
  | 'EnterPhotoelectric'
  | 'SerialPhotoelectric';

export type CameraPixelFormat =
  | 'Mono8'
  | 'RGB8'
  | 'BGR8'
  | 'BayerRG8'
  | 'BayerGB8'
  | 'BayerGR8'
  | 'BayerBG8';

export const CAMERA_PIXEL_FORMATS: ReadonlyArray<{ value: CameraPixelFormat; label: string }> = [
  { value: 'Mono8', label: 'Mono8 / 黑白' },
  { value: 'RGB8', label: 'RGB8 / 彩色 RGB' },
  { value: 'BGR8', label: 'BGR8 / 彩色 BGR' },
  { value: 'BayerRG8', label: 'BayerRG8' },
  { value: 'BayerGB8', label: 'BayerGB8' },
  { value: 'BayerGR8', label: 'BayerGR8' },
  { value: 'BayerBG8', label: 'BayerBG8' },
];

export const CAMERA_TRIGGER_MODES: ReadonlyArray<{ value: CameraTriggerMode; label: string }> = [
  { value: 'Software', label: '软件触发 (Software)' },
  { value: 'External', label: '外触发 (External)' },
  { value: 'Continuous', label: '连续采集 (Continuous)' },
];

export const CAMERA_HARDWARE_TRIGGER_SOURCES: ReadonlyArray<CameraHardwareTriggerSource> = [
  'Line0',
  'Line1',
  'Line2',
  'Line3',
];

export const CAMERA_SOFTWARE_TRIGGER_SOURCES: ReadonlyArray<{
  value: CameraSoftwareTriggerSource;
  label: string;
}> = [
  { value: 'Manual', label: '手动 / API 软件触发' },
  { value: 'EnterPhotoelectric', label: '回车光电触发（USB）' },
  { value: 'SerialPhotoelectric', label: '串口光电触发（COM）' },
];

export interface CameraBindingConfig {
  id: string;
  displayName: string;
  description: string;
  deviceId?: string;
  serialNumber: string;
  ipAddress: string;
  manufacturer: string;
  modelName: string;
  interfaceType: string;
  isEnabled: boolean;
  exposureTimeUs: number;
  gainDb: number;
  pixelFormat: CameraPixelFormat;
  triggerMode: CameraTriggerMode;
  hardwareTriggerSource: CameraHardwareTriggerSource;
  softwareTriggerSource: CameraSoftwareTriggerSource;
  enterPhotoelectricDebounceMs: number;
  enterPhotoelectricTimeoutMs: number;
  ignoreEnterTriggerWhileBusy: boolean;
  enterPhotoelectricDeviceId: string;
  serialPhotoelectricPortName: string;
  serialPhotoelectricBaudRate: number;
  serialPhotoelectricDebounceMs: number;
  serialPhotoelectricTimeoutMs: number;
  ignoreSerialPhotoelectricTriggerWhileBusy: boolean;
  targetFrameRateFps: number;
  connectionStatus?: string | null;
  isOnline?: boolean | null;
  hasDuplicateDeviceId?: boolean;
  conflictReason?: string | null;
}

export interface UpdateCameraBindingsRequest {
  bindings: CameraBindingConfig[];
  activeCameraId: string;
  expectedRevision?: number;
}

export interface UpdateCameraBindingsResponse {
  message?: string;
  revision?: number;
  noOp?: boolean;
  bindings?: CameraBindingConfig[];
  activeCameraId?: string;
}

export interface DiscoveredCameraInfo {
  cameraId: string;
  name: string;
  ipAddress: string;
  manufacturer: string;
  model: string;
  connectionType: string;
  isConnected: boolean;
}

export interface CameraDiscoveryDiagnostics {
  sdkLoaded: boolean;
  sdkPath?: string | null;
  sdkLoadError?: string | null;
  enumerateDetail?: string | null;
  message: string;
}

export interface CameraDiscoveryResult {
  vendor: CameraVendor;
  devices: DiscoveredCameraInfo[];
  diagnostics: CameraDiscoveryDiagnostics | null;
}

export interface ContinuousPreviewSession {
  sessionId: string;
  cameraBindingId: string;
  triggerMode: CameraTriggerMode;
  targetFrameRateFps: number;
  expiresAtUtc: string;
  heartbeatIntervalMs: number;
}

export interface ContinuousPreviewHeartbeatResponse {
  sessionId: string;
  expiresAtUtc: string;
}

export interface CameraFrameResult {
  imageUrl: string;
  cameraBindingId: string;
  width: number | null;
  height: number | null;
  sequence: number | null;
  triggerMode?: string;
  triggerSource?: string;
}

export interface SoftTriggerCaptureRequest {
  cameraBindingId: string;
  acceptPendingEnterSignalAfterUtc?: string | null;
}

export interface TriggerDeviceLearnRequest {
  timeoutMs?: number;
}

export interface TriggerDeviceLearnResult {
  deviceId: string;
  timestampUtc: string;
}

export interface SerialPhotoelectricPortInfo {
  portName: string;
  displayName: string;
  isRecommended: boolean;
}

export interface SerialPhotoelectricTestRequest {
  cameraBindingId: string;
  expectedRevision?: number;
}

export interface SerialPhotoelectricTestResult {
  message?: string;
  source?: string;
  portName: string;
  timestampUtc?: string;
}

export interface CameraValidationResult {
  ok: boolean;
  message?: string;
}

function clampInt(value: unknown, fallback: number, min: number, max: number): number {
  const num = Number.parseInt(String(value ?? ''), 10);
  if (!Number.isFinite(num)) return fallback;
  return Math.max(min, Math.min(max, num));
}

export function normalizeCameraPixelFormat(raw: unknown): CameraPixelFormat {
  const normalized = String(raw ?? '').trim().toLowerCase();
  const matched = CAMERA_PIXEL_FORMATS.find((item) => item.value.toLowerCase() === normalized);
  return matched ? matched.value : 'Mono8';
}

export function normalizeCameraTriggerMode(raw: unknown): CameraTriggerMode {
  const normalized = String(raw ?? '').trim().toLowerCase();
  if (normalized === 'external' || normalized === 'hardware') return 'External';
  if (normalized === 'continuous') return 'Continuous';
  return 'Software';
}

export function normalizeHardwareTriggerSource(raw: unknown): CameraHardwareTriggerSource {
  const normalized = String(raw ?? '').trim().toLowerCase();
  const matched = CAMERA_HARDWARE_TRIGGER_SOURCES.find((item) => item.toLowerCase() === normalized);
  return matched ?? 'Line0';
}

export function normalizeSoftwareTriggerSource(raw: unknown): CameraSoftwareTriggerSource {
  const normalized = String(raw ?? '').trim().toLowerCase();
  if (normalized === 'enterphotoelectric') return 'EnterPhotoelectric';
  if (normalized === 'serialphotoelectric') return 'SerialPhotoelectric';
  return 'Manual';
}

export function normalizeCameraBinding(raw: Record<string, unknown>): CameraBindingConfig {
  const exposureRaw = Number(raw.exposureTimeUs ?? raw.ExposureTimeUs);
  const gainRaw = Number(raw.gainDb ?? raw.GainDb);
  const serialNumber = String(
    raw.serialNumber ?? raw.SerialNumber ?? raw.deviceId ?? raw.DeviceId ?? ''
  ).trim();
  const statusRaw = raw.connectionStatus ?? raw.ConnectionStatus ?? raw.status ?? raw.Status;
  const ignoreEnterRaw = raw.ignoreEnterTriggerWhileBusy ?? raw.IgnoreEnterTriggerWhileBusy;
  const ignoreSerialRaw =
    raw.ignoreSerialPhotoelectricTriggerWhileBusy ?? raw.IgnoreSerialPhotoelectricTriggerWhileBusy;
  const isEnabledRaw = raw.isEnabled ?? raw.IsEnabled;
  const isOnlineRaw = raw.isOnline ?? raw.IsOnline;
  const conflictRaw = raw.conflictReason ?? raw.ConflictReason;

  return {
    id: String(raw.id ?? raw.Id ?? '').trim(),
    displayName: String(raw.displayName ?? raw.DisplayName ?? 'Camera').trim() || 'Camera',
    description: String(raw.description ?? raw.Description ?? '').trim(),
    deviceId: serialNumber || undefined,
    serialNumber,
    ipAddress: String(raw.ipAddress ?? raw.IpAddress ?? '').trim(),
    manufacturer: String(raw.manufacturer ?? raw.Manufacturer ?? 'Huaray').trim() || 'Huaray',
    modelName: String(raw.modelName ?? raw.ModelName ?? '').trim(),
    interfaceType: String(raw.interfaceType ?? raw.InterfaceType ?? '').trim(),
    isEnabled: isEnabledRaw !== false,
    exposureTimeUs: Number.isFinite(exposureRaw) && exposureRaw > 0 ? exposureRaw : 5000,
    gainDb: Number.isFinite(gainRaw) && gainRaw >= 0 ? gainRaw : 1.0,
    pixelFormat: normalizeCameraPixelFormat(raw.pixelFormat ?? raw.PixelFormat),
    triggerMode: normalizeCameraTriggerMode(raw.triggerMode ?? raw.TriggerMode),
    hardwareTriggerSource: normalizeHardwareTriggerSource(
      raw.hardwareTriggerSource ?? raw.HardwareTriggerSource
    ),
    softwareTriggerSource: normalizeSoftwareTriggerSource(
      raw.softwareTriggerSource ?? raw.SoftwareTriggerSource
    ),
    enterPhotoelectricDebounceMs: clampInt(
      raw.enterPhotoelectricDebounceMs ?? raw.EnterPhotoelectricDebounceMs,
      200,
      0,
      5000
    ),
    enterPhotoelectricTimeoutMs: clampInt(
      raw.enterPhotoelectricTimeoutMs ?? raw.EnterPhotoelectricTimeoutMs,
      30000,
      100,
      600000
    ),
    ignoreEnterTriggerWhileBusy: ignoreEnterRaw !== false,
    enterPhotoelectricDeviceId: String(
      raw.enterPhotoelectricDeviceId ?? raw.EnterPhotoelectricDeviceId ?? ''
    ).trim(),
    serialPhotoelectricPortName: String(
      raw.serialPhotoelectricPortName ?? raw.SerialPhotoelectricPortName ?? ''
    ).trim(),
    serialPhotoelectricBaudRate: clampInt(
      raw.serialPhotoelectricBaudRate ?? raw.SerialPhotoelectricBaudRate,
      9600,
      1,
      10000000
    ),
    serialPhotoelectricDebounceMs: clampInt(
      raw.serialPhotoelectricDebounceMs ?? raw.SerialPhotoelectricDebounceMs,
      200,
      0,
      5000
    ),
    serialPhotoelectricTimeoutMs: clampInt(
      raw.serialPhotoelectricTimeoutMs ?? raw.SerialPhotoelectricTimeoutMs,
      30000,
      100,
      600000
    ),
    ignoreSerialPhotoelectricTriggerWhileBusy: ignoreSerialRaw !== false,
    targetFrameRateFps: clampInt(
      raw.targetFrameRateFps ?? raw.TargetFrameRateFps,
      30,
      1,
      120
    ),
    connectionStatus: typeof statusRaw === 'string' && statusRaw.trim() ? statusRaw.trim() : null,
    isOnline: typeof isOnlineRaw === 'boolean' ? isOnlineRaw : null,
    hasDuplicateDeviceId: Boolean(raw.hasDuplicateDeviceId ?? raw.HasDuplicateDeviceId ?? false),
    conflictReason: typeof conflictRaw === 'string' && conflictRaw.trim() ? conflictRaw.trim() : null,
  };
}

export function createFileCameraBinding(options: {
  displayName?: string;
  imagePathOrDeviceId?: string;
  existingCount?: number;
} = {}): CameraBindingConfig {
  const idx = (options.existingCount ?? 0) + 1;
  const serial = (options.imagePathOrDeviceId ?? '').trim() || `file-cam-${idx}`;
  return {
    id: `cam_file_${Date.now().toString(36)}`,
    displayName: (options.displayName ?? '').trim() || `虚拟文件相机 ${idx}`,
    description: '本地图像文件模拟相机',
    deviceId: serial,
    serialNumber: serial,
    ipAddress: 'local',
    manufacturer: 'FileCamera',
    modelName: 'FileCamera',
    interfaceType: 'File',
    isEnabled: true,
    exposureTimeUs: 5000,
    gainDb: 1.0,
    pixelFormat: 'Mono8',
    triggerMode: 'Software',
    hardwareTriggerSource: 'Line0',
    softwareTriggerSource: 'Manual',
    enterPhotoelectricDebounceMs: 200,
    enterPhotoelectricTimeoutMs: 30000,
    ignoreEnterTriggerWhileBusy: true,
    enterPhotoelectricDeviceId: '',
    serialPhotoelectricPortName: '',
    serialPhotoelectricBaudRate: 9600,
    serialPhotoelectricDebounceMs: 200,
    serialPhotoelectricTimeoutMs: 30000,
    ignoreSerialPhotoelectricTriggerWhileBusy: true,
    targetFrameRateFps: 30,
  };
}

export function createCameraBindingFromDevice(
  device: DiscoveredCameraInfo,
  displayName: string
): CameraBindingConfig {
  return {
    id: `cam_${Date.now().toString(36)}`,
    displayName: displayName.trim() || device.name || device.cameraId || 'Camera',
    description: '',
    serialNumber: device.cameraId.trim(),
    ipAddress: device.ipAddress.trim(),
    manufacturer: device.manufacturer.trim() || 'Huaray',
    modelName: device.model.trim(),
    interfaceType: device.connectionType.trim(),
    isEnabled: true,
    exposureTimeUs: 5000,
    gainDb: 1.0,
    pixelFormat: 'Mono8',
    triggerMode: 'Software',
    hardwareTriggerSource: 'Line0',
    softwareTriggerSource: 'Manual',
    enterPhotoelectricDebounceMs: 200,
    enterPhotoelectricTimeoutMs: 30000,
    ignoreEnterTriggerWhileBusy: true,
    enterPhotoelectricDeviceId: '',
    serialPhotoelectricPortName: '',
    serialPhotoelectricBaudRate: 9600,
    serialPhotoelectricDebounceMs: 200,
    serialPhotoelectricTimeoutMs: 30000,
    ignoreSerialPhotoelectricTriggerWhileBusy: true,
    targetFrameRateFps: 30,
    connectionStatus: device.isConnected ? 'Connected' : 'Online',
  };
}

export function parseCameraRevision(raw: Record<string, unknown> | null | undefined): number | null {
  if (!raw) return null;
  const parsed = Number(raw.revision ?? raw.Revision ?? raw.actualRevision ?? raw.ActualRevision);
  return Number.isSafeInteger(parsed) && parsed >= 0 ? parsed : null;
}

export function normalizeDiscoveredCamera(raw: Record<string, unknown>): DiscoveredCameraInfo {
  return {
    cameraId: String(raw.cameraId ?? raw.CameraId ?? '').trim(),
    name: String(raw.name ?? raw.Name ?? raw.model ?? raw.Model ?? '').trim(),
    ipAddress: String(raw.ipAddress ?? raw.IpAddress ?? '').trim(),
    manufacturer: String(raw.manufacturer ?? raw.Manufacturer ?? '').trim(),
    model: String(raw.model ?? raw.Model ?? '').trim(),
    connectionType: String(raw.connectionType ?? raw.ConnectionType ?? '').trim(),
    isConnected: Boolean(raw.isConnected ?? raw.IsConnected ?? false),
  };
}

export function normalizeSerialPhotoelectricPort(
  raw: Record<string, unknown>
): SerialPhotoelectricPortInfo | null {
  const portName = String(raw.portName ?? raw.PortName ?? '').trim().toUpperCase();
  if (!portName) return null;
  return {
    portName,
    displayName: String(raw.displayName ?? raw.DisplayName ?? portName).trim() || portName,
    isRecommended: Boolean(raw.isRecommended ?? raw.IsRecommended ?? false),
  };
}

export function normalizeSerialPhotoelectricPortList(raw: unknown): SerialPhotoelectricPortInfo[] {
  const obj = raw && typeof raw === 'object' ? (raw as Record<string, unknown>) : null;
  const list = Array.isArray(raw) ? raw : ((obj?.ports ?? obj?.Ports ?? []) as unknown[]);
  return list
    .filter((item): item is Record<string, unknown> => Boolean(item && typeof item === 'object'))
    .map(normalizeSerialPhotoelectricPort)
    .filter((item): item is SerialPhotoelectricPortInfo => item !== null);
}

export function normalizeCameraDiscoveryResult(
  vendor: CameraVendor,
  raw: unknown
): CameraDiscoveryResult {
  const obj = !Array.isArray(raw) && raw && typeof raw === 'object' ? (raw as Record<string, unknown>) : null;
  const rawDevices = Array.isArray(raw) ? raw : ((obj?.devices ?? obj?.Devices ?? []) as unknown[]);
  const devices = rawDevices
    .filter((d): d is Record<string, unknown> => Boolean(d && typeof d === 'object'))
    .map(normalizeDiscoveredCamera);
  const rawDiag = (obj?.diagnostics ?? obj?.Diagnostics ?? null) as Record<string, unknown> | null;
  const diagnostics: CameraDiscoveryDiagnostics | null = rawDiag
    ? {
        sdkLoaded: Boolean(rawDiag.sdkLoaded ?? rawDiag.SdkLoaded ?? false),
        sdkPath: (rawDiag.sdkPath ?? rawDiag.SdkPath ?? null) as string | null,
        sdkLoadError: (rawDiag.sdkLoadError ?? rawDiag.SdkLoadError ?? null) as string | null,
        enumerateDetail: (rawDiag.enumerateDetail ?? rawDiag.EnumerateDetail ?? null) as string | null,
        message: String(rawDiag.message ?? rawDiag.Message ?? ''),
      }
    : null;
  return { vendor, devices, diagnostics };
}

export function normalizeContinuousPreviewSession(
  raw: Record<string, unknown>,
  fallbackBindingId: string
): ContinuousPreviewSession {
  const fpsRaw = Number(raw?.targetFrameRateFps ?? raw?.TargetFrameRateFps);
  const hbRaw = Number(raw?.heartbeatIntervalMs ?? raw?.HeartbeatIntervalMs);
  return {
    sessionId: String(raw?.sessionId ?? raw?.SessionId ?? '').trim(),
    cameraBindingId: String(raw?.cameraBindingId ?? raw?.CameraBindingId ?? fallbackBindingId),
    triggerMode: normalizeCameraTriggerMode(raw?.triggerMode ?? raw?.TriggerMode),
    targetFrameRateFps: Number.isFinite(fpsRaw) ? fpsRaw : 30,
    expiresAtUtc: String(raw?.expiresAtUtc ?? raw?.ExpiresAtUtc ?? ''),
    heartbeatIntervalMs: Math.max(1000, Math.min(30000, Math.floor(Number.isFinite(hbRaw) ? hbRaw : 10000))),
  };
}

export function buildCameraFrameFromHeaders(
  imageUrl: string,
  headers: Headers,
  defaults: { cameraBindingId: string; triggerMode?: string; includeSequence?: boolean }
): CameraFrameResult {
  const toNum = (val: string | null) => {
    const n = Number(val);
    return val !== null && Number.isFinite(n) ? n : null;
  };
  return {
    imageUrl,
    cameraBindingId: headers.get('X-Camera-Id') ?? defaults.cameraBindingId,
    width: toNum(headers.get('X-Image-Width')),
    height: toNum(headers.get('X-Image-Height')),
    sequence: defaults.includeSequence ? toNum(headers.get('X-Frame-Sequence')) : null,
    triggerMode: headers.get('X-Trigger-Mode') ?? defaults.triggerMode,
    triggerSource: headers.get('X-Trigger-Source') ?? undefined,
  };
}

export function syncSavedCameraBindings(
  returnedRaw: unknown,
  fallbackList: CameraBindingConfig[],
  previousList: CameraBindingConfig[]
): CameraBindingConfig[] {
  if (!Array.isArray(returnedRaw)) return fallbackList;
  const statusMap = new Map(previousList.map((item) => [item.id, item.connectionStatus ?? null]));
  return returnedRaw
    .filter((item): item is Record<string, unknown> => Boolean(item && typeof item === 'object'))
    .map((item) => {
      const norm = normalizeCameraBinding(item);
      if (!norm.connectionStatus && statusMap.has(norm.id)) {
        norm.connectionStatus = statusMap.get(norm.id) ?? null;
      }
      return norm;
    });
}

export function getCameraTriggerSummary(binding: CameraBindingConfig): string {
  if (binding.triggerMode === 'External') return `外触发 (${binding.hardwareTriggerSource})`;
  if (binding.triggerMode === 'Continuous') return `连续采集 (${binding.targetFrameRateFps} fps)`;
  if (binding.softwareTriggerSource === 'EnterPhotoelectric') return '回车光电触发';
  if (binding.softwareTriggerSource === 'SerialPhotoelectric') return '串口光电触发';
  return '软件触发';
}

export function validateCameraParameterDraft(draft: CameraBindingConfig): CameraValidationResult {
  if (!draft.displayName.trim()) {
    return { ok: false, message: '相机名称不能为空。' };
  }
  if (!Number.isFinite(draft.exposureTimeUs) || draft.exposureTimeUs < 10 || draft.exposureTimeUs > 1000000) {
    return { ok: false, message: '曝光时间需在 10 - 1000000 µs 范围内。' };
  }
  if (!Number.isFinite(draft.gainDb) || draft.gainDb < 0 || draft.gainDb > 24) {
    return { ok: false, message: '增益需在 0.0 - 24.0 dB 范围内。' };
  }
  if (
    !Number.isInteger(draft.enterPhotoelectricDebounceMs) ||
    draft.enterPhotoelectricDebounceMs < 0 ||
    draft.enterPhotoelectricDebounceMs > 5000
  ) {
    return { ok: false, message: '回车防抖时间需在 0 - 5000 ms 范围内。' };
  }
  if (
    !Number.isInteger(draft.enterPhotoelectricTimeoutMs) ||
    draft.enterPhotoelectricTimeoutMs < 100 ||
    draft.enterPhotoelectricTimeoutMs > 600000
  ) {
    return { ok: false, message: '回车等待超时需在 100 - 600000 ms 范围内。' };
  }
  if (!Number.isInteger(draft.serialPhotoelectricBaudRate) || draft.serialPhotoelectricBaudRate <= 0) {
    return { ok: false, message: '串口波特率必须是大于 0 的整数。' };
  }
  if (
    !Number.isInteger(draft.serialPhotoelectricDebounceMs) ||
    draft.serialPhotoelectricDebounceMs < 0 ||
    draft.serialPhotoelectricDebounceMs > 5000
  ) {
    return { ok: false, message: '串口防抖时间需在 0 - 5000 ms 范围内。' };
  }
  if (
    !Number.isInteger(draft.serialPhotoelectricTimeoutMs) ||
    draft.serialPhotoelectricTimeoutMs < 100 ||
    draft.serialPhotoelectricTimeoutMs > 600000
  ) {
    return { ok: false, message: '串口等待超时需在 100 - 600000 ms 范围内。' };
  }
  if (
    draft.triggerMode === 'Software' &&
    draft.softwareTriggerSource === 'SerialPhotoelectric' &&
    !/^COM\d+$/i.test(draft.serialPhotoelectricPortName.trim())
  ) {
    return { ok: false, message: '串口光电触发需要填写类似 COM3 的串口号。' };
  }
  if (
    draft.triggerMode !== 'Software' &&
    (!Number.isInteger(draft.targetFrameRateFps) || draft.targetFrameRateFps < 1 || draft.targetFrameRateFps > 120)
  ) {
    return { ok: false, message: '采集帧率需在 1 - 120 fps 范围内。' };
  }
  return { ok: true };
}
