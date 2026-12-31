import { normalizeValueType } from '@/engine/features/global-variables/globalVariableStore.js';
import {
  getOperatorOutputAvailabilityStates, getParameterEffectiveState, normalizeParameterName,
  type OutputAvailabilityState, type ParameterDependencyRule, type ParameterEffectiveState,
} from '@/engine/shared/parameterDependencyRules.js';
import { isPathLikeParameter, resolveFilePickerFilter } from '@/lib/filePicker';
import { normalizeCameraBinding, type CameraBindingConfig } from '@/types/camera';
import type {
  CommunicationProfileOption,
  CommunicationProfileOptionsSnapshot,
  ExecutionPlcProtocol,
  PlcBindingOption,
} from '@/types/communicationProfiles';
import type { GlobalVariableConversionMode, GlobalVariableValueType } from '@/types/globalVariables';
import type { FlowOperatorNode, OperatorMetadata, OperatorParameter, OperatorParameterOption } from '@/types/studio';

export type CommunicationProfileEditorKind = 'plcProfile' | 'tcpProfile' | 'serialProfile';
export type ParameterEditorKind =
  | 'int'
  | 'double'
  | 'enum'
  | 'bool'
  | 'string'
  | 'file'
  | 'cameraBinding'
  | 'plcAddress'
  | CommunicationProfileEditorKind;
export interface ParameterDependencyInfo {
  visible: boolean; disabled: boolean; required: boolean; ignored: boolean;
  hint: string; reasonCode: string; rule: ParameterDependencyRule | null;
}
export interface GlobalVariableTargetBindingInfo {
  bindingId: string; variableId: string; variableName: string; displayName: string;
  valueType: GlobalVariableValueType; conversionMode: GlobalVariableConversionMode; missing: boolean;
}
export interface NormalizedParameter {
  id?: string; name: string; displayName: string; description: string; group: string;
  dataType: string; kind: ParameterEditorKind; value: unknown; min?: number; max?: number; step: number;
  options: OperatorParameterOption[]; fileFilter?: string;
  dependency: ParameterDependencyInfo; globalVariableBinding: GlobalVariableTargetBindingInfo | null;
}
export interface ParameterGroup { name: string; params: NormalizedParameter[]; }
export interface CameraBindingOption { id: string; label: string; serialNumber: string; isEnabled: boolean; isSavedFallback?: boolean; }

type Dict = Record<string, unknown>;
const DEFAULT_GROUP = '基本参数';
const REASON_HINTS: Readonly<Record<string, string>> = {
  IMAGE_CAMERA_SETTING_DISABLED_FOR_FILE_SOURCE: '当前为文件采集模式，相机参数已禁用',
  IMAGE_FILE_REQUIRED_FOR_FILE_SOURCE: '当前为相机采集模式，文件路径已禁用',
  IMAGE_CAMERA_REQUIRED_FOR_CAMERA_SOURCE: '当前为文件采集模式，相机绑定已禁用',
  TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED: '仅在启用 ROI（UseRoi）时可编辑',
  DEEP_LEARNING_GPU_DEVICE_DISABLED_WITHOUT_GPU: '当前执行后端为 CPU，GPU 设备配置已禁用',
};

const readText = (v: unknown): string => (v === null || v === undefined ? '' : String(v).trim());
const readNum = (v: unknown): number | undefined => {
  if (v === null || v === undefined || v === '') return undefined;
  const n = Number(v);
  return Number.isFinite(n) ? n : undefined;
};
const pickText = (a: Dict, b: Dict, k1: string, k2: string): string => readText(a[k1] ?? a[k2]) || readText(b[k1] ?? b[k2]);

export function toBooleanValue(raw: unknown): boolean {
  if (typeof raw === 'boolean') return raw;
  if (typeof raw === 'string') {
    const s = raw.trim().toLowerCase();
    if (s === 'false' || s === '0' || s === '') return false;
    if (s === 'true' || s === '1') return true;
  }
  return Boolean(raw);
}

export function normalizeOptions(raw: unknown): OperatorParameterOption[] {
  if (!Array.isArray(raw)) return [];
  const out: OperatorParameterOption[] = [];
  for (const item of raw) {
    if (typeof item === 'string' || typeof item === 'number') {
      const text = String(item);
      const sep = text.indexOf('|');
      const value = sep >= 0 ? text.slice(0, sep).trim() : text;
      const label = sep >= 0 ? text.slice(sep + 1).trim() || value : value;
      if (value) out.push({ label, value });
    } else if (item && typeof item === 'object') {
      const obj = item as Dict;
      const value = String(obj.value ?? obj.Value ?? obj.label ?? obj.Label ?? '');
      const label = String(obj.label ?? obj.Label ?? value);
      if (value) out.push({ label, value });
    }
  }
  return out;
}

function resolveDependencyHint(paramName: string, state: ParameterEffectiveState): string {
  if (!state.effectiveDisabled) return '';
  if (state.disabledReason.trim()) return state.disabledReason.trim();
  const peers = (state.rule?.mutuallyExclusiveWith ?? []).filter((p) => normalizeParameterName(p) !== normalizeParameterName(paramName));
  if (peers.length > 0) return `已配置互斥参数（${peers.join(' / ')}），当前项已禁用`;
  const code = readText(state.rule?.reasonCode);
  return (code && REASON_HINTS[code]) || (code ? `不满足当前参数依赖条件（${code}）` : '当前模式或参数组合下已禁用');
}

function pickDataType(nodeRec: Dict, metaRec: Dict): string {
  const nType = readText(nodeRec.dataType ?? nodeRec.DataType).toLowerCase();
  const mType = readText(metaRec.dataType ?? metaRec.DataType).toLowerCase();
  if (mType === 'camerabinding' || nType === 'camerabinding') return 'cameraBinding';
  if ((!nType || nType === 'string' || nType === 'text') && (mType === 'file' || mType === 'enum' || mType === 'select')) return mType;
  return nType || mType || 'string';
}

function resolveKind(rec: Dict, rawType: string, options: OperatorParameterOption[], value: unknown, rule: ParameterDependencyRule | null): ParameterEditorKind {
  const lower = rawType.toLowerCase();
  const resKind = readText(rule?.resourceKind).toLowerCase().replace(/_/g, '');
  if (lower === 'camerabinding' || resKind === 'camerabinding') return 'cameraBinding';
  if (lower === 'plcprofile' || resKind === 'plcprofile') return 'plcProfile';
  if (lower === 'plcaddress' || resKind === 'plcaddress') return 'plcAddress';
  if (lower === 'tcpprofile' || resKind === 'tcpprofile') return 'tcpProfile';
  if (lower === 'serialprofile' || resKind === 'serialprofile') return 'serialProfile';
  if (options.length > 0 || lower === 'enum' || lower === 'select') return 'enum';
  if (lower === 'bool' || lower === 'boolean' || typeof value === 'boolean') return 'bool';
  if (lower === 'int' || lower === 'int32' || lower === 'int64' || lower === 'integer') return 'int';
  if (lower === 'double' || lower === 'float' || lower === 'single' || lower === 'decimal' || lower === 'number') return 'double';
  return isPathLikeParameter({ ...rec, dataType: rawType }) ? 'file' : 'string';
}

export function isIntegerDataType(dataType: string): boolean {
  const lower = dataType.trim().toLowerCase();
  return lower === 'int' || lower === 'int32' || lower === 'int64' || lower === 'integer';
}

function mergeNodeAndMetaParams(node: FlowOperatorNode, metadata?: OperatorMetadata) {
  const metaParams = Array.isArray(metadata?.parameters) ? metadata.parameters : [];
  const nodeParams = Array.isArray(node.parameters) ? node.parameters : [];
  const metaMap = new Map<string, OperatorParameter>();
  for (const mp of metaParams) {
    const k = normalizeParameterName(mp.name ?? (mp as Dict).Name);
    if (k) metaMap.set(k, mp);
  }
  const pairs: Array<{ name: string; nodeRec: Dict; metaRec: Dict; ruleParam: OperatorParameter }> = [];
  const seen = new Set<string>();
  for (const np of nodeParams) {
    const key = readText(np.name ?? (np as Dict).Name);
    if (!key) continue;
    seen.add(key.toLowerCase());
    const meta = metaMap.get(key.toLowerCase());
    pairs.push({ name: key, nodeRec: np as Dict, metaRec: (meta ?? {}) as Dict, ruleParam: { ...(meta ?? {}), ...np, name: key } });
  }
  for (const mp of metaParams) {
    const key = readText(mp.name ?? (mp as Dict).Name);
    if (key && !seen.has(key.toLowerCase())) pairs.push({ name: key, nodeRec: {}, metaRec: mp as Dict, ruleParam: { ...mp, name: key } });
  }
  return pairs;
}

/** 合并 `{ ...metadata, ...node }`，保留 metadata 上的 parameterConstraints 与 outputAvailabilityRules。 */
export function buildEffectiveOperator(node: FlowOperatorNode, metadata?: OperatorMetadata, mergedParameters?: OperatorParameter[]): Dict {
  const metaRec = (metadata ?? {}) as Dict;
  const nodeRec = node as Dict;
  const pickList = (c: string, p: string) => (Array.isArray(nodeRec[c]) && nodeRec[c].length > 0 ? nodeRec[c] : undefined) ?? metaRec[c] ?? metaRec[p];
  const constraints = pickList('parameterConstraints', 'ParameterConstraints');
  const outputRules = pickList('outputAvailabilityRules', 'OutputAvailabilityRules');
  return {
    ...metaRec, ...nodeRec,
    ...(constraints !== undefined ? { parameterConstraints: constraints } : {}),
    ...(outputRules !== undefined ? { outputAvailabilityRules: outputRules } : {}),
    ...(mergedParameters ? { parameters: mergedParameters } : {}),
  };
}

export function resolveGlobalVariableBinding(nodeId: string, param: { id?: unknown; name: string }, globalVariables?: Dict | null): GlobalVariableTargetBindingInfo | null {
  if (!nodeId || !globalVariables || typeof globalVariables !== 'object') return null;
  const rawBindings = globalVariables.targetBindings ?? globalVariables.TargetBindings;
  if (!Array.isArray(rawBindings) || rawBindings.length === 0) return null;
  const opKey = nodeId.trim().toLowerCase();
  const paramId = readText(param.id).toLowerCase();
  const paramName = normalizeParameterName(param.name);
  const matched = rawBindings.find((item) => {
    if (!item || typeof item !== 'object') return false;
    const rec = item as Dict;
    if (readText(rec.operatorId ?? rec.OperatorId).toLowerCase() !== opKey) return false;
    const bindId = readText(rec.parameterId ?? rec.ParameterId).toLowerCase();
    const bindName = normalizeParameterName(rec.parameterName ?? rec.ParameterName);
    return paramId && bindId ? bindId === paramId : Boolean(bindName && bindName === paramName);
  }) as Dict | undefined;
  if (!matched) return null;
  const bindingId = readText(matched.id ?? matched.Id);
  const variableId = readText(matched.variableId ?? matched.VariableId);
  const rawVars = globalVariables.variables ?? globalVariables.Variables;
  const variable = Array.isArray(rawVars)
    ? (rawVars.find((v) => v && typeof v === 'object' && readText((v as Dict).id ?? (v as Dict).Id).toLowerCase() === variableId.toLowerCase()) as Dict | undefined)
    : undefined;
  const variableName = readText(variable?.name ?? variable?.Name) || variableId;
  const rawMode = readText(matched.conversionMode ?? matched.ConversionMode);
  const conversionMode = (['Exact', 'Round', 'Floor', 'Ceiling', 'Truncate'].includes(rawMode) ? rawMode : 'Exact') as GlobalVariableConversionMode;
  return {
    bindingId,
    variableId,
    variableName,
    displayName: readText(variable?.displayName ?? variable?.DisplayName) || variableName,
    valueType: normalizeValueType(readText(variable?.valueType ?? variable?.ValueType) || 'String'),
    conversionMode,
    missing: !variable,
  };
}

export function buildNormalizedParameters(node: FlowOperatorNode, metadata?: OperatorMetadata, globalVariables?: Dict | null): NormalizedParameter[] {
  const pairs = mergeNodeAndMetaParams(node, metadata);
  const effectiveOp = buildEffectiveOperator(node, metadata, pairs.map((item) => item.ruleParam));
  return pairs.map(({ name, nodeRec, metaRec, ruleParam }) => {
    const mergedRec: Dict = { ...metaRec, ...nodeRec, name };
    const state = getParameterEffectiveState(effectiveOp, ruleParam as Dict);
    const dataType = pickDataType(nodeRec, metaRec);
    const nodeOpts = normalizeOptions(nodeRec.options ?? nodeRec.Options);
    const options = nodeOpts.length > 0 ? nodeOpts : normalizeOptions(metaRec.options ?? metaRec.Options);
    const hasVal = Object.prototype.hasOwnProperty.call(nodeRec, 'value') || Object.prototype.hasOwnProperty.call(nodeRec, 'Value');
    const rawValue = hasVal ? (nodeRec.value ?? nodeRec.Value ?? '') : (metaRec.defaultValue ?? metaRec.DefaultValue ?? nodeRec.defaultValue ?? nodeRec.DefaultValue ?? '');
    const kind = resolveKind(mergedRec, dataType, options, rawValue, state.rule);
    const min = readNum(nodeRec.minValue ?? nodeRec.MinValue ?? metaRec.minValue ?? metaRec.MinValue);
    const max = readNum(nodeRec.maxValue ?? nodeRec.MaxValue ?? metaRec.maxValue ?? metaRec.MaxValue);
    const paramId = pickText(nodeRec, metaRec, 'id', 'Id') || undefined;
    return {
      id: paramId,
      name,
      displayName: pickText(nodeRec, metaRec, 'displayName', 'DisplayName') || name,
      description: pickText(nodeRec, metaRec, 'description', 'Description'),
      group: pickText(nodeRec, metaRec, 'group', 'Group') || pickText(nodeRec, metaRec, 'category', 'Category') || DEFAULT_GROUP,
      dataType,
      kind,
      value: kind === 'bool' ? toBooleanValue(rawValue) : rawValue,
      min,
      max,
      step: kind === 'int' || (kind === 'plcAddress' && isIntegerDataType(dataType)) ? 1 : max !== undefined && min !== undefined && max - min <= 2 ? 0.05 : 0.1,
      options,
      fileFilter: kind === 'file' ? resolveFilePickerFilter({ ...mergedRec, dataType }, node.type) : undefined,
      dependency: {
        visible: state.effectiveVisible, disabled: state.effectiveDisabled,
        required: state.effectiveRequired, ignored: state.effectiveIgnored,
        hint: resolveDependencyHint(name, state), reasonCode: readText(state.rule?.reasonCode), rule: state.rule,
      },
      globalVariableBinding: resolveGlobalVariableBinding(node.id, { id: paramId, name }, globalVariables),
    };
  });
}

export function groupNormalizedParameters(params: NormalizedParameter[], visibleOnly = true): ParameterGroup[] {
  const groups = new Map<string, NormalizedParameter[]>();
  for (const param of visibleOnly ? params.filter((p) => p.dependency.visible) : params) {
    const key = param.group || DEFAULT_GROUP;
    const bucket = groups.get(key);
    if (bucket) bucket.push(param); else groups.set(key, [param]);
  }
  return Array.from(groups.entries()).map(([name, list]) => ({ name, params: list }));
}

export function parseCameraBindings(rawBindings: unknown): CameraBindingOption[] {
  const list = Array.isArray(rawBindings)
    ? rawBindings
    : rawBindings && typeof rawBindings === 'object' ? (((rawBindings as Dict).bindings ?? (rawBindings as Dict).Bindings ?? []) as unknown[]) : [];
  return list
    .filter((item): item is Dict => Boolean(item && typeof item === 'object'))
    .map((item) => normalizeCameraBinding(item))
    .filter((b: CameraBindingConfig) => Boolean(b.id))
    .map((b: CameraBindingConfig) => ({ id: b.id, label: b.serialNumber ? `${b.displayName} (${b.serialNumber})` : b.displayName || b.id, serialNumber: b.serialNumber, isEnabled: b.isEnabled }));
}

export function withSavedCameraBindingFallback(options: CameraBindingOption[], currentValue?: unknown): CameraBindingOption[] {
  const savedId = readText(currentValue);
  if (!savedId || options.some((opt) => opt.id === savedId)) return options;
  return [{ id: savedId, label: `${savedId}（已保存，未在当前绑定列表中）`, serialNumber: '', isEnabled: true, isSavedFallback: true }, ...options];
}

export function isCommunicationProfileKind(kind: ParameterEditorKind): kind is CommunicationProfileEditorKind {
  return kind === 'plcProfile' || kind === 'tcpProfile' || kind === 'serialProfile';
}

export function resolvePlcProtocolForOperator(nodeType: string): ExecutionPlcProtocol | null {
  switch (readText(nodeType).toLowerCase()) {
    case 'siemenss7communication':
      return 'S7';
    case 'mitsubishimccommunication':
      return 'MC';
    case 'omronfinscommunication':
      return 'FINS';
    case 'modbuscommunication':
      return 'MODBUS_TCP';
    default:
      return null;
  }
}

export function parseCommunicationProfileOptions(raw: unknown): CommunicationProfileOptionsSnapshot {
  const src = (raw && typeof raw === 'object' ? raw : {}) as Dict;
  const parseBindings = (rawBindings: unknown): PlcBindingOption[] =>
    Array.isArray(rawBindings)
      ? rawBindings
          .filter((b): b is Dict => Boolean(b && typeof b === 'object'))
          .map((b) => ({
            address: readText(b.address ?? b.Address),
            name: readText(b.name ?? b.Name),
            description: readText(b.description ?? b.Description),
            dataType: readText(b.dataType ?? b.DataType) || 'Word',
            canRead: (b.canRead ?? b.CanRead) !== false,
            canWrite: Boolean(b.canWrite ?? b.CanWrite),
            maxElementCount: readNum(b.maxElementCount ?? b.MaxElementCount) ?? 1,
            allowedFunctionCodes: Array.isArray(b.allowedFunctionCodes ?? b.AllowedFunctionCodes)
              ? ((b.allowedFunctionCodes ?? b.AllowedFunctionCodes) as unknown[])
                  .map((fc) => readText(fc))
                  .filter(Boolean)
              : [],
          }))
          .filter((b) => Boolean(b.address))
      : [];

  const parseList = (list: unknown): CommunicationProfileOption[] =>
    Array.isArray(list)
      ? list
          .filter((item): item is Dict => Boolean(item && typeof item === 'object'))
          .map((item) => {
            const rawOps = item.allowedOperations ?? item.AllowedOperations;
            const rawBindings = item.bindings ?? item.Bindings;
            return {
              id: readText(item.id ?? item.Id),
              name: readText(item.name ?? item.Name) || readText(item.id ?? item.Id),
              protocolOrMode: readText(item.protocolOrMode ?? item.ProtocolOrMode),
              endpointSummary: readText(item.endpointSummary ?? item.EndpointSummary),
              enabled: (item.enabled ?? item.Enabled) !== false,
              description: readText(item.description ?? item.Description),
              allowSandboxLiveTest: Boolean(item.allowSandboxLiveTest ?? item.AllowSandboxLiveTest),
              ...(Array.isArray(rawOps)
                ? { allowedOperations: rawOps.map((op) => readText(op)).filter(Boolean) }
                : {}),
              ...(Array.isArray(rawBindings) ? { bindings: parseBindings(rawBindings) } : {}),
            };
          })
          .filter((item) => Boolean(item.id))
      : [];

  return {
    plcProfiles: parseList(src.plcProfiles ?? src.PlcProfiles),
    tcpProfiles: parseList(src.tcpProfiles ?? src.TcpProfiles),
    serialProfiles: parseList(src.serialProfiles ?? src.SerialProfiles),
  };
}

export function getNodePlcProfileId(node: FlowOperatorNode, allParams?: NormalizedParameter[]): string {
  const fromAll = allParams?.find((p) => normalizeParameterName(p.name) === 'profileid');
  if (fromAll) return readText(fromAll.value);
  const rawParams = Array.isArray(node.parameters) ? node.parameters : [];
  const matched = rawParams.find(
    (p) => normalizeParameterName(p.name ?? (p as Dict).Name) === 'profileid'
  );
  return matched ? readText(matched.value ?? (matched as Dict).Value) : '';
}

export function formatPlcBindingOptionLabel(binding: PlcBindingOption): string {
  const perm = binding.canRead && binding.canWrite ? '读/写' : binding.canWrite ? '只写' : '只读';
  const namePart = binding.name ? ` · ${binding.name}` : '';
  const descPart = binding.description ? ` (${binding.description})` : '';
  return `${binding.address}${namePart} [${binding.dataType || 'Word'} · ${perm}]${descPart}`;
}

export function buildPlcAddressSelectOptions(
  nodeType: string,
  profileId: string,
  snapshot: CommunicationProfileOptionsSnapshot,
  currentValue?: unknown,
  functionCodeHint?: string
): OperatorParameterOption[] {
  const trimmedId = profileId.trim();
  if (!trimmedId) return [];
  const candidates = filterCommunicationProfileOptions('plcProfile', nodeType, snapshot);
  const matched = candidates.find((opt) => opt.id.toLowerCase() === trimmedId.toLowerCase());
  const rawBindings = matched?.bindings ?? [];
  if (rawBindings.length === 0) return [];

  const fcHint = String(functionCodeHint ?? '').trim().toLowerCase();
  const fcFiltered = fcHint
    ? rawBindings.filter(
        (b) =>
          b.allowedFunctionCodes.length === 0 ||
          b.allowedFunctionCodes.some((fc) => fc.toLowerCase() === fcHint)
      )
    : rawBindings;
  const effectiveBindings = fcFiltered.length > 0 ? fcFiltered : rawBindings;

  // Merge entries sharing the same physical address (e.g. Modbus Coil vs HoldingRegister at address 0)
  // so select item values and Vue v-for keys remain strictly collision-free.
  const deduped = new Map<string, { binding: PlcBindingOption; labels: string[] }>();
  for (const b of effectiveBindings) {
    const existing = deduped.get(b.address);
    const label = formatPlcBindingOptionLabel(b);
    if (!existing) {
      deduped.set(b.address, { binding: b, labels: [label] });
    } else if (!existing.labels.includes(label)) {
      existing.labels.push(label);
    }
  }

  const mapped: OperatorParameterOption[] = Array.from(deduped.entries()).map(([address, entry]) => ({
    value: address,
    label: entry.labels.length > 1 ? entry.labels.join(' / ') : entry.labels[0]!,
  }));
  const savedAddr = readText(currentValue);
  if (savedAddr && !mapped.some((opt) => opt.value === savedAddr)) {
    return [{ value: savedAddr, label: `${savedAddr}（已保存，未在白名单中）` }, ...mapped];
  }
  return mapped;
}

export function filterCommunicationProfileOptions(
  kind: CommunicationProfileEditorKind,
  nodeType: string,
  snapshot: CommunicationProfileOptionsSnapshot
): CommunicationProfileOption[] {
  if (kind === 'tcpProfile') return snapshot.tcpProfiles;
  if (kind === 'serialProfile') return snapshot.serialProfiles;
  const requiredProtocol = resolvePlcProtocolForOperator(nodeType);
  if (!requiredProtocol) return snapshot.plcProfiles;
  return snapshot.plcProfiles.filter(
    (opt) => opt.protocolOrMode.trim().toUpperCase() === requiredProtocol
  );
}

export function buildCommunicationProfileSelectOptions(
  kind: CommunicationProfileEditorKind,
  nodeType: string,
  snapshot: CommunicationProfileOptionsSnapshot,
  currentValue?: unknown
): OperatorParameterOption[] {
  const filtered = filterCommunicationProfileOptions(kind, nodeType, snapshot);
  const mapped: OperatorParameterOption[] = filtered.map((opt) => {
    const namePart = `${opt.name || opt.id} (${opt.id})`;
    const endpointPart = opt.endpointSummary ? ` · ${opt.endpointSummary}` : '';
    const disabledPart = !opt.enabled ? '（已禁用）' : '';
    return {
      value: opt.id,
      label: `${namePart}${endpointPart}${disabledPart}`,
    };
  });
  const savedId = readText(currentValue);
  if (savedId && !mapped.some((opt) => opt.value === savedId)) {
    return [{ value: savedId, label: `${savedId}（已保存，未在当前设备连接列表中）` }, ...mapped];
  }
  return mapped;
}

export function getOutputAvailabilityStates(node: FlowOperatorNode, metadata?: OperatorMetadata): Map<string, OutputAvailabilityState> {
  const pairs = mergeNodeAndMetaParams(node, metadata);
  return getOperatorOutputAvailabilityStates(buildEffectiveOperator(node, metadata, pairs.map((item) => item.ruleParam)));
}

export const hasSliderRange = (p: NormalizedParameter): boolean =>
  (p.kind === 'int' || p.kind === 'double') && p.min !== undefined && p.max !== undefined && p.max > p.min && p.max - p.min <= 10000;

export const toNumericValue = (p: NormalizedParameter): number => {
  const n = Number(p.value);
  return Number.isFinite(n) ? n : (p.min ?? 0);
};
