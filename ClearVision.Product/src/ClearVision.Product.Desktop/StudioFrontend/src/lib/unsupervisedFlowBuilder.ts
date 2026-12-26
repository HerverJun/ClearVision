import { createClientUuid } from '@/lib/utils';
import type { OperatorMetadata, ProjectFlowData } from '@/types/studio';
import type { UnsupervisedModelRecord } from '@/types/unsupervised';

export interface BuildUnsupervisedFlowResult {
  flow: ProjectFlowData;
  action: 'updated_existing' | 'appended_node' | 'created_chain';
  targetNodeId: string;
}

function readStr(obj: Record<string, unknown>, ...keys: string[]): string {
  for (const key of keys) {
    const value = obj[key];
    if (typeof value === 'string' && value.trim()) return value.trim();
  }
  return '';
}

function clonePorts(rawPorts: Record<string, unknown>[] | undefined, isInput: boolean): Record<string, unknown>[] {
  if (!Array.isArray(rawPorts)) return [];
  return rawPorts.map((port) => ({
    id: createClientUuid(),
    name: readStr(port, 'name', 'Name') || (isInput ? 'Image' : 'Output'),
    displayName: readStr(port, 'displayName', 'DisplayName', 'name', 'Name'),
    dataType: readStr(port, 'dataType', 'DataType') || 'Any',
    direction: isInput ? 'Input' : 'Output',
    isRequired: Boolean(port.isRequired ?? port.IsRequired ?? false),
  }));
}

function buildParametersFromMeta(
  meta: OperatorMetadata | undefined,
  overrides: Record<string, unknown>
): Record<string, unknown>[] {
  const result: Record<string, unknown>[] = [];
  const applied = new Set<string>();
  const baseParams = Array.isArray(meta?.parameters) ? meta!.parameters : [];

  for (const param of baseParams) {
    const name = String(param.name ?? '').trim();
    if (!name) continue;
    const matchedKey = Object.keys(overrides).find((k) => k.toLowerCase() === name.toLowerCase());
    const value = matchedKey !== undefined ? overrides[matchedKey] : (param.value ?? param.defaultValue ?? '');
    if (matchedKey !== undefined) applied.add(matchedKey.toLowerCase());
    result.push({
      ...param,
      id: createClientUuid(),
      name,
      value,
    });
  }

  for (const [key, value] of Object.entries(overrides)) {
    if (applied.has(key.toLowerCase()) || value === undefined || value === null) continue;
    result.push({
      id: createClientUuid(),
      name: key,
      displayName: key,
      dataType: typeof value === 'boolean' ? 'bool' : typeof value === 'number' ? 'double' : 'string',
      value,
    });
  }

  return result;
}

export function buildUnsupervisedOperatorParameters(model: UnsupervisedModelRecord): Record<string, unknown> {
  const threshold = Number.isFinite(model.activeThreshold) ? model.activeThreshold : 0.35;
  const params = model.parameters ?? {};

  if (model.scenario === 'variation_model') {
    return {
      ModelPath: model.artifactPath,
      ScoreThreshold: threshold,
      AbsThreshold: typeof params.AbsThreshold === 'number' ? params.AbsThreshold : 15.0,
      VarThreshold: typeof params.VarThreshold === 'number' ? params.VarThreshold : 3.0,
      EnablePhaseAlignment: typeof params.EnablePhaseAlignment === 'boolean' ? params.EnablePhaseAlignment : true,
    };
  }

  if (model.scenario === 'patchcore') {
    const extractor = model.featureExtractorId || String(params.FeatureExtractorId ?? 'lab_gradient_stats');
    return {
      Mode: 'inference',
      ModelId: '',
      FeatureBankPath: model.artifactPath,
      Threshold: threshold,
      FeatureExtractorId: extractor,
      EmbeddingModelPath: model.companionModelPath ?? '',
      EmbeddingManifestPath: model.companionManifestPath ?? '',
      EnableCandidateProfile: false,
      CandidateProfile: 'default',
    };
  }

  return {
    ModelPath: model.artifactPath,
    ScoreThreshold: threshold,
    MinAbnormalAreaRatio: typeof params.MinAbnormalAreaRatio === 'number' ? params.MinAbnormalAreaRatio : 0.005,
  };
}

function patchNodeParameters(node: Record<string, unknown>, overrides: Record<string, unknown>): void {
  const existingParams = Array.isArray(node.parameters)
    ? (node.parameters as Record<string, unknown>[])
    : Array.isArray(node.Parameters)
      ? (node.Parameters as Record<string, unknown>[])
      : [];

  for (const [key, value] of Object.entries(overrides)) {
    if (value === undefined || value === null) continue;
    const matched = existingParams.find((p) => readStr(p, 'name', 'Name').toLowerCase() === key.toLowerCase());
    if (matched) {
      if ('Value' in matched) matched.Value = value;
      matched.value = value;
    } else {
      existingParams.push({
        id: createClientUuid(),
        name: key,
        displayName: key,
        dataType: typeof value === 'boolean' ? 'bool' : typeof value === 'number' ? 'double' : 'string',
        value,
      });
    }
  }

  node.parameters = existingParams;
}

function findPortId(
  node: Record<string, unknown>,
  isInput: boolean,
  preferredName: string,
  requireImageType = false
): string | null {
  const list = isInput
    ? ((node.inputPorts ?? node.InputPorts ?? node.inputs) as Record<string, unknown>[] | undefined)
    : ((node.outputPorts ?? node.OutputPorts ?? node.outputs) as Record<string, unknown>[] | undefined);
  if (!Array.isArray(list) || list.length === 0) return null;
  const isImagePort = (p: Record<string, unknown>): boolean => {
    const dt = readStr(p, 'dataType', 'DataType').toLowerCase();
    return dt === 'image';
  };
  if (requireImageType) {
    const exactImage = list.find(
      (p) => readStr(p, 'name', 'Name').toLowerCase() === preferredName.toLowerCase() && isImagePort(p)
    );
    const anyImage = list.find(isImagePort);
    const chosen = exactImage ?? anyImage;
    return chosen ? readStr(chosen, 'id', 'Id') || null : null;
  }
  const exact = list.find((p) => readStr(p, 'name', 'Name').toLowerCase() === preferredName.toLowerCase());
  const byType = list.find(isImagePort);
  const chosen = exact ?? byType ?? list[0];
  return chosen ? readStr(chosen, 'id', 'Id') || null : null;
}

function createOperatorNode(
  type: string,
  name: string,
  x: number,
  y: number,
  meta: OperatorMetadata | undefined,
  paramOverrides: Record<string, unknown>
): Record<string, unknown> {
  return {
    id: createClientUuid(),
    name,
    type,
    x,
    y,
    isEnabled: true,
    inputPorts: clonePorts(meta?.inputPorts, true),
    outputPorts: clonePorts(meta?.outputPorts, false),
    parameters: buildParametersFromMeta(meta, paramOverrides),
  };
}

/**
 * 将无监督全局模型应用至工程画布流程（纯函数，无副作用）：
 * - 画布为空：生成标准 3 节点闭环（ImageAcquisition -> 推理节点 -> ResultOutput）
 * - 画布已有同类型推理节点且 mode='update_or_append'：原地更新模型路径与校准阈值
 * - 否则：在最右侧追加推理节点并自动连接上游图像输出端口
 */
export function buildFlowWithUnsupervisedModel(options: {
  baseFlow?: ProjectFlowData | null;
  model: UnsupervisedModelRecord;
  operatorMap: Map<string, OperatorMetadata>;
  mode?: 'update_or_append' | 'append_new';
  sampleImagePath?: string | null;
}): BuildUnsupervisedFlowResult {
  const { model, operatorMap, mode = 'update_or_append', sampleImagePath } = options;
  const clonedFlow: ProjectFlowData = options.baseFlow
    ? (JSON.parse(JSON.stringify(options.baseFlow)) as ProjectFlowData)
    : { name: `${model.name}检测流程`, operators: [], connections: [] };

  const operators = Array.isArray(clonedFlow.operators) ? clonedFlow.operators : [];
  const connections = Array.isArray(clonedFlow.connections) ? clonedFlow.connections : [];
  clonedFlow.operators = operators;
  clonedFlow.connections = connections;

  const overrides = buildUnsupervisedOperatorParameters(model);
  const inferMeta = operatorMap.get(model.operatorType);

  if (operators.length === 0) {
    const acqMeta = operatorMap.get('ImageAcquisition');
    const outMeta = operatorMap.get('ResultOutput');
    const acqNode = createOperatorNode(
      'ImageAcquisition',
      '图像采集',
      120,
      200,
      acqMeta,
      sampleImagePath ? { SourceType: 'File', FilePath: sampleImagePath } : { SourceType: 'File' }
    );
    const inferNode = createOperatorNode(
      model.operatorType,
      model.name,
      440,
      200,
      inferMeta,
      overrides
    );
    const outNode = createOperatorNode('ResultOutput', '结果输出', 780, 200, outMeta, {});

    operators.push(acqNode, inferNode, outNode);

    const acqImgOut = findPortId(acqNode, false, 'Image');
    const inferImgIn = findPortId(inferNode, true, 'Image');
    if (acqImgOut && inferImgIn) {
      connections.push({
        id: createClientUuid(),
        sourceOperatorId: acqNode.id,
        sourcePortId: acqImgOut,
        targetOperatorId: inferNode.id,
        targetPortId: inferImgIn,
      });
    }

    const inferImgOut = findPortId(inferNode, false, model.scenario === 'patchcore' ? 'AnomalyMap' : 'Image');
    const outImgIn = findPortId(outNode, true, 'Image');
    if (inferImgOut && outImgIn) {
      connections.push({
        id: createClientUuid(),
        sourceOperatorId: inferNode.id,
        sourcePortId: inferImgOut,
        targetOperatorId: outNode.id,
        targetPortId: outImgIn,
      });
    }

    const isAnomalyPort = findPortId(inferNode, false, 'IsAnomaly');
    if (isAnomalyPort) {
      clonedFlow.decisionConfiguration = {
        finalDecisionBinding: {
          sourceOperatorId: inferNode.id,
          sourceOutputPortId: isAnomalyPort,
          sourceOutputName: 'IsAnomaly',
          dataType: 'Boolean',
          rule: 'Boolean',
          trueMeansOk: false,
        },
        missingDecisionPolicy: 'Invalid',
      };
    }

    return { flow: clonedFlow, action: 'created_chain', targetNodeId: String(inferNode.id) };
  }

  if (mode === 'update_or_append') {
    const existing = operators.find(
      (op) => readStr(op, 'type', 'Type').toLowerCase() === model.operatorType.toLowerCase()
    );
    if (existing) {
      patchNodeParameters(existing, overrides);
      existing.name = model.name;
      return {
        flow: clonedFlow,
        action: 'updated_existing',
        targetNodeId: readStr(existing, 'id', 'Id'),
      };
    }
  }

  // 在现有流程末尾追加节点并连接上游最后一个带 Image 输出端口的算子
  let maxX = 120;
  let avgY = 200;
  let lastImageProducer: Record<string, unknown> | null = null;
  let lastImagePortId: string | null = null;

  for (const op of operators) {
    const x = Number(op.x ?? op.X ?? 120);
    const y = Number(op.y ?? op.Y ?? 200);
    if (Number.isFinite(x) && x > maxX) maxX = x;
    if (Number.isFinite(y)) avgY = y;
    const typeName = readStr(op, 'type', 'Type');
    if (typeName.toLowerCase() === 'resultoutput') continue;
    const outPort = findPortId(op, false, 'Image', true);
    if (outPort) {
      lastImageProducer = op;
      lastImagePortId = outPort;
    }
  }

  const newNode = createOperatorNode(model.operatorType, model.name, maxX + 320, avgY, inferMeta, overrides);
  operators.push(newNode);

  const newImgIn = findPortId(newNode, true, 'Image');
  if (lastImageProducer && lastImagePortId && newImgIn) {
    connections.push({
      id: createClientUuid(),
      sourceOperatorId: readStr(lastImageProducer, 'id', 'Id'),
      sourcePortId: lastImagePortId,
      targetOperatorId: newNode.id,
      targetPortId: newImgIn,
    });
  }

  return { flow: clonedFlow, action: 'appended_node', targetNodeId: String(newNode.id) };
}
