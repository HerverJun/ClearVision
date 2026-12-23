import { isPathLikeParameter } from '@/lib/filePicker';
import type { ProjectFlowData } from '@/types/studio';

export type GlobalVariableValueType = 'String' | 'Int64' | 'Double' | 'Boolean';
export type GlobalVariableConversionMode = 'Exact' | 'Round' | 'Floor' | 'Ceiling' | 'Truncate';
export type GlobalVariableInitialValue = string | number | boolean | null;
export type GlobalVariableNumericBound = string | number | null;

export interface GlobalVariableItem {
  id: string;
  name: string;
  displayName: string;
  description: string;
  valueType: GlobalVariableValueType;
  initialValue: GlobalVariableInitialValue;
  min: GlobalVariableNumericBound;
  max: GlobalVariableNumericBound;
  manualWriteAllowed: boolean;
  includeInResultMetadata: boolean;
  order: number;
}

export interface GlobalVariableSourceBinding {
  id: string;
  variableId: string;
  operatorId: string;
  outputPortId: string;
  operatorName: string;
  outputPortName: string;
  conversionMode: GlobalVariableConversionMode;
  expression: string;
  resultPathVersion?: number | null;
  resultPath?: string | null;
}

export interface GlobalVariableTargetBinding {
  id: string;
  variableId: string;
  operatorId: string;
  parameterId: string;
  operatorName: string;
  parameterName: string;
  conversionMode: GlobalVariableConversionMode;
  expression: string;
}

export interface ProjectGlobalVariableSchema {
  schemaVersion: string;
  variables: GlobalVariableItem[];
  sourceBindings: GlobalVariableSourceBinding[];
  targetBindings: GlobalVariableTargetBinding[];
}

export interface GlobalVariableDraft extends GlobalVariableItem {
  initialValueText: string;
  minText: string;
  maxText: string;
  isNew?: boolean;
}

export interface GlobalVariableFieldErrors {
  name?: string; displayName?: string; valueType?: string; initialValue?: string;
  min?: string; max?: string; sourceBinding?: string; targetBindings?: string;
  [key: string]: string | undefined;
}

export interface GlobalVariableCoerceResult { ok: boolean; value: GlobalVariableInitialValue; error: string; }
export interface GlobalVariableSerializeResult { ok: boolean; errors: GlobalVariableFieldErrors; variable: GlobalVariableItem | null; }
export interface FlowTargetParameterInfo { exists: boolean; dataType: string; }
export interface FlowOutputPortCandidate {
  key: string; operatorId: string; operatorName: string;
  outputPortId: string; outputPortName: string; dataType: string; dataTypeLabel: string;
}
export interface FlowTargetParameterCandidate {
  key: string; operatorId: string; operatorName: string;
  parameterId: string; parameterName: string; parameterDisplayName: string;
  dataType: string; dataTypeLabel: string;
}
export type FlowVariableOperatorKind = 'VariableRead' | 'VariableWrite' | 'VariableIncrement';
export interface FlowVariableOperatorRef {
  operatorId: string;
  operatorName: string;
  operatorType: FlowVariableOperatorKind;
  variableId: string;
  variableName: string;
  isNestedSubGraph: boolean;
}
export interface GlobalVariableTypeMeta {
  valueType: GlobalVariableValueType;
  label: string;
  shortLabel: string;
  color: string;
}

export const GLOBAL_VARIABLE_TYPE_META: Readonly<Record<GlobalVariableValueType, GlobalVariableTypeMeta>> = {
  String: { valueType: 'String', label: '文本', shortLabel: 'Str', color: 'var(--cv-port-neutral, #64748b)' },
  Int64: { valueType: 'Int64', label: '整数', shortLabel: 'Int', color: 'var(--cv-port-geom, #3e7ca3)' },
  Double: { valueType: 'Double', label: '小数', shortLabel: 'Dbl', color: 'var(--cv-port-detect, #c27b2b)' },
  Boolean: { valueType: 'Boolean', label: '布尔', shortLabel: 'Bool', color: 'var(--cv-port-bool, #b6453c)' },
};

export const GLOBAL_VARIABLE_CONVERSION_LABELS: Readonly<Record<GlobalVariableConversionMode, string>> = {
  Exact: '精确匹配 (Exact)',
  Round: '四舍五入 (Round)',
  Floor: '向下取整 (Floor)',
  Ceiling: '向上取整 (Ceiling)',
  Truncate: '截断小数 (Truncate)',
};

export function getGlobalVariableTypeMeta(valueType: string | null | undefined): GlobalVariableTypeMeta {
  const key = String(valueType ?? '').trim().toLowerCase();
  if (key === 'int64' || key === 'int' || key === 'integer' || key === 'long') return GLOBAL_VARIABLE_TYPE_META.Int64;
  if (key === 'double' || key === 'float' || key === 'number' || key === 'decimal') return GLOBAL_VARIABLE_TYPE_META.Double;
  if (key === 'boolean' || key === 'bool') return GLOBAL_VARIABLE_TYPE_META.Boolean;
  return GLOBAL_VARIABLE_TYPE_META.String;
}

const PORT_ENUM_NAMES: Readonly<Record<number, string>> = {
  0: 'Image', 1: 'Integer', 2: 'Float', 3: 'Boolean', 4: 'String',
  5: 'Point', 6: 'Rectangle', 7: 'Contour', 8: 'PointList',
  9: 'DetectionResult', 10: 'DetectionList', 11: 'CircleData',
  12: 'LineData', 13: 'Region', 14: 'BlobList', 15: 'BlobFeatureList', 99: 'Any',
};

const DATA_TYPE_LABELS: Readonly<Record<string, string>> = {
  any: '任意', string: '文本', text: '文本',
  int: '整数', integer: '整数', long: '整数', int64: '整数',
  double: '小数', float: '小数', number: '小数', decimal: '小数',
  bool: '布尔', boolean: '布尔', image: '图像',
};

const INT_PORT_TYPES = new Set(['int', 'int32', 'integer', 'long', 'int64']);
const FLOAT_PORT_TYPES = new Set(['float', 'single', 'double', 'number', 'decimal']);
const EXPLICIT_INT_MODES = new Set(['Round', 'Floor', 'Ceiling', 'Truncate']);
const NON_BINDABLE_PARAM_TYPES = new Set(['file', 'camerabinding', 'image']);

export function isIntParameterType(dataType: string | null | undefined): boolean {
  return INT_PORT_TYPES.has(resolvePortDataTypeName(dataType).toLowerCase());
}

export function isFloatPortType(dataType: string): boolean {
  return FLOAT_PORT_TYPES.has(resolvePortDataTypeName(dataType).toLowerCase());
}

export function isBindableParameterKind(kindOrDataType: string | null | undefined): boolean {
  const normalized = String(kindOrDataType ?? '').trim().toLowerCase();
  return !NON_BINDABLE_PARAM_TYPES.has(normalized);
}

export function isBindableOperatorParameter(
  operatorType: string | null | undefined,
  parameterName: string | null | undefined,
  kindOrDataType: string | null | undefined
): boolean {
  if (!isBindableParameterKind(kindOrDataType)) return false;
  const opType = String(operatorType ?? '').trim().toLowerCase();
  const paramName = String(parameterName ?? '').trim().toLowerCase();
  if (opType === 'foreach' && paramName === 'subgraph') return false;
  return true;
}

export function inferVariableTypeForParameter(kindOrDataType: string | null | undefined): GlobalVariableValueType {
  const normalized = String(kindOrDataType ?? '').trim().toLowerCase();
  if (INT_PORT_TYPES.has(normalized)) return 'Int64';
  if (FLOAT_PORT_TYPES.has(normalized)) return 'Double';
  if (normalized === 'bool' || normalized === 'boolean') return 'Boolean';
  return 'String';
}

export function buildDefaultVariableName(paramName: string, existingNames: Iterable<string>): string {
  const taken = new Set(Array.from(existingNames, (n) => String(n || '').trim().toLowerCase()).filter(Boolean));
  const cleaned = String(paramName || '')
    .trim()
    .replace(/([a-z0-9])([A-Z])/g, '$1_$2')
    .replace(/[^A-Za-z0-9_.]+/g, '_')
    .replace(/\.{2,}/g, '.')
    .replace(/^\.+|\.+$/g, '')
    .toLowerCase();
  const segments = cleaned
    .split('.')
    .filter(Boolean)
    .map((seg) => (/^[a-z]/.test(seg) ? seg : `v_${seg}`));
  const base = segments.length > 0 ? segments.join('.') : 'param_var';
  if (!taken.has(base.toLowerCase())) return base;
  for (let i = 2; i < 1000; i += 1) {
    const candidate = `${base}_${i}`;
    if (!taken.has(candidate.toLowerCase())) return candidate;
  }
  return `${base}_${Date.now()}`;
}

export function isSourcePortCompatible(
  valueType: GlobalVariableValueType,
  portDataType: string,
  conversionMode: GlobalVariableConversionMode | string,
  options?: { allowSelectableFloatForInt64?: boolean }
): boolean {
  const port = resolvePortDataTypeName(portDataType).toLowerCase();
  if (!port || port === 'any') return true;
  if (valueType === 'String') return port === 'string' || port === 'text';
  if (valueType === 'Boolean') return port === 'bool' || port === 'boolean';
  if (valueType === 'Double') return INT_PORT_TYPES.has(port) || FLOAT_PORT_TYPES.has(port);
  if (valueType === 'Int64') {
    if (INT_PORT_TYPES.has(port)) return true;
    return FLOAT_PORT_TYPES.has(port) && (Boolean(options?.allowSelectableFloatForInt64) || EXPLICIT_INT_MODES.has(String(conversionMode)));
  }
  return false;
}

export function readFlowOperators(flow: ProjectFlowData | null | undefined): Record<string, unknown>[] {
  const source = (flow ?? {}) as Record<string, unknown>;
  const list = Array.isArray(source.operators) ? source.operators : source.Operators;
  return Array.isArray(list) ? (list.filter((item) => item && typeof item === 'object') as Record<string, unknown>[]) : [];
}

export function resolvePortDataTypeName(raw: unknown): string {
  if (typeof raw === 'number' && Number.isInteger(raw)) return PORT_ENUM_NAMES[raw] ?? String(raw);
  const text = String(raw ?? '').trim();
  if (!text) return 'Any';
  return /^\d+$/.test(text) ? (PORT_ENUM_NAMES[Number(text)] ?? text) : text;
}

export function formatPortDataTypeLabel(dataType: string): string {
  const resolved = resolvePortDataTypeName(dataType);
  return DATA_TYPE_LABELS[resolved.toLowerCase()] ?? (resolved || '任意');
}

export function extractFlowOutputPorts(flow: ProjectFlowData | null | undefined): FlowOutputPortCandidate[] {
  const result: FlowOutputPortCandidate[] = [];
  for (const op of readFlowOperators(flow)) {
    const operatorId = String(op.id ?? op.Id ?? '').trim();
    const ports = op.outputPorts ?? op.OutputPorts ?? op.outputs;
    if (!operatorId || !Array.isArray(ports)) continue;
    const operatorName = String(op.name ?? op.Name ?? op.title ?? op.Title ?? op.type ?? op.Type ?? operatorId);
    for (const rawPort of ports) {
      if (!rawPort || typeof rawPort !== 'object') continue;
      const port = rawPort as Record<string, unknown>;
      const outputPortId = String(port.id ?? port.Id ?? '').trim();
      if (!outputPortId) continue;
      const outputPortName = String(port.displayName ?? port.DisplayName ?? port.name ?? port.Name ?? outputPortId);
      const dataType = resolvePortDataTypeName(port.dataType ?? port.DataType ?? port.type ?? port.Type);
      result.push({
        key: `${operatorId}::${outputPortId}`,
        operatorId, operatorName, outputPortId, outputPortName,
        dataType, dataTypeLabel: formatPortDataTypeLabel(dataType),
      });
    }
  }
  return result;
}

export function resolveFlowTargetParameter(
  flow: ProjectFlowData | null | undefined,
  operatorId: string,
  parameterId: string,
  parameterName?: string
): FlowTargetParameterInfo {
  const op = readFlowOperators(flow).find((i) => String(i.id ?? i.Id ?? '').toLowerCase() === operatorId.toLowerCase());
  const params = op ? (op.parameters ?? op.Parameters) : null;
  if (!Array.isArray(params)) return { exists: false, dataType: '' };
  const targetId = String(parameterId || '').trim().toLowerCase();
  const targetName = String(parameterName || '').trim().toLowerCase();
  const param = params.find((i) => {
    if (!i || typeof i !== 'object') return false;
    const rec = i as Record<string, unknown>;
    const itemId = String(rec.id ?? rec.Id ?? '').trim().toLowerCase();
    if (targetId && itemId) return itemId === targetId;
    const itemName = String(rec.name ?? rec.Name ?? '').trim().toLowerCase();
    return Boolean(targetName && itemName && itemName === targetName);
  }) as Record<string, unknown> | undefined;
  return param
    ? { exists: true, dataType: String(param.dataType ?? param.DataType ?? param.type ?? param.Type ?? '') }
    : { exists: false, dataType: '' };
}

export function extractFlowTargetParameters(flow: ProjectFlowData | null | undefined): FlowTargetParameterCandidate[] {
  const result: FlowTargetParameterCandidate[] = [];
  for (const op of readFlowOperators(flow)) {
    const operatorId = String(op.id ?? op.Id ?? '').trim();
    const operatorType = String(op.type ?? op.Type ?? '').trim();
    const params = op.parameters ?? op.Parameters;
    if (!operatorId || !Array.isArray(params)) continue;
    const operatorName = String(op.name ?? op.Name ?? op.title ?? op.Title ?? op.type ?? op.Type ?? operatorId);
    for (const rawParam of params) {
      if (!rawParam || typeof rawParam !== 'object') continue;
      const param = rawParam as Record<string, unknown>;
      const parameterId = String(param.id ?? param.Id ?? '').trim();
      const parameterName = String(param.name ?? param.Name ?? '').trim();
      if (!parameterId || !parameterName) continue;
      const rawDataType = String(param.dataType ?? param.DataType ?? param.type ?? param.Type ?? 'string').trim();
      if (
        !isBindableOperatorParameter(operatorType, parameterName, rawDataType) ||
        isPathLikeParameter({ ...param, name: parameterName, dataType: rawDataType })
      ) {
        continue;
      }
      const parameterDisplayName = String(param.displayName ?? param.DisplayName ?? parameterName).trim() || parameterName;
      result.push({
        key: `${operatorId}::${parameterId}`,
        operatorId,
        operatorName,
        parameterId,
        parameterName,
        parameterDisplayName,
        dataType: rawDataType || 'string',
        dataTypeLabel: formatPortDataTypeLabel(rawDataType || 'string'),
      });
    }
  }
  return result;
}

function readOpParamText(op: Record<string, unknown>, paramName: string): string {
  const params = op.parameters ?? op.Parameters;
  if (!Array.isArray(params)) return '';
  const target = paramName.toLowerCase();
  const matched = params.find((p) => {
    if (!p || typeof p !== 'object') return false;
    const rec = p as Record<string, unknown>;
    return String(rec.name ?? rec.Name ?? '').trim().toLowerCase() === target;
  }) as Record<string, unknown> | undefined;
  const val = matched ? (matched.value ?? matched.Value ?? matched.defaultValue ?? matched.DefaultValue) : '';
  return val === null || val === undefined ? '' : String(val).trim();
}

function parseSubGraphFlow(op: Record<string, unknown>): ProjectFlowData | null {
  const params = op.parameters ?? op.Parameters;
  if (!Array.isArray(params)) return null;
  const sub = params.find((p) => {
    if (!p || typeof p !== 'object') return false;
    const rec = p as Record<string, unknown>;
    return String(rec.name ?? rec.Name ?? '').trim().toLowerCase() === 'subgraph';
  }) as Record<string, unknown> | undefined;
  const raw = sub ? (sub.value ?? sub.Value) : null;
  if (!raw) return null;
  if (typeof raw === 'object' && !Array.isArray(raw)) return raw as ProjectFlowData;
  if (typeof raw === 'string' && raw.trim()) {
    try {
      const parsed = JSON.parse(raw);
      return parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? (parsed as ProjectFlowData) : null;
    } catch {
      return null;
    }
  }
  return null;
}

const VAR_OP_TYPES = new Set<FlowVariableOperatorKind>(['VariableRead', 'VariableWrite', 'VariableIncrement']);

export function extractFlowVariableOperatorRefs(
  flow: ProjectFlowData | null | undefined,
  depth = 0
): FlowVariableOperatorRef[] {
  if (!flow || depth > 5) return [];
  const refs: FlowVariableOperatorRef[] = [];
  for (const op of readFlowOperators(flow)) {
    const opType = String(op.type ?? op.Type ?? '').trim();
    if (opType === 'ForEach') {
      const subGraph = parseSubGraphFlow(op);
      if (subGraph) refs.push(...extractFlowVariableOperatorRefs(subGraph, depth + 1));
      continue;
    }
    if (!VAR_OP_TYPES.has(opType as FlowVariableOperatorKind)) continue;
    if (readOpParamText(op, 'Scope').toLowerCase() !== 'project') continue;
    const operatorId = String(op.id ?? op.Id ?? '').trim();
    const operatorName = String(op.name ?? op.Name ?? op.title ?? op.Title ?? opType);
    refs.push({
      operatorId,
      operatorName,
      operatorType: opType as FlowVariableOperatorKind,
      variableId: readOpParamText(op, 'VariableId'),
      variableName: readOpParamText(op, 'VariableName'),
      isNestedSubGraph: depth > 0,
    });
  }
  return refs;
}

export function matchVariableOperatorRef(
  ref: FlowVariableOperatorRef,
  variable: { id: string; name: string }
): boolean {
  const refId = ref.variableId.trim().toLowerCase();
  if (refId && variable.id) return refId === variable.id.trim().toLowerCase();
  const refName = ref.variableName.trim().toLowerCase();
  return Boolean(refName && variable.name && refName === variable.name.trim().toLowerCase());
}
