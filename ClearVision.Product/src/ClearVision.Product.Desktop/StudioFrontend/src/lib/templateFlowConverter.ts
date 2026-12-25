import { apiClient, ApiError } from '@/lib/apiClient';
import { createClientUuid } from '@/lib/utils';
import type { OperatorMetadata, ProjectFlowData } from '@/types/studio';

export interface ScenarioPackageBindingDto {
  packageKey: string;
  packageVersion: string;
  assetVersionIds: string[];
  requiredResources: string[];
}

export interface FlowTemplateDto {
  id: string;
  name: string;
  description: string;
  industry: string;
  tags: string[];
  flowJson: string;
  templateVersion?: string;
  scenarioKey?: string | null;
  scenarioPackage?: ScenarioPackageBindingDto | null;
  createdAt?: string;
}

export interface TemplateUpsertPayload {
  name: string;
  description?: string;
  industry?: string;
  tags?: string[];
  flowJson?: string;
  flowData?: ProjectFlowData;
}

export type StationUiPreset = 'Auto' | 'Operator' | 'Engineer';

export type StationCardVisibility = 'Auto' | 'Show' | 'Hide';

export interface StationUiCardOverridesDto {
  cameraStatus?: StationCardVisibility;
  plcStatus?: StationCardVisibility;
  yieldMetrics?: StationCardVisibility;
  primaryOutputs?: StationCardVisibility;
  runtimeParameters?: StationCardVisibility;
  globalVariables?: StationCardVisibility;
  recentResults?: StationCardVisibility;
  runtimeLog?: StationCardVisibility;
}

export interface StationUiToolbarPolicyDto {
  allowLocalPackagePicker?: boolean | null;
  allowOfflineImageTest?: boolean | null;
  allowHardwareSettings?: boolean | null;
}

export interface StationUiProfileDto {
  preset: StationUiPreset;
  cards?: StationUiCardOverridesDto;
  toolbar?: StationUiToolbarPolicyDto;
  highlightedOutputs?: string[];
}

export function createDefaultStationUiProfile(): StationUiProfileDto {
  return {
    preset: 'Auto',
    cards: {
      cameraStatus: 'Auto',
      plcStatus: 'Auto',
      yieldMetrics: 'Auto',
      primaryOutputs: 'Auto',
      runtimeParameters: 'Auto',
      globalVariables: 'Auto',
      recentResults: 'Auto',
      runtimeLog: 'Auto',
    },
    toolbar: {
      allowLocalPackagePicker: null,
      allowOfflineImageTest: null,
      allowHardwareSettings: null,
    },
    highlightedOutputs: [],
  };
}

export function hasCustomStationUiProfile(profile: StationUiProfileDto | null | undefined): boolean {
  if (!profile) return false;
  if (profile.preset !== 'Auto') return true;
  if (profile.highlightedOutputs?.some((item) => item.trim().length > 0)) return true;
  const cards = profile.cards;
  if (
    cards &&
    Object.values(cards).some((value) => value !== undefined && value !== 'Auto')
  ) {
    return true;
  }
  const toolbar = profile.toolbar;
  if (
    toolbar &&
    (toolbar.allowLocalPackagePicker !== null && toolbar.allowLocalPackagePicker !== undefined ||
      toolbar.allowOfflineImageTest !== null && toolbar.allowOfflineImageTest !== undefined ||
      toolbar.allowHardwareSettings !== null && toolbar.allowHardwareSettings !== undefined)
  ) {
    return true;
  }
  return false;
}

export function normalizeStationUiProfile(profile: StationUiProfileDto | null | undefined): StationUiProfileDto | undefined {
  if (!profile || !hasCustomStationUiProfile(profile)) return undefined;
  const highlightedOutputs = Array.from(
    new Set((profile.highlightedOutputs ?? []).map((item) => item.trim()).filter((item) => item.length > 0))
  ).slice(0, 20);

  const cards: StationUiCardOverridesDto = {};
  if (profile.cards) {
    for (const [key, value] of Object.entries(profile.cards)) {
      if (value && value !== 'Auto') {
        cards[key as keyof StationUiCardOverridesDto] = value;
      }
    }
  }

  const toolbar: StationUiToolbarPolicyDto = {};
  if (profile.toolbar) {
    if (profile.toolbar.allowLocalPackagePicker !== null && profile.toolbar.allowLocalPackagePicker !== undefined) {
      toolbar.allowLocalPackagePicker = profile.toolbar.allowLocalPackagePicker;
    }
    if (profile.toolbar.allowOfflineImageTest !== null && profile.toolbar.allowOfflineImageTest !== undefined) {
      toolbar.allowOfflineImageTest = profile.toolbar.allowOfflineImageTest;
    }
    if (profile.toolbar.allowHardwareSettings !== null && profile.toolbar.allowHardwareSettings !== undefined) {
      toolbar.allowHardwareSettings = profile.toolbar.allowHardwareSettings;
    }
  }

  return {
    preset: profile.preset,
    ...(Object.keys(cards).length > 0 ? { cards } : {}),
    ...(Object.keys(toolbar).length > 0 ? { toolbar } : {}),
    ...(highlightedOutputs.length > 0 ? { highlightedOutputs } : {}),
  };
}

export interface ExportRuntimePackageRequest {
  targetRootDirectory?: string;
  flow?: ProjectFlowData;
  registerForStationDeployment?: boolean;
  stationUiProfile?: StationUiProfileDto;
}

export interface RuntimeValidationReportDto {
  generatedAtUtc?: string;
  isValid: boolean;
  flowHash?: string | null;
  errors?: string[];
  warnings?: string[];
  notes?: string[];
}

export interface RuntimePackageValidationIssueDto {
  severity: string;
  code: string;
  message: string;
  relativePath?: string | null;
}

export interface ExportRuntimePackageResponse {
  packageRootPath: string;
  packageId: string;
  packageName: string;
  flowHash: string;
  registeredForStationDeployment: boolean;
  stationPackageId?: string | null;
  stationPackage?: Record<string, unknown> | null;
  stationUiPreset?: string | null;
  validationReport?: RuntimeValidationReportDto | null;
  readmePath?: string | null;
}

interface SkeletonOperator {
  tempId?: string;
  operatorType?: string;
  type?: string;
  displayName?: string;
  parameters?: Record<string, unknown>;
}

interface SkeletonConnection {
  sourceTempId?: string;
  sourcePortName?: string;
  targetTempId?: string;
  targetPortName?: string;
}

interface BuiltPortDto {
  id: string;
  name: string;
  displayName?: string;
  description?: string;
  dataType: string;
  direction: 0 | 1;
  isRequired: boolean;
}

const SEVERITY_LABELS: Record<string, string> = {
  '0': 'Info',
  info: 'Info',
  '1': 'Warning',
  warning: 'Warning',
  '2': 'Error',
  error: 'Error',
};

function cloneJson<T>(value: T): T {
  return JSON.parse(JSON.stringify(value)) as T;
}

function parseJsonObject(raw: string | Record<string, unknown>): Record<string, unknown> {
  return typeof raw === 'string' ? (JSON.parse(raw) as Record<string, unknown>) : raw;
}

function tryParseJsonObject(raw: string | Record<string, unknown> | null | undefined): Record<string, unknown> | null {
  if (!raw) return null;
  try {
    return parseJsonObject(raw);
  } catch {
    return null;
  }
}

export function isCanvasFlow(flow: unknown): flow is ProjectFlowData {
  if (!flow || typeof flow !== 'object') return false;
  const candidate = flow as { operators?: unknown; connections?: unknown };
  if (!Array.isArray(candidate.operators) || !Array.isArray(candidate.connections) || candidate.operators.length === 0) {
    return false;
  }
  const first = candidate.operators[0] as Record<string, unknown> | undefined;
  return Boolean(first && first.id && first.type);
}

export function isCustomTemplate(template: Pick<FlowTemplateDto, 'flowJson' | 'scenarioKey'>): boolean {
  if (template.scenarioKey) return false;
  return isCanvasFlow(tryParseJsonObject(template.flowJson));
}

export function estimateTemplateOperatorCount(flowJson: string | Record<string, unknown> | null | undefined): number {
  const parsed = tryParseJsonObject(flowJson);
  return Array.isArray(parsed?.operators) ? parsed.operators.length : 0;
}

export function buildOperatorMetadataLookup(
  source?: Map<string, OperatorMetadata> | readonly OperatorMetadata[] | null
): Map<string, OperatorMetadata> {
  const lookup = new Map<string, OperatorMetadata>();
  if (!source) return lookup;
  const list = source instanceof Map ? Array.from(source.values()) : source;
  for (const op of list) {
    if (op?.type) lookup.set(String(op.type).toLowerCase(), op);
  }
  return lookup;
}

function buildLayout(
  operators: Array<SkeletonOperator & { resolvedTempId: string }>,
  connections: SkeletonConnection[]
): Map<string, { x: number; y: number }> {
  const depth = new Map<string, number>();
  for (const op of operators) depth.set(op.resolvedTempId, 0);

  for (let i = 0; i < operators.length; i += 1) {
    for (const conn of connections) {
      if (!conn.sourceTempId || !conn.targetTempId) continue;
      const nextDepth = (depth.get(conn.sourceTempId) ?? 0) + 1;
      if ((depth.get(conn.targetTempId) ?? 0) < nextDepth) {
        depth.set(conn.targetTempId, nextDepth);
      }
    }
  }

  const laneCounter = new Map<number, number>();
  const layout = new Map<string, { x: number; y: number }>();
  for (const op of operators) {
    const level = depth.get(op.resolvedTempId) ?? 0;
    const lane = laneCounter.get(level) ?? 0;
    laneCounter.set(level, lane + 1);
    layout.set(op.resolvedTempId, { x: 140 + level * 250, y: 120 + lane * 150 });
  }
  return layout;
}

function collectRequiredPorts(
  connections: SkeletonConnection[],
  ownerKey: 'sourceTempId' | 'targetTempId',
  portNameKey: 'sourcePortName' | 'targetPortName'
): Map<string, Set<string>> {
  const result = new Map<string, Set<string>>();
  for (const conn of connections) {
    const ownerId = conn[ownerKey];
    const portName = conn[portNameKey];
    if (!ownerId || !portName) continue;
    let ports = result.get(ownerId);
    if (!ports) {
      ports = new Set<string>();
      result.set(ownerId, ports);
    }
    ports.add(String(portName));
  }
  return result;
}

function buildPorts(
  metadataPorts: Record<string, unknown>[] | undefined,
  requiredPortNames: Set<string> | undefined,
  isInput: boolean,
  generateId: () => string
): BuiltPortDto[] {
  const ports: BuiltPortDto[] = [];
  const existingNames = new Set<string>();
  const direction: 0 | 1 = isInput ? 0 : 1;

  for (const metaPort of metadataPorts ?? []) {
    const name = String(metaPort.name ?? metaPort.Name ?? '').trim();
    if (!name) continue;
    ports.push({
      id: generateId(),
      name,
      displayName: String(metaPort.displayName ?? metaPort.DisplayName ?? name),
      description: String(metaPort.description ?? metaPort.Description ?? ''),
      dataType: String(metaPort.dataType ?? metaPort.DataType ?? 'Any'),
      direction,
      isRequired: Boolean(metaPort.isRequired ?? metaPort.IsRequired),
    });
    existingNames.add(name.toLowerCase());
  }

  for (const requiredName of requiredPortNames ?? []) {
    if (existingNames.has(requiredName.toLowerCase())) continue;
    ports.push({
      id: generateId(),
      name: requiredName,
      dataType: 'Any',
      direction,
      isRequired: false,
    });
    existingNames.add(requiredName.toLowerCase());
  }

  if (!metadataPorts && ports.length === 0) {
    ports.push({
      id: generateId(),
      name: isInput ? 'Input' : 'Output',
      dataType: 'Any',
      direction,
      isRequired: false,
    });
  }

  return ports;
}

function resolveTemplateValue(values: Record<string, unknown>, parameterName: string): unknown {
  if (Object.prototype.hasOwnProperty.call(values, parameterName)) {
    return values[parameterName];
  }
  const lower = parameterName.toLowerCase();
  const matchedKey = Object.keys(values).find((key) => key.toLowerCase() === lower);
  return matchedKey ? values[matchedKey] : undefined;
}

function convertValueByType(rawValue: unknown, dataType: string): unknown {
  const normalized = dataType.toLowerCase();
  if (normalized === 'int' || normalized === 'integer') {
    const parsed = Number.parseInt(String(rawValue), 10);
    return Number.isNaN(parsed) ? 0 : parsed;
  }
  if (normalized === 'double' || normalized === 'float' || normalized === 'number') {
    const parsed = Number.parseFloat(String(rawValue));
    return Number.isNaN(parsed) ? 0 : parsed;
  }
  if (normalized === 'bool' || normalized === 'boolean') {
    return typeof rawValue === 'boolean' ? rawValue : String(rawValue).toLowerCase() === 'true';
  }
  return rawValue;
}

function buildParameterList(
  metadataParameters: Record<string, unknown>[] | undefined,
  templateParameters: Record<string, unknown> | undefined,
  generateId: () => string
): Record<string, unknown>[] {
  const values = templateParameters && typeof templateParameters === 'object' ? templateParameters : {};
  const list: Record<string, unknown>[] = [];
  const seen = new Set<string>();

  for (const rawParam of metadataParameters ?? []) {
    const name = String(rawParam.name ?? rawParam.Name ?? '').trim();
    if (!name) continue;
    const dataType = String(rawParam.dataType ?? rawParam.DataType ?? 'string');
    const resolved = resolveTemplateValue(values, name);
    const defaultValue = rawParam.defaultValue ?? rawParam.DefaultValue ?? null;
    const minValue = rawParam.minValue ?? rawParam.MinValue ?? rawParam.min ?? rawParam.Min;
    const maxValue = rawParam.maxValue ?? rawParam.MaxValue ?? rawParam.max ?? rawParam.Max;

    list.push({
      id: generateId(),
      name,
      displayName: String(rawParam.displayName ?? rawParam.DisplayName ?? name),
      description: String(rawParam.description ?? rawParam.Description ?? ''),
      dataType,
      defaultValue,
      ...(minValue !== undefined ? { minValue } : {}),
      ...(maxValue !== undefined ? { maxValue } : {}),
      options: rawParam.options ?? rawParam.Options ?? null,
      value: resolved !== undefined ? convertValueByType(resolved, dataType) : defaultValue,
    });
    seen.add(name.toLowerCase());
  }

  for (const [key, value] of Object.entries(values)) {
    if (seen.has(key.toLowerCase())) continue;
    list.push({
      id: generateId(),
      name: key,
      displayName: key,
      description: '',
      dataType: 'string',
      defaultValue: '',
      value: value ?? '',
    });
  }

  return list;
}

function findPortByName(ports: BuiltPortDto[], expectedName: string | undefined): BuiltPortDto | null {
  if (!expectedName) return null;
  const expected = expectedName.toLowerCase();
  return ports.find((port) => port.name.toLowerCase() === expected) ?? null;
}

export function convertTemplateToCanvasFlow(
  template: Pick<FlowTemplateDto, 'flowJson'> | string | Record<string, unknown>,
  operatorMetadata?: Map<string, OperatorMetadata> | readonly OperatorMetadata[] | null,
  generateId: () => string = createClientUuid
): ProjectFlowData {
  const raw =
    typeof template !== 'string' && 'flowJson' in template && template.flowJson !== undefined
      ? (template.flowJson as string | Record<string, unknown>)
      : (template as string | Record<string, unknown>);
  const parsedFlow = parseJsonObject(raw);

  if (isCanvasFlow(parsedFlow)) {
    const cloned = cloneJson(parsedFlow);
    const rawDecision = cloned.decisionConfiguration ?? cloned.DecisionConfiguration ?? null;
    delete cloned.DecisionConfiguration;
    cloned.decisionConfiguration =
      rawDecision && typeof rawDecision === 'object' && !Array.isArray(rawDecision)
        ? (rawDecision as Record<string, unknown>)
        : null;
    return cloned;
  }

  const rawOperators = Array.isArray(parsedFlow?.operators) ? (parsedFlow.operators as SkeletonOperator[]) : [];
  const rawConnections = Array.isArray(parsedFlow?.connections) ? (parsedFlow.connections as SkeletonConnection[]) : [];
  if (rawOperators.length === 0) {
    throw new Error('模板未包含任何算子。');
  }

  const normalizedOperators = rawOperators.map((op, index) => ({
    ...op,
    resolvedTempId: op.tempId || `temp_${index}`,
  }));

  const metadataLookup = buildOperatorMetadataLookup(operatorMetadata);
  const layout = buildLayout(normalizedOperators, rawConnections);
  const requiredInputPorts = collectRequiredPorts(rawConnections, 'targetTempId', 'targetPortName');
  const requiredOutputPorts = collectRequiredPorts(rawConnections, 'sourceTempId', 'sourcePortName');
  const nodeMapping = new Map<string, { id: string; inputs: BuiltPortDto[]; outputs: BuiltPortDto[] }>();

  const operatorDtos = normalizedOperators.map((operator, index) => {
    const tempId = operator.resolvedTempId;
    const operatorType = String(operator.operatorType || operator.type || '');
    const metadata = metadataLookup.get(operatorType.toLowerCase());
    const inputPorts = buildPorts(metadata?.inputPorts, requiredInputPorts.get(tempId), true, generateId);
    const outputPorts = buildPorts(metadata?.outputPorts, requiredOutputPorts.get(tempId), false, generateId);
    const parameters = buildParameterList(
      metadata?.parameters as Record<string, unknown>[] | undefined,
      operator.parameters,
      generateId
    );
    const nodeId = generateId();
    const position = layout.get(tempId) ?? { x: 120 + index * 220, y: 120 };

    nodeMapping.set(tempId, { id: nodeId, inputs: inputPorts, outputs: outputPorts });
    return {
      id: nodeId,
      name: operator.displayName || metadata?.displayName || operatorType,
      type: operatorType,
      x: position.x,
      y: position.y,
      isEnabled: true,
      inputPorts,
      outputPorts,
      parameters,
    };
  });

  const connectionDtos: Record<string, unknown>[] = [];
  for (const conn of rawConnections) {
    if (!conn.sourceTempId || !conn.targetTempId) continue;
    const source = nodeMapping.get(conn.sourceTempId);
    const target = nodeMapping.get(conn.targetTempId);
    if (!source || !target) continue;
    const sourcePort = findPortByName(source.outputs, conn.sourcePortName);
    const targetPort = findPortByName(target.inputs, conn.targetPortName);
    if (!sourcePort || !targetPort) continue;

    connectionDtos.push({
      id: generateId(),
      sourceOperatorId: source.id,
      sourcePortId: sourcePort.id,
      targetOperatorId: target.id,
      targetPortId: targetPort.id,
    });
  }

  const decisionConfig = parsedFlow.decisionConfiguration ?? parsedFlow.DecisionConfiguration;
  return {
    operators: operatorDtos,
    connections: connectionDtos,
    decisionConfiguration: remapSkeletonDecisionConfiguration(decisionConfig, nodeMapping),
  };
}

function remapSkeletonDecisionConfiguration(
  rawConfig: unknown,
  nodeMapping: Map<string, { id: string; inputs: BuiltPortDto[]; outputs: BuiltPortDto[] }>
): Record<string, unknown> | null {
  if (!rawConfig || typeof rawConfig !== 'object') return null;
  const cloned = cloneJson(rawConfig as Record<string, unknown>);
  const rawBinding = (cloned.finalDecisionBinding ?? cloned.FinalDecisionBinding) as Record<string, unknown> | null | undefined;
  delete cloned.FinalDecisionBinding;
  if (!rawBinding || typeof rawBinding !== 'object') {
    return { ...cloned, finalDecisionBinding: null };
  }

  const rawOpId = String(rawBinding.sourceOperatorId ?? rawBinding.SourceOperatorId ?? '').trim();
  const rawPortName = String(rawBinding.sourceOutputName ?? rawBinding.SourceOutputName ?? '').trim();
  const mappedNode = rawOpId ? nodeMapping.get(rawOpId) : undefined;
  const matchedPort = mappedNode ? findPortByName(mappedNode.outputs, rawPortName) : null;
  if (!mappedNode || !matchedPort) {
    return { ...cloned, finalDecisionBinding: null };
  }

  const nextBinding: Record<string, unknown> = {
    ...rawBinding,
    sourceOperatorId: mappedNode.id,
    sourceOutputPortId: matchedPort.id,
    sourceOutputName: matchedPort.name,
  };
  delete nextBinding.SourceOperatorId;
  delete nextBinding.SourceOutputPortId;
  delete nextBinding.SourceOutputName;
  return { ...cloned, finalDecisionBinding: nextBinding };
}

export function extractRuntimeValidationIssues(error: unknown): RuntimePackageValidationIssueDto[] {
  if (!(error instanceof ApiError) || error.status !== 400 || !error.payload) return [];
  const validation = (error.payload.validation ?? error.payload.Validation) as Record<string, unknown> | undefined;
  const rawIssues = validation && typeof validation === 'object' ? (validation.issues ?? validation.Issues) : null;
  if (!Array.isArray(rawIssues)) return [];

  return rawIssues
    .filter((item): item is Record<string, unknown> => Boolean(item) && typeof item === 'object')
    .map((item) => {
      const rawSeverity = item.severity ?? item.Severity;
      const key = String(rawSeverity ?? 'error').toLowerCase();
      return {
        severity: SEVERITY_LABELS[key] ?? String(rawSeverity ?? 'Error'),
        code: String(item.code ?? item.Code ?? ''),
        message: String(item.message ?? item.Message ?? ''),
        relativePath: (item.relativePath ?? item.RelativePath ?? null) as string | null,
      };
    });
}

export async function listTemplates(industry?: string): Promise<FlowTemplateDto[]> {
  const query = industry?.trim() ? `?industry=${encodeURIComponent(industry.trim())}` : '';
  const data = await apiClient.get<FlowTemplateDto[]>(`/templates${query}`);
  return Array.isArray(data) ? data : [];
}

export async function getTemplate(id: string): Promise<FlowTemplateDto> {
  return await apiClient.get<FlowTemplateDto>(`/templates/${encodeURIComponent(id)}`);
}

function normalizeUpsertPayload(payload: TemplateUpsertPayload): TemplateUpsertPayload {
  return {
    name: payload.name.trim(),
    description: (payload.description ?? '').trim(),
    industry: (payload.industry ?? '').trim(),
    tags: payload.tags ?? [],
    ...(payload.flowJson ? { flowJson: payload.flowJson } : {}),
    ...(payload.flowData ? { flowData: payload.flowData } : {}),
  };
}

export async function createTemplate(payload: TemplateUpsertPayload): Promise<FlowTemplateDto> {
  return await apiClient.post<FlowTemplateDto>('/templates', normalizeUpsertPayload(payload));
}

export async function updateTemplate(id: string, payload: TemplateUpsertPayload): Promise<FlowTemplateDto> {
  return await apiClient.put<FlowTemplateDto>(
    `/templates/${encodeURIComponent(id)}`,
    normalizeUpsertPayload(payload)
  );
}

export async function exportRuntimePackage(
  projectId: string,
  request: ExportRuntimePackageRequest = {}
): Promise<ExportRuntimePackageResponse> {
  const body: ExportRuntimePackageRequest = {};
  const trimmedDir = request.targetRootDirectory?.trim();
  if (trimmedDir) body.targetRootDirectory = trimmedDir;
  if (request.flow) body.flow = request.flow;
  if (request.registerForStationDeployment !== undefined) {
    body.registerForStationDeployment = request.registerForStationDeployment;
  }
  const normalizedUi = normalizeStationUiProfile(request.stationUiProfile);
  if (normalizedUi) {
    body.stationUiProfile = normalizedUi;
  }
  return await apiClient.post<ExportRuntimePackageResponse>(
    `/projects/${encodeURIComponent(projectId)}/runtime-package/export`,
    body
  );
}
