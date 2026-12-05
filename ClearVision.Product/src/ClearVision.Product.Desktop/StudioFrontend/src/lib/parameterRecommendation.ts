import { apiClient, type RequestOptions } from '@/lib/apiClient';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

export const RECOMMENDABLE_OPERATORS = [
  'Thresholding',
  'Filtering',
  'GaussianBlur',
  'BlobAnalysis',
  'SharpnessEvaluation',
] as const;

export type RecommendableOperatorType = (typeof RECOMMENDABLE_OPERATORS)[number];

const RECOMMENDABLE_OPERATOR_SET = new Set<string>(RECOMMENDABLE_OPERATORS);

export interface ParameterRecommendationResponse {
  operatorType?: string;
  parameters?: Record<string, unknown> | null;
}

export interface ParameterRecommendationDiff {
  patch: Record<string, unknown>;
  previousValues: Record<string, unknown>;
  changedKeys: string[];
}

export function isRecommendableOperator(type: string | null | undefined): type is RecommendableOperatorType {
  if (typeof type !== 'string') return false;
  return RECOMMENDABLE_OPERATOR_SET.has(type.trim());
}

export async function fetchRecommendedParameters(
  operatorType: string,
  imageBase64: string,
  options?: RequestOptions
): Promise<Record<string, unknown>> {
  const response = await apiClient.post<ParameterRecommendationResponse>(
    `/operators/${encodeURIComponent(operatorType)}/recommend-parameters`,
    { imageBase64 },
    options
  );
  const raw = response?.parameters;
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) {
    return {};
  }
  return { ...raw };
}

function coerceValueForComparison(value: unknown, dataType: string, referenceValue: unknown): unknown {
  if (value === null || value === undefined) return value;

  const isEnumOrString =
    dataType === 'enum' ||
    dataType === 'select' ||
    dataType === 'string' ||
    dataType === 'text';
  if (isEnumOrString || (!dataType && typeof referenceValue === 'string')) {
    return String(value);
  }

  const isBoolType =
    dataType === 'bool' ||
    dataType === 'boolean' ||
    (!dataType && typeof referenceValue === 'boolean');
  if (isBoolType) {
    if (typeof value === 'boolean') return value;
    if (typeof value === 'string') {
      const lower = value.trim().toLowerCase();
      if (lower === 'true' || lower === '1') return true;
      if (lower === 'false' || lower === '0') return false;
    }
    return Boolean(value);
  }

  const isIntType = dataType === 'int' || dataType === 'int32' || dataType === 'int64' || dataType === 'integer';
  const isNumType =
    isIntType ||
    dataType === 'double' ||
    dataType === 'float' ||
    dataType === 'single' ||
    dataType === 'decimal' ||
    dataType === 'number' ||
    (!dataType && typeof referenceValue === 'number');
  if (isNumType && typeof value !== 'boolean' && value !== '') {
    const parsed = Number(value);
    if (Number.isFinite(parsed)) {
      return isIntType ? Math.round(parsed) : parsed;
    }
  }

  return value;
}

function valuesEqual(left: unknown, right: unknown): boolean {
  if (Object.is(left, right)) return true;
  if (typeof left === 'number' && typeof right === 'number' && left === right) return true;
  try {
    return JSON.stringify(left) === JSON.stringify(right);
  } catch {
    return false;
  }
}

function buildParameterLookup(
  node: FlowOperatorNode,
  metadata?: OperatorMetadata | null
): Map<string, { canonicalName: string; currentValue: unknown; dataType: string }> {
  const lookup = new Map<string, { canonicalName: string; currentValue: unknown; dataType: string }>();
  const metaParams = Array.isArray(metadata?.parameters) ? metadata.parameters : [];
  const metaMap = new Map<string, { dataType: string; defaultValue: unknown }>();

  for (const mp of metaParams) {
    const name = typeof mp.name === 'string' ? mp.name.trim() : '';
    if (!name) continue;
    metaMap.set(name.toLowerCase(), {
      dataType: String(mp.dataType ?? '').trim().toLowerCase(),
      defaultValue: mp.defaultValue,
    });
  }

  const nodeParams = Array.isArray(node.parameters) ? node.parameters : [];
  for (const np of nodeParams) {
    const name = typeof np.name === 'string' ? np.name.trim() : '';
    if (!name) continue;
    const lower = name.toLowerCase();
    const metaInfo = metaMap.get(lower);
    const hasOwnVal = Object.prototype.hasOwnProperty.call(np, 'value') && np.value !== undefined;
    const currentValue = hasOwnVal ? np.value : np.defaultValue ?? metaInfo?.defaultValue;
    lookup.set(lower, {
      canonicalName: name,
      currentValue,
      dataType: String(np.dataType ?? '').trim().toLowerCase() || metaInfo?.dataType || '',
    });
  }

  for (const mp of metaParams) {
    const name = typeof mp.name === 'string' ? mp.name.trim() : '';
    if (!name) continue;
    const lower = name.toLowerCase();
    if (lookup.has(lower)) continue;
    lookup.set(lower, {
      canonicalName: name,
      currentValue: mp.defaultValue,
      dataType: String(mp.dataType ?? '').trim().toLowerCase(),
    });
  }

  return lookup;
}

export function computeRecommendationDiff(
  node: FlowOperatorNode | null | undefined,
  recommendedParams: Record<string, unknown> | null | undefined,
  metadata?: OperatorMetadata | null
): ParameterRecommendationDiff {
  const patch: Record<string, unknown> = {};
  const previousValues: Record<string, unknown> = {};
  const changedKeys: string[] = [];

  if (!node || !recommendedParams || typeof recommendedParams !== 'object') {
    return { patch, previousValues, changedKeys };
  }

  const lookup = buildParameterLookup(node, metadata);
  for (const [rawKey, rawNext] of Object.entries(recommendedParams)) {
    const entry = lookup.get(rawKey.trim().toLowerCase());
    if (!entry) continue;

    const normalizedCurrent = coerceValueForComparison(entry.currentValue, entry.dataType, entry.currentValue);
    const normalizedNext = coerceValueForComparison(rawNext, entry.dataType, normalizedCurrent);
    if (valuesEqual(normalizedCurrent, normalizedNext)) {
      continue;
    }

    patch[entry.canonicalName] = normalizedNext;
    previousValues[entry.canonicalName] = entry.currentValue;
    changedKeys.push(entry.canonicalName);
  }

  return { patch, previousValues, changedKeys };
}
