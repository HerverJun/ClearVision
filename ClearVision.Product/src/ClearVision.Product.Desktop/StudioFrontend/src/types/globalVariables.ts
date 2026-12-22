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

const INT_PORT_TYPES = new Set(['int', 'integer', 'long', 'int64']);
const FLOAT_PORT_TYPES = new Set(['float', 'double', 'number', 'decimal']);
const EXPLICIT_INT_MODES = new Set(['Round', 'Floor', 'Ceiling', 'Truncate']);

export function isFloatPortType(dataType: string): boolean {
  return FLOAT_PORT_TYPES.has(resolvePortDataTypeName(dataType).toLowerCase());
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
