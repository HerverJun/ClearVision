import { beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import {
  buildFlowWithUnsupervisedModel,
  buildUnsupervisedOperatorParameters,
} from '@/lib/unsupervisedFlowBuilder';
import { useUnsupervisedModelsStore } from '@/stores/unsupervisedModels';
import { useWorkspaceStore } from '@/stores/workspace';
import { apiClient } from '@/lib/apiClient';
import type { OperatorMetadata, ProjectFlowData } from '@/types/studio';
import type { UnsupervisedModelRecord } from '@/types/unsupervised';

function makeOperatorMap(): Map<string, OperatorMetadata> {
  const entries: OperatorMetadata[] = [
    {
      type: 'ImageAcquisition',
      displayName: '图像采集',
      category: '采集',
      inputPorts: [],
      outputPorts: [{ name: 'Image', dataType: 'Image' }],
      parameters: [
        { name: 'SourceType', dataType: 'enum', value: 'File' },
        { name: 'FilePath', dataType: 'file', value: '' },
      ],
    },
    {
      type: 'VariationModel',
      displayName: '统计黄金模板比对',
      category: '缺陷检测',
      inputPorts: [{ name: 'Image', dataType: 'Image', isRequired: true }],
      outputPorts: [
        { name: 'Image', dataType: 'Image' },
        { name: 'IsAnomaly', dataType: 'Boolean' },
      ],
      parameters: [
        { name: 'ModelPath', dataType: 'file', value: '' },
        { name: 'ScoreThreshold', dataType: 'double', value: 0.35 },
      ],
    },
    {
      type: 'AnomalyDetection',
      displayName: '异常检测',
      category: 'AI推理',
      inputPorts: [{ name: 'Image', dataType: 'Image', isRequired: true }],
      outputPorts: [
        { name: 'AnomalyMap', dataType: 'Image' },
        { name: 'IsAnomaly', dataType: 'Boolean' },
      ],
      parameters: [
        { name: 'Mode', dataType: 'enum', value: 'inference' },
        { name: 'FeatureBankPath', dataType: 'file', value: '' },
        { name: 'Threshold', dataType: 'double', value: 0.35 },
      ],
    },
    {
      type: 'ColorAnomaly',
      displayName: '颜色分布异常检测',
      category: '缺陷检测',
      inputPorts: [{ name: 'Image', dataType: 'Image', isRequired: true }],
      outputPorts: [
        { name: 'Image', dataType: 'Image' },
        { name: 'IsAnomaly', dataType: 'Boolean' },
      ],
      parameters: [
        { name: 'ModelPath', dataType: 'file', value: '' },
        { name: 'ScoreThreshold', dataType: 'double', value: 0.35 },
      ],
    },
    {
      type: 'ResultOutput',
      displayName: '结果输出',
      category: '输出',
      inputPorts: [{ name: 'Image', dataType: 'Image' }],
      outputPorts: [],
      parameters: [],
    },
  ];
  return new Map(entries.map((item) => [item.type, item]));
}

function makeModel(overrides: Partial<UnsupervisedModelRecord> = {}): UnsupervisedModelRecord {
  return {
    id: 'unsup_001',
    name: '丝印黄金模板',
    description: '',
    scenario: 'variation_model',
    operatorType: 'VariationModel',
    artifactFileName: 'variation_model.cvvar',
    artifactPath: '/models/unsup_001/variation_model.cvvar',
    artifactSha256: 'abc123',
    artifactSizeBytes: 2048,
    recommendedThreshold: 0.32,
    activeThreshold: 0.4,
    trainingSampleCount: 20,
    parameters: { AbsThreshold: 18, VarThreshold: 3.5, EnablePhaseAlignment: true },
    createdAtUtc: '2026-12-26T00:00:00Z',
    updatedAtUtc: '2026-12-26T00:00:00Z',
    ...overrides,
  };
}

describe('unsupervisedFlowBuilder & store', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    vi.restoreAllMocks();
  });

  it('builds operator parameters across all three unsupervised scenarios', () => {
    const varParams = buildUnsupervisedOperatorParameters(makeModel());
    expect(varParams.ModelPath).toBe('/models/unsup_001/variation_model.cvvar');
    expect(varParams.ScoreThreshold).toBe(0.4);
    expect(varParams.AbsThreshold).toBe(18);

    const patchParams = buildUnsupervisedOperatorParameters(
      makeModel({
        scenario: 'patchcore',
        operatorType: 'AnomalyDetection',
        artifactPath: '/models/pc/feature_bank.json',
        featureExtractorId: 'onnx_feature_map',
        companionModelPath: '/models/resnet18.onnx',
        companionManifestPath: '/models/resnet18.manifest.json',
      })
    );
    expect(patchParams.Mode).toBe('inference');
    expect(patchParams.FeatureBankPath).toBe('/models/pc/feature_bank.json');
    expect(patchParams.FeatureExtractorId).toBe('onnx_feature_map');
    expect(patchParams.EmbeddingModelPath).toBe('/models/resnet18.onnx');
    expect(patchParams.EnableCandidateProfile).toBe(false);
    expect(patchParams.CandidateProfile).toBe('default');
    expect(patchParams.ModelId).toBe('');

    const colorParams = buildUnsupervisedOperatorParameters(
      makeModel({
        scenario: 'color_anomaly',
        operatorType: 'ColorAnomaly',
        artifactPath: '/models/color/color.cvcolor.json',
        parameters: { MinAbnormalAreaRatio: 0.01 },
      })
    );
    expect(colorParams.ModelPath).toBe('/models/color/color.cvcolor.json');
    expect(colorParams.MinAbnormalAreaRatio).toBe(0.01);
  });

  it('creates a 3-node chain with final decision on empty flow and updates existing node in place', () => {
    const opMap = makeOperatorMap();
    const model = makeModel();

    const created = buildFlowWithUnsupervisedModel({ baseFlow: null, model, operatorMap: opMap });
    expect(created.action).toBe('created_chain');
    expect(created.flow.operators).toHaveLength(3);
    expect(created.flow.connections).toHaveLength(2);
    expect(created.flow.decisionConfiguration).toMatchObject({
      missingDecisionPolicy: 'Invalid',
      finalDecisionBinding: {
        sourceOutputName: 'IsAnomaly',
        dataType: 'Boolean',
        rule: 'Boolean',
        trueMeansOk: false,
      },
    });

    const updated = buildFlowWithUnsupervisedModel({
      baseFlow: created.flow,
      model: makeModel({ name: '丝印黄金模板_v2', activeThreshold: 0.55 }),
      operatorMap: opMap,
    });
    expect(updated.action).toBe('updated_existing');
    expect(updated.flow.operators).toHaveLength(3);
    const inferNode = updated.flow.operators.find((op) => op.type === 'VariationModel')!;
    const scoreParam = (inferNode.parameters as Array<{ name: string; value: unknown }>).find(
      (p) => p.name === 'ScoreThreshold'
    );
    expect(scoreParam?.value).toBe(0.55);
  });

  it('appends new unsupervised node and skips non-image trailing nodes like Comparator', () => {
    const opMap = makeOperatorMap();
    const acqFlow: ProjectFlowData = {
      operators: [
        {
          id: 'acq-1',
          type: 'ImageAcquisition',
          name: '图像采集',
          x: 100,
          y: 120,
          outputPorts: [{ id: 'port-img-out', name: 'Image', dataType: 'Image' }],
          parameters: [],
        },
        {
          id: 'cmp-1',
          type: 'Comparator',
          name: '比较器',
          x: 340,
          y: 120,
          outputPorts: [{ id: 'port-bool-out', name: 'Result', dataType: 'Boolean' }],
          parameters: [],
        },
      ],
      connections: [],
    };
    const appended = buildFlowWithUnsupervisedModel({
      baseFlow: acqFlow,
      model: makeModel({ scenario: 'color_anomaly', operatorType: 'ColorAnomaly' }),
      operatorMap: opMap,
    });
    expect(appended.action).toBe('appended_node');
    expect(appended.flow.operators).toHaveLength(3);
    expect(appended.flow.connections).toHaveLength(1);
    expect(appended.flow.connections[0]?.sourceOperatorId).toBe('acq-1');
    expect(appended.flow.connections[0]?.sourcePortId).toBe('port-img-out');
  });

  it('loads, updates, deletes models and applies model to current project with expectedPersistenceRevision', async () => {
    const model = makeModel();
    vi.spyOn(apiClient, 'get').mockResolvedValue({ models: [model] });
    const putSpy = vi.spyOn(apiClient, 'put').mockImplementation(async (path, body) => {
      if (path.startsWith('/unsupervised/models/')) {
        return { ...model, ...(body as Record<string, unknown>) };
      }
      return { persistenceRevision: 8, flow: (body as Record<string, unknown>).flow ?? body };
    });
    vi.spyOn(apiClient, 'delete').mockResolvedValue({ deleted: true });

    const workspace = useWorkspaceStore();
    workspace.operators = Array.from(makeOperatorMap().values());
    workspace.currentProject = {
      id: 'proj-1',
      name: '测试工程',
      persistenceRevision: 7,
      flow: { operators: [], connections: [] },
    };
    workspace.persistenceRevision = 7;

    const store = useUnsupervisedModelsStore();
    await store.loadModels();
    expect(store.models).toHaveLength(1);

    await store.updateModel(model.id, { activeThreshold: 0.48 });
    expect(store.models[0]?.activeThreshold).toBe(0.48);

    const applied = await store.applyModelToCanvas(store.models[0]!);
    expect(applied.projectId).toBe('proj-1');
    expect(putSpy).toHaveBeenCalledWith(
      '/projects/proj-1/flow',
      expect.objectContaining({ expectedPersistenceRevision: 7 }),
      expect.anything()
    );

    await store.deleteModel(model.id);
    expect(store.models).toHaveLength(0);
  });

  it('resumes in-flight job polling on return and unlocks training state once completed', async () => {
    const model = makeModel({ id: 'unsup_resumed' });
    vi.spyOn(apiClient, 'get').mockImplementation(async (path) => {
      if (path === '/unsupervised/jobs/job_123') {
        return {
          jobId: 'job_123',
          scenario: 'variation_model',
          name: model.name,
          status: 'completed',
          progressPercent: 100,
          stageMessage: 'done',
          model,
          createdAtUtc: '2026-12-26T00:00:00Z',
          updatedAtUtc: '2026-12-26T00:00:05Z',
        };
      }
      return { models: [model] };
    });

    const store = useUnsupervisedModelsStore();
    store.activeJob = {
      jobId: 'job_123',
      scenario: 'variation_model',
      name: model.name,
      status: 'running',
      progressPercent: 40,
      stageMessage: 'running',
      createdAtUtc: '2026-12-26T00:00:00Z',
      updatedAtUtc: '2026-12-26T00:00:02Z',
    };
    expect(store.isTraining).toBe(true);

    const onDone = vi.fn();
    await store.resumeActiveJobPolling(onDone);
    expect(store.isTraining).toBe(false);
    expect(store.selectedModelId).toBe('unsup_resumed');
    expect(onDone).toHaveBeenCalledTimes(1);
  });
});
