import type { StationUiProfileDto } from '@/lib/stationUiProfile';

export interface PasswordPolicy {
  minimumLength: number | null;
}

export interface AuthUser {
  id?: string;
  userId?: string;
  username: string;
  displayName?: string;
  role?: string;
  capabilities?: string[];
  passwordPolicy?: PasswordPolicy;
}

export interface AuthSession {
  token: string;
  user: AuthUser;
}

export interface ProjectSummary {
  id: string;
  name: string;
  description?: string;
  version?: string;
  createdAt?: string;
  modifiedAt?: string;
  persistenceRevision?: number;
  operatorCount?: number;
}

export interface OperatorParameterOption {
  label: string;
  value: string;
}

export interface OperatorParameter {
  name: string;
  displayName?: string;
  description?: string;
  dataType?: string;
  value?: unknown;
  defaultValue?: unknown;
  minValue?: number | null;
  maxValue?: number | null;
  isRequired?: boolean;
  options?: OperatorParameterOption[];
  [key: string]: unknown;
}

export interface OperatorMetadata {
  type: string;
  displayName: string;
  category: string;
  description?: string;
  iconName?: string;
  iconPath?: string;
  color?: string;
  inputPorts?: Record<string, unknown>[];
  outputPorts?: Record<string, unknown>[];
  parameters?: OperatorParameter[];
  [key: string]: unknown;
}

export interface FlowOperatorNode {
  id: string;
  type: string;
  title?: string;
  name?: string;
  color?: string;
  iconPath?: string;
  x?: number;
  y?: number;
  width?: number;
  height?: number;
  disabled?: boolean;
  isEnabled?: boolean;
  inputs?: Record<string, unknown>[];
  outputs?: Record<string, unknown>[];
  parameters?: OperatorParameter[];
  [key: string]: unknown;
}

export interface ProjectFlowData {
  id?: string;
  name?: string;
  operators: Record<string, unknown>[];
  connections: Record<string, unknown>[];
  decisionConfiguration?: Record<string, unknown> | null;
  [key: string]: unknown;
}

export interface ProjectAssetsSummary {
  schemaVersion?: number;
  calibrationAssets?: Record<string, unknown>[];
  spatialAssets?: Record<string, unknown>[];
  [key: string]: unknown;
}

export interface ProjectDetail extends ProjectSummary {
  flow?: ProjectFlowData;
  globalVariables?: Record<string, unknown>;
  globalSettings?: Record<string, string>;
  assets?: ProjectAssetsSummary;
  stationUiProfile?: StationUiProfileDto | null;
}

export interface ProjectExportEnvelope {
  version: string;
  exportTime: string;
  project: {
    id?: string;
    name: string;
    description?: string;
    createdAt?: string;
    updatedAt?: string;
    flow: ProjectFlowData;
    globalVariables?: Record<string, unknown>;
    assets?: ProjectAssetsSummary;
    stationUiProfile?: StationUiProfileDto | null;
  };
}

export interface DemoGuideStep {
  step: number;
  title: string;
  description: string;
  expectedResult: string;
}

export interface DemoGuideDto {
  title: string;
  description: string;
  steps: DemoGuideStep[];
  tips: string[];
}

export interface NodePreviewResult {
  success: boolean;
  projectId: string;
  targetNodeId: string;
  debugSessionId?: string;
  inputImageBase64?: string | null;
  outputImageBase64?: string | null;
  outputData?: Record<string, unknown> | null;
  executionTimeMs?: number;
  errorMessage?: string | null;
  failedOperatorName?: string | null;
  failedOperatorType?: string | null;
  executedOperators?: Array<{
    operatorId: string;
    operatorName: string;
    executionOrder: number;
    executionTimeMs: number;
    isSuccess: boolean;
  }>;
}
