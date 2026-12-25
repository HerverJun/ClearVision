import { computed, onBeforeUnmount, provide, ref, watch, type ComputedRef, type InjectionKey, type Ref } from 'vue';
import { ApiError, apiClient } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { useAuthStore } from '@/stores/auth';
import { useCameraStore } from '@/stores/camera';
import type { CameraBindingConfig } from '@/types/camera';
import type { ProjectFlowData } from '@/types/studio';

type LooseRecord = Record<string, unknown>;

const COMMUNICATION_OPERATOR_TYPES = new Set([
  'modbuscommunication',
  'siemenss7communication',
  'mitsubishimccommunication',
  'omronfinscommunication',
  'tcpcommunication',
]);

export interface AgentCameraCaptureContext {
  canCapture: ComputedRef<boolean>;
  cameras: ComputedRef<CameraBindingConfig[]>;
  selectedCameraId: Ref<string>;
  capturing: Ref<boolean>;
  setSelectedCameraId: (cameraBindingId: string) => void;
  captureCamera: (cameraBindingId: string) => Promise<void>;
}

export const AGENT_CAMERA_CAPTURE_KEY: InjectionKey<AgentCameraCaptureContext> = Symbol('agent-camera-capture');

export interface FlowHardwareDiffResult {
  hasDegradation: boolean;
  cameraDowngradedToFile: boolean;
  lostCameraIds: string[];
  canPreservePrimaryCamera: boolean;
  communicationRemoved: boolean;
  lostCommunicationNodes: string[];
  warnings: string[];
}

export type ApplyHardwareGuardChoice = 'cancel' | 'overwrite' | 'preserve-camera';

export interface ApplyHardwareGuardState {
  open: boolean;
  title: string;
  message: string;
  detail: string;
}

function cloneFlow(flow: ProjectFlowData | null | undefined): ProjectFlowData {
  return JSON.parse(JSON.stringify(flow ?? { operators: [], connections: [] })) as ProjectFlowData;
}

function readFlowOperators(flow: ProjectFlowData | null | undefined): LooseRecord[] {
  const rec = flow as LooseRecord | null | undefined;
  if (!rec || typeof rec !== 'object') return [];
  if (Array.isArray(rec.operators)) return rec.operators as LooseRecord[];
  if (Array.isArray(rec.Operators)) return rec.Operators as LooseRecord[];
  return [];
}

function isOperatorEnabled(op: LooseRecord): boolean {
  const isEnabled = op.isEnabled ?? op.IsEnabled;
  return isEnabled !== false && op.disabled !== true;
}

function getOperatorType(op: LooseRecord): string {
  return String(op.type ?? op.Type ?? '').trim();
}

function getOperatorParams(op: LooseRecord): LooseRecord[] {
  const raw = op.parameters ?? op.Parameters;
  return Array.isArray(raw) ? (raw as LooseRecord[]) : [];
}

function getParamName(param: LooseRecord): string {
  return String(param.name ?? param.Name ?? '').trim().toLowerCase();
}

function getParamValue(param: LooseRecord): string {
  const raw = param.value !== undefined ? param.value : param.Value;
  return raw === null || raw === undefined ? '' : String(raw).trim();
}

function setParamValue(
  params: LooseRecord[],
  name: string,
  value: string,
  fallbackMeta?: { displayName: string; dataType: string; defaultValue: string }
): void {
  const lower = name.toLowerCase();
  const existing = params.find((p) => getParamName(p) === lower);
  if (existing) {
    if ('Value' in existing && !('value' in existing)) existing.Value = value;
    else existing.value = value;
    return;
  }
  if (!fallbackMeta) return;
  params.push({
    name,
    displayName: fallbackMeta.displayName,
    dataType: fallbackMeta.dataType,
    value,
    defaultValue: fallbackMeta.defaultValue,
  });
}

function readAcquisitionCameraId(op: LooseRecord): string {
  const params = getOperatorParams(op);
  const direct = params.find((p) => getParamName(p) === 'cameraid');
  const directVal = direct ? getParamValue(direct) : '';
  if (directVal) return directVal;
  const alias = params.find((p) => getParamName(p) === 'camerabindingid');
  return alias ? getParamValue(alias) : '';
}

function readAcquisitionSourceMode(op: LooseRecord): 'camera' | 'file' {
  const params = getOperatorParams(op);
  const sourceParam = params.find((p) => getParamName(p) === 'sourcetype');
  const val = sourceParam ? getParamValue(sourceParam).toLowerCase() : '';
  return val === 'camera' ? 'camera' : 'file';
}

function listEnabledAcquisitions(flow: ProjectFlowData | null | undefined): LooseRecord[] {
  return readFlowOperators(flow).filter(
    (op) => isOperatorEnabled(op) && getOperatorType(op).toLowerCase() === 'imageacquisition'
  );
}

function extractBoundCameraIds(flow: ProjectFlowData | null | undefined): string[] {
  const ids: string[] = [];
  for (const op of listEnabledAcquisitions(flow)) {
    if (readAcquisitionSourceMode(op) !== 'camera') continue;
    const cameraId = readAcquisitionCameraId(op);
    if (cameraId && !ids.includes(cameraId)) ids.push(cameraId);
  }
  return ids;
}

function listEnabledCommunicationLabels(flow: ProjectFlowData | null | undefined): string[] {
  const labels: string[] = [];
  for (const op of readFlowOperators(flow)) {
    if (!isOperatorEnabled(op)) continue;
    const opType = getOperatorType(op);
    if (!COMMUNICATION_OPERATOR_TYPES.has(opType.toLowerCase())) continue;
    const displayName = String(op.name ?? op.Name ?? '').trim();
    const label = displayName && displayName.toLowerCase() !== opType.toLowerCase()
      ? `${displayName} (${opType})`
      : opType;
    labels.push(label);
  }
  return labels;
}

/** 筛选全局已启用且触发模式为 Software 的相机绑定列表。 */
export function listEnabledSoftwareCameras(bindings: CameraBindingConfig[]): CameraBindingConfig[] {
  return bindings.filter((item) => item.isEnabled && item.triggerMode === 'Software');
}

/** 从软触发相机列表中解析默认选中 ID（优先已有选择 / 全局活跃相机，否则取第一台）。 */
export function resolveDefaultSoftCameraId(
  softCameras: CameraBindingConfig[],
  preferredIds: Array<string | null | undefined>
): string {
  for (const candidate of preferredIds) {
    const trimmed = String(candidate ?? '').trim();
    if (trimmed && softCameras.some((cam) => cam.id === trimmed)) return trimmed;
  }
  return softCameras[0]?.id ?? '';
}

/** 人工点击触发：向后端软触发抓拍一帧并封装为 PNG File，供上传至 AI 会话样本图。 */
export async function captureSoftTriggerCameraFile(
  cameraBindingId: string,
  options: { stopPreview?: () => Promise<void> } = {}
): Promise<File> {
  const trimmedId = cameraBindingId.trim();
  if (!trimmedId) throw new ApiError('请选择可用的软触发相机');
  if (options.stopPreview) await options.stopPreview();
  const { blob } = await apiClient.postBlob('/cameras/soft-trigger-capture', { cameraBindingId: trimmedId });
  if (!blob || blob.size === 0) throw new ApiError('相机抓拍接口未返回有效图像数据');
  const safeId = trimmedId.replace(/[^a-zA-Z0-9_-]+/g, '_') || 'cam';
  return new File([blob], `camera_${safeId}_${Date.now()}.png`, { type: blob.type || 'image/png' });
}

/** 检测当前工程画布与待应用 AI 草稿之间的相机绑定降级与 PLC/TCP 通讯节点丢失差异。 */
export function analyzeFlowHardwareDiff(
  currentFlow: ProjectFlowData | null | undefined,
  candidateFlow: ProjectFlowData | null | undefined
): FlowHardwareDiffResult {
  const currentAcqs = listEnabledAcquisitions(currentFlow);
  const currentHasCameraSource = currentAcqs.some((op) => readAcquisitionSourceMode(op) === 'camera');
  const currentCameraIds = extractBoundCameraIds(currentFlow);
  const candidateAcqs = listEnabledAcquisitions(candidateFlow);
  const candidateCameraCount = candidateAcqs.filter((op) => readAcquisitionSourceMode(op) === 'camera').length;
  const candidateFileCount = candidateAcqs.filter((op) => readAcquisitionSourceMode(op) === 'file').length;
  const cameraDowngradedToFile = currentHasCameraSource && candidateCameraCount === 0;
  const canPreservePrimaryCamera =
    cameraDowngradedToFile && currentCameraIds.length === 1 && candidateFileCount > 0;

  const currentCommNodes = listEnabledCommunicationLabels(currentFlow);
  const candidateCommNodes = listEnabledCommunicationLabels(candidateFlow);
  const communicationRemoved = currentCommNodes.length > 0 && candidateCommNodes.length === 0;

  const warnings: string[] = [];
  if (cameraDowngradedToFile) {
    const suffix = candidateFileCount > 0 ? '已降级为本地文件（File）模式' : '未包含相机采集节点';
    const boundHint = currentCameraIds.length > 0 ? `：${currentCameraIds.join('、')}` : '';
    warnings.push(`相机采集变更：原画布包含相机采集源（Camera）${boundHint}，新草稿中${suffix}。`);
  }
  if (communicationRemoved) {
    warnings.push(`通讯节点变更：原画布包含已启用的通讯节点（${currentCommNodes.join('、')}），新草稿已移除全部 PLC/TCP 通讯节点。`);
  }

  return {
    hasDegradation: cameraDowngradedToFile || communicationRemoved,
    cameraDowngradedToFile,
    lostCameraIds: cameraDowngradedToFile ? currentCameraIds : [],
    canPreservePrimaryCamera,
    communicationRemoved,
    lostCommunicationNodes: communicationRemoved ? currentCommNodes : [],
    warnings,
  };
}

/**
 * 当原画布有唯一主 CameraId 且新草稿存在 File 模式的 ImageAcquisition 时，
 * 返回克隆流并将首个 File 采集节点回填为 SourceType="Camera" + CameraId（并清空 FilePath）。
 */
export function preservePrimaryCameraBindingInFlow(
  currentFlow: ProjectFlowData | null | undefined,
  candidateFlow: ProjectFlowData | null | undefined
): ProjectFlowData {
  const cloned = cloneFlow(candidateFlow);
  const currentCameraIds = extractBoundCameraIds(currentFlow);
  if (currentCameraIds.length !== 1) return cloned;

  const candidateAcqs = listEnabledAcquisitions(cloned);
  if (candidateAcqs.some((op) => readAcquisitionSourceMode(op) === 'camera')) return cloned;

  const targetOp = candidateAcqs.find((op) => readAcquisitionSourceMode(op) === 'file');
  if (!targetOp) return cloned;

  const paramsKey = Array.isArray(targetOp.Parameters) && !Array.isArray(targetOp.parameters)
    ? 'Parameters'
    : 'parameters';
  const params = Array.isArray(targetOp[paramsKey]) ? (targetOp[paramsKey] as LooseRecord[]) : [];
  targetOp[paramsKey] = params;

  const primaryCameraId = currentCameraIds[0]!;
  setParamValue(params, 'SourceType', 'Camera', { displayName: '采集源', dataType: 'enum', defaultValue: 'File' });
  setParamValue(params, 'CameraId', primaryCameraId, { displayName: '相机', dataType: 'cameraBinding', defaultValue: '' });
  if (params.some((p) => getParamName(p) === 'camerabindingid')) {
    setParamValue(params, 'CameraBindingId', primaryCameraId);
  }
  setParamValue(params, 'FilePath', '');
  return cloned;
}

export interface ApplyHardwareGuardPrompt {
  title: string;
  message: string;
  detail: string;
  confirmLabel: string;
  canPreserveCamera: boolean;
}

/** 汇总跨工程覆盖与硬件/通讯降级确认文案，无风险时返回 null。 */
export function buildApplyHardwareGuardPrompt(options: {
  projectName: string;
  isCrossProject: boolean;
  diff: FlowHardwareDiffResult;
}): ApplyHardwareGuardPrompt | null {
  const { projectName, isCrossProject, diff } = options;
  if (!isCrossProject && !diff.hasDegradation) return null;

  if (!diff.hasDegradation) {
    return {
      title: '跨工程覆盖确认',
      message: `该 AI 草稿生成于另一工程，继续应用将覆盖当前打开的工程「${projectName}」的流程，是否继续？`,
      detail: '',
      confirmLabel: '确认应用',
      canPreserveCamera: false,
    };
  }

  const title = isCrossProject
    ? '跨工程与硬件配置变更确认'
    : (diff.canPreservePrimaryCamera ? '相机绑定降级确认' : '硬件/通讯配置变更确认');
  const message = isCrossProject
    ? `该 AI 草稿生成于另一工程，应用到「${projectName}」将覆盖现有流程并影响以下硬件/通讯配置：`
    : `将 AI 草稿应用到当前工程「${projectName}」会覆盖以下现有硬件/通讯配置，请确认处理方式：`;
  return {
    title,
    message,
    detail: diff.warnings.join('\n'),
    confirmLabel: '按草稿覆盖应用',
    canPreserveCamera: diff.canPreservePrimaryCamera,
  };
}

export function useFlowApplyHardwareGuard() {
  const state = ref<ApplyHardwareGuardState>({ open: false, title: '', message: '', detail: '' });
  let pendingResolve: ((choice: ApplyHardwareGuardChoice) => void) | null = null;

  function resolve(choice: ApplyHardwareGuardChoice): void {
    const fn = pendingResolve;
    pendingResolve = null;
    state.value.open = false;
    fn?.(choice);
  }

  function requestChoice(prompt: Pick<ApplyHardwareGuardState, 'title' | 'message' | 'detail'>): Promise<ApplyHardwareGuardChoice> {
    resolve('cancel');
    state.value = { open: true, ...prompt };
    return new Promise<ApplyHardwareGuardChoice>((res) => {
      pendingResolve = res;
    });
  }

  onBeforeUnmount(() => resolve('cancel'));
  return { state, requestChoice, resolve };
}

export function useAgentCameraCaptureBridge(options: {
  isDisabled: ComputedRef<boolean>;
  runUpload: (uploadTask: () => Promise<{ fileName: string; width: number; height: number }>, fallback: string) => Promise<void>;
  uploadFile: (file: File) => Promise<{ fileName: string; width: number; height: number }>;
}) {
  const authStore = useAuthStore();
  const cameraStore = useCameraStore();
  const capturing = ref(false);
  const selectedCameraId = ref('');

  const canCapture = computed(() => authStore.hasCapability(Capabilities.CAMERA_CAPTURE));
  const cameras = computed(() => listEnabledSoftwareCameras(cameraStore.bindings));
  const showCameraCapture = computed(() => canCapture.value && cameras.value.length > 0);

  watch(
    [cameras, () => cameraStore.activeCameraId],
    ([list, activeId]) => {
      selectedCameraId.value = resolveDefaultSoftCameraId(list, [selectedCameraId.value, activeId]);
    },
    { immediate: true }
  );

  async function captureCamera(cameraBindingId: string): Promise<void> {
    if (!showCameraCapture.value || options.isDisabled.value) return;
    const targetId = resolveDefaultSoftCameraId(cameras.value, [cameraBindingId, selectedCameraId.value]);
    if (!targetId) return;
    capturing.value = true;
    try {
      await options.runUpload(async () => {
        const file = await captureSoftTriggerCameraFile(targetId, {
          stopPreview: cameraStore.previewRunning ? () => cameraStore.stopContinuousPreview() : undefined,
        });
        return await options.uploadFile(file);
      }, '相机拍图失败');
    } finally {
      capturing.value = false;
    }
  }

  function refreshCameraBindings(): void {
    if (canCapture.value) void cameraStore.loadBindings().catch(() => {});
  }

  provide(AGENT_CAMERA_CAPTURE_KEY, {
    canCapture,
    cameras,
    selectedCameraId,
    capturing,
    setSelectedCameraId: (id: string) => { selectedCameraId.value = id; },
    captureCamera,
  });

  return { showCameraCapture, refreshCameraBindings };
}
