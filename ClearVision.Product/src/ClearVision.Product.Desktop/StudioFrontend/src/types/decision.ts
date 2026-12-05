import type { OperatorMetadata, ProjectFlowData } from '@/types/studio';

export type DecisionValueType = 'Boolean' | 'String' | 'Integer' | 'Float';
export type DecisionRuleKind = 'Boolean' | 'StringMap' | 'NumericComparison';
export type DecisionComparator = 'Equal' | 'NotEqual' | 'GreaterThan' | 'GreaterThanOrEqual' | 'LessThan' | 'LessThanOrEqual';
export type MissingDecisionPolicy = 'Undetermined' | 'NotApplicable' | 'Invalid';

export interface FinalDecisionBindingDto {
  sourceOperatorId: string;
  sourceOutputPortId: string | null;
  sourceOutputName: string | null;
  dataType: DecisionValueType;
  rule: DecisionRuleKind;
  trueMeansOk?: boolean;
  okValue?: string | null;
  ngValue?: string | null;
  comparator?: DecisionComparator | null;
  threshold?: number | null;
}

export interface DecisionConfigurationDto {
  finalDecisionBinding: FinalDecisionBindingDto | null;
  missingDecisionPolicy: MissingDecisionPolicy;
}

export interface DecisionOutputCandidate {
  operatorId: string;
  operatorName: string;
  outputPortId: string | null;
  outputName: string;
  dataType: DecisionValueType;
  rule: DecisionRuleKind;
  defaultTrueMeansOk?: boolean | null;
  defaultOkValue?: string | null;
  defaultNgValue?: string | null;
  requiredOkValue?: string | null;
  requiredNgValue?: string | null;
}

export interface DecisionValidationIssue {
  code: string;
  message: string;
  operatorId?: string | null;
  outputName?: string | null;
}

export interface ValidateDecisionConfigurationRequest {
  id?: string;
  name?: string;
  operators: Record<string, unknown>[];
  connections: Record<string, unknown>[];
  decisionConfiguration: DecisionConfigurationDto | null;
}

export interface ValidateDecisionConfigurationResponse {
  isValid: boolean;
  issues: DecisionValidationIssue[];
  warnings: DecisionValidationIssue[];
  eligibleOutputs: DecisionOutputCandidate[] | null;
}

export const DECISION_COMPARATORS: readonly DecisionComparator[] = ['Equal', 'NotEqual', 'GreaterThan', 'GreaterThanOrEqual', 'LessThan', 'LessThanOrEqual'];
export const MISSING_DECISION_POLICIES: readonly MissingDecisionPolicy[] = ['Undetermined', 'NotApplicable', 'Invalid'];
const RULES = new Set<string>(['Boolean', 'StringMap', 'NumericComparison']);
const COMPARATORS = new Set<string>(DECISION_COMPARATORS);
const POLICIES = new Set<string>(MISSING_DECISION_POLICIES);

const read = (src: Record<string, unknown> | null | undefined, key: string): unknown =>
  src ? (src[key] ?? src[key[0].toUpperCase() + key.slice(1)]) : undefined;

const optText = (val: unknown): string | null => {
  if (val === null || val === undefined) return null;
  const text = String(val).trim();
  return text.length > 0 ? text : null;
};

const VALUE_TYPE_MAP: Record<string, DecisionValueType> = {
  '1': 'Integer', '2': 'Float', '3': 'Boolean', '4': 'String',
  boolean: 'Boolean', bool: 'Boolean', string: 'String', text: 'String',
  integer: 'Integer', int: 'Integer', int32: 'Integer', int64: 'Integer',
  float: 'Float', double: 'Float', single: 'Float', number: 'Float',
};

export function normalizeDecisionValueType(raw: unknown): DecisionValueType | null {
  return VALUE_TYPE_MAP[String(raw ?? '').trim().toLowerCase()] ?? null;
}

export function getDefaultRuleForValueType(dataType: DecisionValueType): DecisionRuleKind {
  return dataType === 'Boolean' ? 'Boolean' : dataType === 'String' ? 'StringMap' : 'NumericComparison';
}

export function normalizeMissingDecisionPolicy(raw: unknown): MissingDecisionPolicy {
  const value = String(raw ?? '').trim();
  return POLICIES.has(value) ? (value as MissingDecisionPolicy) : 'Undetermined';
}

export function getDecisionCandidateKey(operatorId: string | null | undefined, outputPortId: string | null | undefined, outputName?: string | null): string {
  const op = String(operatorId ?? '').trim().toLowerCase();
  const port = String(outputPortId ?? '').trim().toLowerCase();
  return port ? `${op}:port:${port}` : `${op}:name:${String(outputName ?? '').trim().toLowerCase()}`;
}

export function buildDecisionConfigurationDto(
  binding: FinalDecisionBindingDto | null,
  missingDecisionPolicy: MissingDecisionPolicy
): DecisionConfigurationDto {
  const policy = normalizeMissingDecisionPolicy(missingDecisionPolicy);
  if (!binding) return { finalDecisionBinding: null, missingDecisionPolicy: policy };
  const base = {
    sourceOperatorId: binding.sourceOperatorId.trim(),
    sourceOutputPortId: optText(binding.sourceOutputPortId),
    sourceOutputName: optText(binding.sourceOutputName),
    dataType: binding.dataType,
    rule: binding.rule,
  };
  if (binding.rule === 'Boolean') return { finalDecisionBinding: { ...base, trueMeansOk: binding.trueMeansOk !== false }, missingDecisionPolicy: policy };
  if (binding.rule === 'StringMap') return { finalDecisionBinding: { ...base, okValue: optText(binding.okValue), ngValue: optText(binding.ngValue) }, missingDecisionPolicy: policy };
  const threshold = typeof binding.threshold === 'number' && Number.isFinite(binding.threshold) ? binding.threshold : null;
  const comparator = binding.comparator && COMPARATORS.has(binding.comparator) ? binding.comparator : null;
  return { finalDecisionBinding: { ...base, comparator, threshold }, missingDecisionPolicy: policy };
}

export function createBindingFromCandidate(c: DecisionOutputCandidate): FinalDecisionBindingDto {
  return buildDecisionConfigurationDto(
    { sourceOperatorId: c.operatorId, sourceOutputPortId: c.outputPortId, sourceOutputName: c.outputName, dataType: c.dataType, rule: c.rule, trueMeansOk: c.defaultTrueMeansOk ?? true, okValue: c.defaultOkValue ?? null, ngValue: c.defaultNgValue ?? null },
    'Undetermined'
  ).finalDecisionBinding!;
}

export function normalizeDecisionConfiguration(raw: Record<string, unknown> | null | undefined): DecisionConfigurationDto {
  const policy = normalizeMissingDecisionPolicy(read(raw, 'missingDecisionPolicy'));
  const rawBinding = read(raw, 'finalDecisionBinding');
  if (!rawBinding || typeof rawBinding !== 'object') return { finalDecisionBinding: null, missingDecisionPolicy: policy };
  const b = rawBinding as Record<string, unknown>;
  const sourceOperatorId = optText(read(b, 'sourceOperatorId'));
  if (!sourceOperatorId) return { finalDecisionBinding: null, missingDecisionPolicy: policy };
  const dataType = normalizeDecisionValueType(read(b, 'dataType')) ?? 'Boolean';
  const rawRule = String(read(b, 'rule') ?? '').trim();
  const rule = RULES.has(rawRule) ? (rawRule as DecisionRuleKind) : getDefaultRuleForValueType(dataType);
  const rawTh = read(b, 'threshold');
  const parsedTh = rawTh === null || rawTh === undefined || rawTh === '' ? null : Number(rawTh);
  const rawComp = String(read(b, 'comparator') ?? '').trim();
  return buildDecisionConfigurationDto(
    { sourceOperatorId, sourceOutputPortId: optText(read(b, 'sourceOutputPortId')), sourceOutputName: optText(read(b, 'sourceOutputName')), dataType, rule, trueMeansOk: read(b, 'trueMeansOk') !== false, okValue: optText(read(b, 'okValue')), ngValue: optText(read(b, 'ngValue')), comparator: COMPARATORS.has(rawComp) ? (rawComp as DecisionComparator) : null, threshold: parsedTh !== null && Number.isFinite(parsedTh) ? parsedTh : null },
    policy
  );
}

export function extractDecisionOutputCandidates(
  flow: ProjectFlowData | null | undefined,
  operatorMap?: Map<string, OperatorMetadata>
): DecisionOutputCandidate[] {
  const candidates: DecisionOutputCandidate[] = [];
  for (const item of Array.isArray(flow?.operators) ? flow.operators : []) {
    if (!item || typeof item !== 'object') continue;
    const op = item as Record<string, unknown>;
    if (read(op, 'isEnabled') === false || op.disabled === true) continue;
    const operatorId = optText(read(op, 'id'));
    if (!operatorId) continue;
    const opType = String(read(op, 'type') ?? '').trim();
    const meta = opType ? operatorMap?.get(opType) : undefined;
    const operatorName = String(read(op, 'name') ?? op.title ?? meta?.displayName ?? opType ?? operatorId);
    const metaPorts = Array.isArray(meta?.outputPorts) ? meta.outputPorts : [];
    const ownPorts = read(op, 'outputPorts') ?? op.outputs;
    for (const rawPort of Array.isArray(ownPorts) && ownPorts.length > 0 ? ownPorts : metaPorts) {
      if (!rawPort || typeof rawPort !== 'object') continue;
      const port = rawPort as Record<string, unknown>;
      const outputName = optText(read(port, 'name'));
      if (!outputName) continue;
      const metaPort = metaPorts.find((mp) => String(read(mp, 'name') ?? '').toLowerCase() === outputName.toLowerCase());
      const dataType = normalizeDecisionValueType(read(port, 'dataType') ?? read(metaPort, 'dataType'));
      if (!dataType) continue;
      candidates.push({ operatorId, operatorName, outputPortId: optText(read(port, 'id')), outputName, dataType, rule: getDefaultRuleForValueType(dataType), defaultTrueMeansOk: dataType === 'Boolean' ? true : null });
    }
  }
  const cmp = (a: string, b: string) => (a.toLowerCase() < b.toLowerCase() ? -1 : a.toLowerCase() > b.toLowerCase() ? 1 : 0);
  return candidates.sort((a, b) => cmp(a.operatorName, b.operatorName) || cmp(a.outputName, b.outputName));
}

export function buildValidateDecisionRequest(flow: ProjectFlowData | null | undefined, decisionConfiguration: DecisionConfigurationDto | null): ValidateDecisionConfigurationRequest {
  const src = (flow ?? {}) as Record<string, unknown>;
  const id = optText(read(src, 'id'));
  const name = optText(read(src, 'name'));
  return { ...(id ? { id } : {}), ...(name ? { name } : {}), operators: Array.isArray(src.operators) ? (src.operators as Record<string, unknown>[]) : [], connections: Array.isArray(src.connections) ? (src.connections as Record<string, unknown>[]) : [], decisionConfiguration };
}

const parseIssues = (raw: unknown): DecisionValidationIssue[] =>
  Array.isArray(raw)
    ? raw.flatMap((entry): DecisionValidationIssue[] => {
        if (typeof entry === 'string' && entry.trim()) return [{ code: 'DECISION_VALIDATION_NOTICE', message: entry.trim() }];
        if (!entry || typeof entry !== 'object') return [];
        const r = entry as Record<string, unknown>;
        const code = String(read(r, 'code') ?? '').trim();
        const message = String(read(r, 'message') ?? '').trim();
        return code || message ? [{ code, message, operatorId: optText(read(r, 'operatorId')), outputName: optText(read(r, 'outputName')) }] : [];
      })
    : [];

export function normalizeValidateDecisionResponse(raw: unknown): ValidateDecisionConfigurationResponse {
  const rec = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  const rawEligible = read(rec, 'eligibleOutputs');
  const eligibleOutputs = Array.isArray(rawEligible)
    ? rawEligible.flatMap((entry): DecisionOutputCandidate[] => {
        if (!entry || typeof entry !== 'object') return [];
        const item = entry as Record<string, unknown>;
        const operatorId = optText(read(item, 'operatorId'));
        const outputName = optText(read(item, 'outputName'));
        const dataType = normalizeDecisionValueType(read(item, 'dataType'));
        if (!operatorId || !outputName || !dataType) return [];
        const rawRule = String(read(item, 'rule') ?? '').trim();
        const rawBool = read(item, 'defaultTrueMeansOk');
        return [{ operatorId, operatorName: String(read(item, 'operatorName') ?? operatorId), outputPortId: optText(read(item, 'outputPortId')), outputName, dataType, rule: RULES.has(rawRule) ? (rawRule as DecisionRuleKind) : getDefaultRuleForValueType(dataType), defaultTrueMeansOk: typeof rawBool === 'boolean' ? rawBool : null, defaultOkValue: optText(read(item, 'defaultOkValue')), defaultNgValue: optText(read(item, 'defaultNgValue')), requiredOkValue: optText(read(item, 'requiredOkValue')), requiredNgValue: optText(read(item, 'requiredNgValue')) }];
      })
    : null;
  const issues = parseIssues(read(rec, 'issues'));
  return { isValid: Boolean(read(rec, 'isValid')) && issues.length === 0, issues, warnings: parseIssues(read(rec, 'warnings')), eligibleOutputs };
}
