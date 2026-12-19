import {
  arePortTypesCompatible,
  resolveCanonicalPortType,
} from '@/engine/core/canvas/portTypeCompatibility.mjs';
import type {
  FlowPortData,
  OperatorNodeData,
  StudioFlowEdge,
} from '@/lib/flowGraphBridge';
import type { OperatorParameter } from '@/types/studio';

export interface ActiveConnectionContext {
  nodeId: string;
  handleId: string | null;
  handleType: 'source' | 'target';
  dataType: string;
}

export interface NodeConnectedPorts {
  inputs: Set<string>;
  outputs: Set<string>;
}

export interface ResolvedNodePorts {
  visibleInputs: FlowPortData[];
  hiddenInputs: FlowPortData[];
  visibleOutputs: FlowPortData[];
  hiddenOutputs: FlowPortData[];
  hiddenInputCount: number;
  hiddenOutputCount: number;
  totalHiddenCount: number;
  isExpanded: boolean;
  isTemporarilyRevealing: boolean;
}

const DEFAULT_MAX_VISIBLE_OUTPUTS = 3;
const DEFAULT_MAX_VISIBLE_INPUTS = 3;

const PRIMARY_STRUCTURAL_PORT_NAMES = new Set([
  'image',
  'outputimage',
  'resultimage',
  'region',
  'segmentationmap',
  'coloredmap',
  'detectionlist',
  'sorteddetections',
  'defects',
  'objects',
  'calibrationdata',
  'contour',
  'contours',
  'bloblist',
  'circle',
  'line',
  'pointcloud',
]);

const PRIMARY_RESULT_PORT_NAMES = new Set([
  'judgmentresult',
  'ismatch',
  'ismatched',
  'accepted',
  'result',
  'score',
  'value',
  'distance',
  'radius',
  'center',
  'position',
  'matchpoint',
  'angle',
  'width',
  'height',
  'area',
  'count',
  'objectcount',
  'defectcount',
  'matchcount',
  'circlecount',
  'classcount',
  'classmasks',
  'topclasslabel',
  'topclassconfidence',
  'text',
  'code',
  'response',
  'status',
  'deltae',
  'offsetx',
  'offsety',
  'correctedx',
  'correctedy',
  'mean',
  'reprojectionerror',
  'calibrationerror',
]);

const DIAGNOSTIC_PORT_NAME_RE =
  /^(requested|resolved|omitted|allsample|inlier|outlier|normalized|raw|subpixel|peakcurvature|taskresolution|modelsource|modelprovenance|postprocess|diagnostics|statuscode|statusmessage|failurereason|skipreason|writeskipped|updatedat|updatedby|readsource|variableid|version|outputformat|compensationmode|analysismode|measurementtype|transformmodel|robustmode|angleconstraint|missingresponse|parseerror|requestpayload|cyclecount|exists|stderror|medianabsolute|modebin|medianbin|peakbin|valleybin|nonzero|samplecount|cornersinside|arearatio|ambiguity|stability|verificationpassed|caliperfit|slotdistances|rowcount|unassigned|assignment|originalimage|classmaskcount|presentclasses|classificationtopk|classificationresult|tasktype|missinglabels|duplicatelabels|filtermode|calibrationasset|calibrationcontenthash)/i;

const DIAGNOSTIC_PORT_SUFFIX_RE =
  /(diagnostics|evidence|failurereason|rejectedreason|provenance)$/i;

export function isDiagnosticOutputPort(port: FlowPortData): boolean {
  const name = String(port.name || '');
  return DIAGNOSTIC_PORT_NAME_RE.test(name) || DIAGNOSTIC_PORT_SUFFIX_RE.test(name);
}

function readParameterString(
  parameters: OperatorParameter[] | undefined,
  paramName: string
): string {
  if (!Array.isArray(parameters)) return '';
  const target = paramName.toLowerCase();
  const found = parameters.find(
    (p) => String(p.name ?? p.Name ?? '').toLowerCase() === target
  );
  if (!found) return '';
  const val = found.value ?? found.Value ?? found.defaultValue ?? found.DefaultValue;
  return typeof val === 'string' ? val.trim() : String(val ?? '').trim();
}

function getOperatorPreferredOutputNames(
  operatorType: string,
  parameters: OperatorParameter[] | undefined
): { names: string[]; exact?: boolean } | null {
  if (operatorType === 'DeepLearning') {
    const taskType = readParameterString(parameters, 'TaskType').toLowerCase();
    if (taskType === 'imageclassification' || taskType === 'classification') {
      return { names: ['Image', 'TopClassLabel', 'TopClassConfidence'] };
    }
    if (taskType === 'semanticsegmentation' || taskType === 'segmentation') {
      return { names: ['Image', 'SegmentationMap', 'ClassMasks'] };
    }
    return { names: ['Image', 'DetectionList', 'ObjectCount'] };
  }
  if (operatorType === 'Filtering') {
    return { names: ['Image'], exact: true };
  }
  return null;
}

function scoreOutputPort(port: FlowPortData, index: number): number {
  const nameLower = String(port.name || '').toLowerCase();
  const dataType = String(port.dataType || port.type || 'Any');

  if (isDiagnosticOutputPort(port)) {
    return 100 - index * 0.01;
  }
  if (PRIMARY_STRUCTURAL_PORT_NAMES.has(nameLower)) {
    return 400 - index * 0.01;
  }
  if (PRIMARY_RESULT_PORT_NAMES.has(nameLower)) {
    return 320 - index * 0.01;
  }
  if (
    dataType === 'Image' ||
    dataType === 'Region' ||
    dataType === 'DetectionList' ||
    dataType === 'DetectionResult' ||
    dataType === 'Contour' ||
    dataType === 'BlobList'
  ) {
    return 280 - index * 0.01;
  }
  if (
    dataType === 'Point' ||
    dataType === 'Rectangle' ||
    dataType === 'CircleData' ||
    dataType === 'LineData' ||
    dataType === 'PointList'
  ) {
    return 220 - index * 0.01;
  }
  return 180 - index * 0.01;
}

export function buildConnectedPortIndex(
  edges: readonly StudioFlowEdge[]
): Map<string, NodeConnectedPorts> {
  const map = new Map<string, NodeConnectedPorts>();
  const ensure = (nodeId: string): NodeConnectedPorts => {
    let entry = map.get(nodeId);
    if (!entry) {
      entry = { inputs: new Set(), outputs: new Set() };
      map.set(nodeId, entry);
    }
    return entry;
  };

  for (const edge of edges) {
    if (edge.source && edge.sourceHandle) {
      ensure(edge.source).outputs.add(edge.sourceHandle);
    }
    if (edge.target && edge.targetHandle) {
      ensure(edge.target).inputs.add(edge.targetHandle);
    }
  }
  return map;
}

export function isPortCompatibleWithActiveConnection(
  nodeId: string,
  operatorType: string,
  port: FlowPortData,
  direction: 'input' | 'output',
  activeConnection: ActiveConnectionContext | null | undefined
): boolean {
  if (!activeConnection || activeConnection.nodeId === nodeId) {
    return false;
  }
  const expectsDirection = activeConnection.handleType === 'source' ? 'input' : 'output';
  if (direction !== expectsDirection) {
    return false;
  }
  const canonicalType = resolveCanonicalPortType(
    operatorType,
    port.name,
    direction,
    port.dataType || port.type
  );
  return activeConnection.handleType === 'source'
    ? arePortTypesCompatible(activeConnection.dataType, canonicalType)
    : arePortTypesCompatible(canonicalType, activeConnection.dataType);
}

export function resolveNodeVisiblePorts(
  nodeId: string,
  data: OperatorNodeData,
  options: {
    connected?: NodeConnectedPorts | null;
    expanded?: boolean;
    activeConnection?: ActiveConnectionContext | null;
    maxDefaultOutputs?: number;
    maxDefaultInputs?: number;
  } = {}
): ResolvedNodePorts {
  const inputs = data.inputs ?? [];
  const outputs = data.outputs ?? [];
  const connectedInputs = options.connected?.inputs ?? new Set<string>();
  const connectedOutputs = options.connected?.outputs ?? new Set<string>();
  const expanded = Boolean(options.expanded);
  const maxOutputs = options.maxDefaultOutputs ?? DEFAULT_MAX_VISIBLE_OUTPUTS;
  const maxInputs = options.maxDefaultInputs ?? DEFAULT_MAX_VISIBLE_INPUTS;
  const activeConn = options.activeConnection ?? null;

  if (expanded) {
    return {
      visibleInputs: inputs,
      hiddenInputs: [],
      visibleOutputs: outputs,
      hiddenOutputs: [],
      hiddenInputCount: 0,
      hiddenOutputCount: 0,
      totalHiddenCount: 0,
      isExpanded: true,
      isTemporarilyRevealing: false,
    };
  }

  // 1. Input ports: required + connected are always visible; fill up to maxInputs by declaration order.
  const selectedInputIds = new Set<string>();
  for (const port of inputs) {
    if (port.isRequired || connectedInputs.has(port.id)) {
      selectedInputIds.add(port.id);
    }
  }
  if (selectedInputIds.size < maxInputs) {
    for (const port of inputs) {
      if (selectedInputIds.size >= maxInputs) break;
      selectedInputIds.add(port.id);
    }
  }

  let tempReveal = false;
  if (activeConn && activeConn.nodeId !== nodeId && activeConn.handleType === 'source') {
    for (const port of inputs) {
      if (
        !selectedInputIds.has(port.id) &&
        isPortCompatibleWithActiveConnection(nodeId, data.operatorType, port, 'input', activeConn)
      ) {
        selectedInputIds.add(port.id);
        tempReveal = true;
      }
    }
  }

  // 2. Output ports: connected always visible; core semantic ports fill up to maxOutputs without padding diagnostic ports.
  const selectedOutputIds = new Set<string>();
  const preferred = getOperatorPreferredOutputNames(data.operatorType, data.parameters);

  if (preferred) {
    for (const pref of preferred.names) {
      if (selectedOutputIds.size >= maxOutputs) break;
      const matched = outputs.find(
        (p) => p.name.toLowerCase() === pref.toLowerCase()
      );
      if (matched) selectedOutputIds.add(matched.id);
    }
  }

  const shouldFillMore = !(preferred?.exact && selectedOutputIds.size > 0);
  if (shouldFillMore && selectedOutputIds.size < maxOutputs) {
    const ranked = outputs
      .map((port, idx) => ({ port, score: scoreOutputPort(port, idx) }))
      .filter((item) => !isDiagnosticOutputPort(item.port))
      .sort((a, b) => b.score - a.score);
    for (const item of ranked) {
      if (selectedOutputIds.size >= maxOutputs) break;
      selectedOutputIds.add(item.port.id);
    }
  }

  if (selectedOutputIds.size === 0 && outputs.length > 0) {
    selectedOutputIds.add(outputs[0]!.id);
  }

  // Ensure every connected output port is always visible even beyond maxOutputs.
  for (const port of outputs) {
    if (connectedOutputs.has(port.id)) {
      selectedOutputIds.add(port.id);
    }
  }

  // While dragging from a target handle, temporarily expose compatible hidden outputs on other nodes.
  if (activeConn && activeConn.nodeId !== nodeId && activeConn.handleType === 'target') {
    for (const port of outputs) {
      if (
        !selectedOutputIds.has(port.id) &&
        isPortCompatibleWithActiveConnection(nodeId, data.operatorType, port, 'output', activeConn)
      ) {
        selectedOutputIds.add(port.id);
        tempReveal = true;
      }
    }
  }

  // Preserve original port declaration order for predictable handle layout
  const visibleInputs = inputs.filter((p) => selectedInputIds.has(p.id));
  const hiddenInputs = inputs.filter((p) => !selectedInputIds.has(p.id));
  const visibleOutputs = outputs.filter((p) => selectedOutputIds.has(p.id));
  const hiddenOutputs = outputs.filter((p) => !selectedOutputIds.has(p.id));

  return {
    visibleInputs,
    hiddenInputs,
    visibleOutputs,
    hiddenOutputs,
    hiddenInputCount: hiddenInputs.length,
    hiddenOutputCount: hiddenOutputs.length,
    totalHiddenCount: hiddenInputs.length + hiddenOutputs.length,
    isExpanded: false,
    isTemporarilyRevealing: tempReveal,
  };
}
