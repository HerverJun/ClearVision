export type NPointCalibrationMode = 'Affine' | 'Perspective';

export type NPointSampleSource =
  | 'ManualClick'
  | 'UpstreamPoint'
  | 'UpstreamCircleCenter'
  | 'Template'
  | 'Imported';

export interface NPointSample {
  sampleId: string;
  order: number;
  pixelX: number | null;
  pixelY: number | null;
  worldX: number | null;
  worldY: number | null;
  source: NPointSampleSource;
  enabled: boolean;
  valid?: boolean;
  validationMessage?: string | null;
  inlier?: boolean | null;
  reprojectionX?: number | null;
  reprojectionY?: number | null;
  error?: number | null;
  note: string;
  createdAtUtc?: string;
}

export interface NPointSolverOptions {
  ransacReprojectionThreshold: number;
  ransacMaxIterations: number;
  ransacConfidence: number;
  maxAcceptedReprojectionError: number;
  minInlierCount: number;
  minInlierRatio: number;
}

export interface NPointDraftArtifactRef {
  artifactId: string;
  kind: string;
  role: string;
  pathHint?: string;
  contentType?: string;
  length?: number;
  sha256?: string;
  createdAtUtc?: string;
  expiresAtUtc?: string;
}

export interface NPointSolveResult {
  success: boolean;
  transformModel: string;
  matrix: number[][];
  meanError: number;
  maxError: number;
  inlierMeanError: number;
  inlierMaxError: number;
  allSampleMeanError: number;
  allSampleMaxError: number;
  inlierCount: number;
  totalSampleCount: number;
  inlierRatio: number;
  accepted: boolean;
  diagnostics: string[];
}

export interface NPointSolveRequestSample {
  sampleId?: string;
  order: number;
  pixelX: number | null;
  pixelY: number | null;
  worldX: number | null;
  worldY: number | null;
  source: NPointSampleSource;
  enabled: boolean;
  note?: string;
  createdAtUtc?: string;
}

export interface NPointSolveRequest {
  sessionId?: string;
  projectId: string;
  targetNodeId: string;
  debugSessionId?: string | null;
  clientRequestSequence?: number;
  flowRevision?: number;
  imageIdentity?: string;
  mode: NPointCalibrationMode;
  unit: string;
  solverOptions: NPointSolverOptions;
  samples: NPointSolveRequestSample[];
}

export interface NPointSolveResponse {
  schemaVersion?: string;
  sessionId: string;
  projectId: string;
  targetNodeId: string;
  imageIdentity?: string;
  mode: string;
  unit: string;
  status: string;
  success: boolean;
  errorMessage?: string | null;
  draftOnly?: boolean;
  notSavedToProjectAssets?: boolean;
  samples: NPointSample[];
  lastSolveResult: NPointSolveResult | null;
  candidateBundle?: Record<string, unknown> | null;
  candidateBundleJson?: string | null;
  artifacts: NPointDraftArtifactRef[];
  diagnostics: string[];
  observation?: Record<string, unknown> | null;
}

export interface NPointSaveAssetRequest {
  expectedPersistenceRevision: number;
  assetId?: string;
  sessionId: string;
  targetNodeId: string;
  imageIdentity?: string;
  solveArtifactId: string;
}

export interface ProjectCalibrationAssetRecord {
  assetId: string;
  kind?: string;
  version?: string;
  producer?: string;
  sourceDraftSessionId?: string;
  targetNodeId?: string | null;
  imageIdentity?: string;
  contentHash?: string;
  projectRevision?: number;
  createdAtUtc?: string;
  updatedAtUtc?: string;
  status?: string;
  payload?: Record<string, unknown>;
}

export interface NPointSaveAssetResponse {
  schemaVersion?: string;
  projectId: string;
  persistenceRevision: number;
  assetsHash?: string;
  asset: ProjectCalibrationAssetRecord;
  assets?: Record<string, unknown> | null;
}

export interface UpstreamPointCandidate {
  pixelX: number;
  pixelY: number;
  source: 'UpstreamPoint' | 'UpstreamCircleCenter';
}

export interface NPointInitialConfig {
  mode: NPointCalibrationMode;
  unit: string;
  solverOptions: NPointSolverOptions;
  samples: NPointSample[];
}
