import { normalizeStationUiProfile, type StationUiProfileDto } from '@/lib/stationUiProfile';
import type {
  ProjectAssetsSummary,
  ProjectDetail,
  ProjectExportEnvelope,
  ProjectFlowData,
} from '@/types/studio';

export const MAX_PROJECT_IMPORT_BYTES = 20 * 1024 * 1024;

export interface ParsedProjectImport {
  sourceFormat: 'envelope' | 'raw';
  sourceName: string;
  suggestedName: string;
  description: string;
  flow: ProjectFlowData;
  globalVariables?: Record<string, unknown>;
  assets?: ProjectAssetsSummary;
  stationUiProfile?: StationUiProfileDto;
  operatorCount: number;
  connectionCount: number;
  hasDecisionConfiguration: boolean;
  globalVariableCount: number;
  hasAssets: boolean;
  calibrationAssetCount: number;
  spatialAssetCount: number;
  hasStationUiProfile: boolean;
  hasGlobalSettings: boolean;
}

export interface CreateProjectImportPayload {
  name: string;
  description: string;
  flow: ProjectFlowData;
  globalVariables?: Record<string, unknown>;
  assets?: ProjectAssetsSummary;
  stationUiProfile?: StationUiProfileDto;
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return Boolean(value) && typeof value === 'object' && !Array.isArray(value);
}

function cloneJsonValue<T>(value: T): T {
  return JSON.parse(JSON.stringify(value)) as T;
}

export function createProjectExportFilename(
  projectName: string | null | undefined,
  date: Date = new Date(),
  extension = '.cvproj.json'
): string {
  const normalizedName = String(projectName ?? 'project')
    .trim()
    .replace(/[\\/:*?"<>|]/g, '_');
  const safeName = normalizedName || 'project';
  const year = date.getFullYear();
  const month = String(date.getMonth() + 1).padStart(2, '0');
  const day = String(date.getDate()).padStart(2, '0');
  return `${safeName}_${year}-${month}-${day}${extension}`;
}

export function normalizeFlowForTransfer(
  flow: ProjectFlowData | Record<string, unknown> | null | undefined,
  options: { stripFlowId?: boolean } = {}
): ProjectFlowData {
  const source = (flow ?? {}) as Record<string, unknown>;
  const rawOperators = Array.isArray(source.operators)
    ? source.operators
    : Array.isArray(source.Operators)
      ? source.Operators
      : [];
  const rawConnections = Array.isArray(source.connections)
    ? source.connections
    : Array.isArray(source.Connections)
      ? source.Connections
      : [];
  const rawName = source.name ?? source.Name;
  const rawId = source.id ?? source.Id;
  const rawDecision =
    source.decisionConfiguration !== undefined
      ? source.decisionConfiguration
      : source.DecisionConfiguration !== undefined
        ? source.DecisionConfiguration
        : null;

  const normalized: ProjectFlowData = {
    ...(typeof rawName === 'string' && rawName.trim() ? { name: rawName.trim() } : {}),
    ...(!options.stripFlowId && typeof rawId === 'string' && rawId.trim() ? { id: rawId.trim() } : {}),
    operators: cloneJsonValue(rawOperators as Record<string, unknown>[]),
    connections: cloneJsonValue(rawConnections as Record<string, unknown>[]),
    decisionConfiguration: rawDecision ? cloneJsonValue(rawDecision as Record<string, unknown>) : null,
  };

  return normalized;
}

function countAssets(assets: unknown): { calibration: number; spatial: number } {
  if (!isPlainObject(assets)) {
    return { calibration: 0, spatial: 0 };
  }
  const cal = Array.isArray(assets.calibrationAssets)
    ? assets.calibrationAssets.length
    : Array.isArray(assets.CalibrationAssets)
      ? assets.CalibrationAssets.length
      : 0;
  const spa = Array.isArray(assets.spatialAssets)
    ? assets.spatialAssets.length
    : Array.isArray(assets.SpatialAssets)
      ? assets.SpatialAssets.length
      : 0;
  return { calibration: cal, spatial: spa };
}

function countGlobalVariables(schema: unknown): number {
  if (!isPlainObject(schema)) return 0;
  const vars = Array.isArray(schema.variables)
    ? schema.variables
    : Array.isArray(schema.Variables)
      ? schema.Variables
      : [];
  return vars.length;
}

export function buildProjectExportEnvelope(
  project: ProjectDetail,
  flowOverride?: ProjectFlowData | null,
  now: Date = new Date()
): ProjectExportEnvelope {
  const effectiveFlow = normalizeFlowForTransfer(flowOverride ?? project.flow ?? { operators: [], connections: [] });
  const assetCounts = countAssets(project.assets);
  const hasAssets = assetCounts.calibration > 0 || assetCounts.spatial > 0;
  const hasGlobalVariables = isPlainObject(project.globalVariables);
  const normalizedStationUi = normalizeStationUiProfile(project.stationUiProfile);

  return {
    version: '1.0',
    exportTime: now.toISOString(),
    project: {
      id: project.id,
      name: project.name,
      description: project.description ?? '',
      createdAt: project.createdAt,
      updatedAt: now.toISOString(),
      flow: effectiveFlow,
      ...(hasGlobalVariables
        ? { globalVariables: cloneJsonValue(project.globalVariables as Record<string, unknown>) }
        : {}),
      ...(hasAssets
        ? { assets: cloneJsonValue(project.assets as ProjectAssetsSummary) }
        : {}),
      ...(normalizedStationUi ? { stationUiProfile: cloneJsonValue(normalizedStationUi) } : {}),
    },
  };
}

export function triggerJsonFileDownload(content: string, filename: string): void {
  const blob = new Blob([content], { type: 'application/json' });
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = filename;
  document.body.appendChild(link);
  link.click();
  document.body.removeChild(link);
  URL.revokeObjectURL(url);
}

export function suggestUniqueImportName(
  sourceName: string | null | undefined,
  existingNames: readonly string[] = []
): string {
  const base = String(sourceName ?? '').trim() || '未命名工程';
  const existingSet = new Set(existingNames.map((n) => n.trim()).filter(Boolean));

  const firstCandidate = `${base} (导入)`;
  if (!existingSet.has(firstCandidate)) {
    return firstCandidate.slice(0, 200);
  }

  for (let i = 2; i < 1000; i += 1) {
    const candidate = `${base} (导入 ${i})`;
    if (!existingSet.has(candidate)) {
      return candidate.slice(0, 200);
    }
  }

  return `${base.slice(0, 180)}_${Date.now()}`;
}

export function parseAndValidateProjectImportJson(
  rawText: string,
  existingNames: readonly string[] = []
): ParsedProjectImport {
  if (typeof rawText !== 'string' || !rawText.trim()) {
    throw new Error('所选工程文件为空，无法导入');
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(rawText);
  } catch {
    throw new Error('JSON 格式无效，请检查文件内容');
  }

  if (!isPlainObject(parsed)) {
    throw new Error('无效的工程文件格式：根节点必须为 JSON 对象');
  }

  let sourceProject: Record<string, unknown> | null = null;
  let sourceFormat: 'envelope' | 'raw' = 'envelope';

  const wrappedProject = parsed.project ?? parsed.Project;
  if (isPlainObject(wrappedProject)) {
    sourceProject = wrappedProject;
    sourceFormat = 'envelope';
  } else if (isPlainObject(parsed.flow) || isPlainObject(parsed.Flow)) {
    sourceProject = parsed;
    sourceFormat = 'raw';
  } else {
    throw new Error('无效的工程文件格式：缺少 project 或 flow 流程结构');
  }

  const rawFlow = sourceProject.flow ?? sourceProject.Flow;
  if (!isPlainObject(rawFlow)) {
    throw new Error('无效的工程文件格式：缺少有效的 flow 流程对象');
  }

  const rawOperators = rawFlow.operators ?? rawFlow.Operators;
  const rawConnections = rawFlow.connections ?? rawFlow.Connections;
  if (!Array.isArray(rawOperators)) {
    throw new Error('无效的工程文件格式：flow.operators 必须为数组');
  }
  if (!Array.isArray(rawConnections)) {
    throw new Error('无效的工程文件格式：flow.connections 必须为数组');
  }

  for (let idx = 0; idx < rawOperators.length; idx += 1) {
    const op = rawOperators[idx];
    if (!isPlainObject(op)) {
      throw new Error(`无效的工程文件格式：第 ${idx + 1} 个算子节点格式不正确`);
    }
    const opType = op.type ?? op.Type;
    const opId = op.id ?? op.Id;
    const validType =
      (typeof opType === 'string' && opType.trim().length > 0) ||
      (typeof opType === 'number' && Number.isFinite(opType));
    const validId = typeof opId === 'string' && opId.trim().length > 0;
    if (!validType || !validId) {
      throw new Error(`无效的工程文件格式：第 ${idx + 1} 个算子节点缺少有效的 id 或 type`);
    }
  }

  for (let idx = 0; idx < rawConnections.length; idx += 1) {
    if (!isPlainObject(rawConnections[idx])) {
      throw new Error(`无效的工程文件格式：第 ${idx + 1} 条连线格式不正确`);
    }
  }

  const normalizedFlow = normalizeFlowForTransfer(rawFlow, { stripFlowId: true });
  const rawName = sourceProject.name ?? sourceProject.Name;
  const sourceName = typeof rawName === 'string' && rawName.trim() ? rawName.trim() : '未命名工程';
  const rawDesc = sourceProject.description ?? sourceProject.Description;
  const description = typeof rawDesc === 'string' ? rawDesc : '';

  const rawGlobalVariables = sourceProject.globalVariables ?? sourceProject.GlobalVariables;
  const globalVariables = isPlainObject(rawGlobalVariables)
    ? cloneJsonValue(rawGlobalVariables)
    : undefined;

  const rawAssets = sourceProject.assets ?? sourceProject.Assets;
  const assetCounts = countAssets(rawAssets);
  const hasAssets = assetCounts.calibration > 0 || assetCounts.spatial > 0;
  const assets = hasAssets && isPlainObject(rawAssets) ? cloneJsonValue(rawAssets as ProjectAssetsSummary) : undefined;
  const rawStationUi = sourceProject.stationUiProfile ?? sourceProject.StationUiProfile;
  const stationUiProfile = isPlainObject(rawStationUi)
    ? normalizeStationUiProfile(rawStationUi as unknown as StationUiProfileDto)
    : undefined;
  const rawSettings = sourceProject.globalSettings ?? sourceProject.GlobalSettings;
  const hasGlobalSettings = isPlainObject(rawSettings) && Object.keys(rawSettings).length > 0;

  return {
    sourceFormat,
    sourceName,
    suggestedName: suggestUniqueImportName(sourceName, existingNames),
    description,
    flow: normalizedFlow,
    globalVariables,
    ...(assets ? { assets } : {}),
    ...(stationUiProfile ? { stationUiProfile } : {}),
    operatorCount: normalizedFlow.operators.length,
    connectionCount: normalizedFlow.connections.length,
    hasDecisionConfiguration: Boolean(normalizedFlow.decisionConfiguration),
    globalVariableCount: countGlobalVariables(globalVariables),
    hasAssets,
    calibrationAssetCount: assetCounts.calibration,
    spatialAssetCount: assetCounts.spatial,
    hasStationUiProfile: Boolean(stationUiProfile),
    hasGlobalSettings,
  };
}

export function buildCreateProjectImportPayload(
  parsed: ParsedProjectImport,
  overrides: { name: string; description?: string }
): CreateProjectImportPayload {
  const flowWithoutId = normalizeFlowForTransfer(parsed.flow, { stripFlowId: true });
  return {
    name: overrides.name.trim(),
    description: (overrides.description ?? parsed.description ?? '').trim(),
    flow: flowWithoutId,
    ...(parsed.globalVariables ? { globalVariables: cloneJsonValue(parsed.globalVariables) } : {}),
    ...(parsed.assets ? { assets: cloneJsonValue(parsed.assets) } : {}),
    ...(parsed.stationUiProfile ? { stationUiProfile: cloneJsonValue(parsed.stationUiProfile) } : {}),
  };
}
