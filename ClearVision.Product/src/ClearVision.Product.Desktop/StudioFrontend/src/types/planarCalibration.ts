export const PLANAR_SOLVE_COMMAND = 'planar2d:solve';
export const PLANAR_SOLVE_RESULT_EVENT = 'planar2d:solve:result';
export const PLANAR_SAVE_COMMAND = 'planar2d:save';
export const PLANAR_SAVE_RESULT_EVENT = 'planar2d:save:result';

export const DEFAULT_PLANAR_ASSET_ID = 'planar-scale-offset';
export const MIN_PLANAR_CALIBRATION_POINTS = 3;

export const PLANAR_ACCEPTANCE_THRESHOLDS = {
  minPoints: MIN_PLANAR_CALIBRATION_POINTS,
  maxRmseMm: 0.15,
  maxAxisMeanErrorMm: 0.1,
} as const;

export interface PlanarCalibrationPoint {
  pixelX: number;
  pixelY: number;
  physicalX: number;
  physicalY: number;
}

export interface PlanarPreviewArtifactRef {
  artifactId: string;
  kind: string;
  role: string;
  pathHint: string;
  contentType: string;
  length: number;
  sha256: string;
  createdAtUtc: string;
  expiresAtUtc: string;
  width?: number | null;
  height?: number | null;
  channels?: number | null;
}

export interface ProjectCalibrationAsset {
  assetId: string;
  kind: string;
  version: string;
  producer: string;
  sourceDraftSessionId: string;
  targetNodeId?: string | null;
  imageIdentity: string;
  contentHash: string;
  projectRevision: number;
  createdAtUtc: string;
  updatedAtUtc: string;
  status: string;
  payload: Record<string, unknown>;
}

export interface PlanarSolveRequest {
  points: PlanarCalibrationPoint[];
  projectId: string;
  sessionId: string;
  assetId: string;
  cameraBindingId: string;
}

export interface PlanarSolveResult {
  success: boolean;
  accepted: boolean;
  message: string;
  code?: string;
  originX: number;
  originY: number;
  scaleX: number;
  scaleY: number;
  meanErrorX: number;
  meanErrorY: number;
  rmse: number;
  pointCount: number;
  solveArtifact: PlanarPreviewArtifactRef | null;
  canFormalSave: boolean;
}

export interface PlanarSaveRequest {
  solveArtifactId: string;
  projectId: string;
  expectedPersistenceRevision: number;
  assetId: string;
  sessionId: string;
  cameraBindingId: string;
}

export interface PlanarSaveResult {
  success: boolean;
  message: string;
  code?: string;
  projectId?: string;
  persistenceRevision?: number;
  asset?: ProjectCalibrationAsset | null;
}

export interface PlanarSavedEventPayload {
  projectId: string;
  persistenceRevision: number;
  asset: ProjectCalibrationAsset | null;
}

export interface PlanarAcceptanceCheck {
  pointCountOk: boolean;
  rmseOk: boolean;
  meanErrorXOk: boolean;
  meanErrorYOk: boolean;
  reasons: string[];
}
