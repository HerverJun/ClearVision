declare module '@/engine/features/flow-editor/roiGeometry.mjs' {
  export interface RoiPoint {
    x: number;
    y: number;
  }

  export interface RoiImageBounds {
    width: number;
    height: number;
  }

  export interface RoiViewport {
    scale?: number;
    offset?: { x?: number; y?: number };
  }

  export interface RectParamKeys {
    x: string;
    y: string;
    width: string;
    height: string;
  }

  export interface CircleParamKeys {
    centerX: string;
    centerY: string;
    radius: string;
  }

  export interface AnnulusArcParamKeys {
    centerX: string;
    centerY: string;
    innerRadius: string;
    outerRadius: string;
    startAngle: string;
    endAngle: string;
  }

  export interface CircleSearchV2ParamKeys {
    searchCenterMode: string;
    centerX: string;
    centerY: string;
    minRadius: string;
    nominalRadius: string;
    maxRadius: string;
  }

  export interface PolygonParamKeys {
    points: string;
  }

  export interface PointPairsParamKeys {
    pointPairs: string;
  }

  export interface RectGeometry {
    kind: 'rectangle';
    x: number;
    y: number;
    width: number;
    height: number;
  }

  export interface CircleGeometry {
    kind: 'circle';
    centerX: number;
    centerY: number;
    radius: number;
  }

  export interface AnnulusArcGeometry {
    kind: 'annulus' | 'arc';
    centerX: number;
    centerY: number;
    innerRadius: number;
    outerRadius: number;
    startAngle: number;
    endAngle: number;
    spanDegrees?: number;
  }

  export interface CircleSearchV2Geometry {
    kind: 'circleSearchV2';
    searchCenterMode: string;
    centerX: number;
    centerY: number;
    minRadius: number;
    nominalRadius: number;
    maxRadius: number;
  }

  export interface PolygonGeometry {
    kind: 'polygon';
    points: RoiPoint[];
  }

  export interface PointSequencePoint {
    x: number;
    y: number;
    worldX: number;
    worldY: number;
    enabled?: boolean;
  }

  export interface PointSequenceGeometry {
    kind: 'pointSequence';
    points: PointSequencePoint[];
  }

  export type RoiGeometry =
    | RectGeometry
    | CircleGeometry
    | AnnulusArcGeometry
    | CircleSearchV2Geometry
    | PolygonGeometry
    | PointSequenceGeometry;

  export interface RoiValidationResult {
    valid: boolean;
    errors?: string[];
    reason?: string;
  }

  export const ROI_HANDLE_NAMES: readonly string[];
  export const DEFAULT_RECT_PARAM_KEYS: RectParamKeys;
  export const REGION_RECT_PARAM_KEYS: RectParamKeys;
  export const CIRCLE_PARAM_KEYS: CircleParamKeys;
  export const POLAR_ANNULUS_ARC_PARAM_KEYS: AnnulusArcParamKeys;
  export const CIRCLE_SEARCH_V2_PARAM_KEYS: CircleSearchV2ParamKeys;
  export const POLYGON_PARAM_KEYS: PolygonParamKeys;
  export const POINT_PAIRS_PARAM_KEYS: PointPairsParamKeys;
  export const POLYGON_MIN_POINTS: number;

  export function roundRect(rect: Partial<RectGeometry>): Omit<RectGeometry, 'kind'>;
  export function rectFromParams(
    values: Record<string, unknown>,
    paramKeys?: Partial<RectParamKeys>
  ): Omit<RectGeometry, 'kind'>;
  export function rectToParams(
    rect: Partial<RectGeometry>,
    paramKeys?: Partial<RectParamKeys>
  ): Record<string, number>;
  export function clampRectToBounds(
    rect: Partial<RectGeometry>,
    bounds: RoiImageBounds,
    minSize?: number
  ): Omit<RectGeometry, 'kind'>;
  export function validateRectangleGeometry(
    rect: Partial<RectGeometry>,
    bounds?: RoiImageBounds | null,
    minSize?: number
  ): RoiValidationResult;
  export function normalizeCircleGeometry(
    circle: Partial<CircleGeometry>,
    bounds?: RoiImageBounds | null,
    minRadius?: number
  ): CircleGeometry;
  export function validateCircleGeometry(
    circle: Partial<CircleGeometry>,
    bounds?: RoiImageBounds | null,
    minRadius?: number
  ): RoiValidationResult;
  export function normalizeAnnulusGeometry(
    annulus: Partial<AnnulusArcGeometry>,
    bounds?: RoiImageBounds | null,
    options?: { minRadius?: number }
  ): AnnulusArcGeometry;
  export function validateAnnulusGeometry(
    annulus: Partial<AnnulusArcGeometry>,
    bounds?: RoiImageBounds | null,
    options?: { minRadius?: number }
  ): RoiValidationResult;
  export function normalizeCircleSearchV2Geometry(
    geometry: Partial<CircleSearchV2Geometry>,
    bounds?: RoiImageBounds | null,
    options?: { minRadius?: number }
  ): CircleSearchV2Geometry;
  export function validateCircleSearchV2Geometry(
    geometry: Partial<CircleSearchV2Geometry>,
    bounds?: RoiImageBounds | null,
    options?: { minRadius?: number }
  ): RoiValidationResult;
  export function parsePolygonPoints(value: unknown): PolygonGeometry | null;
  export function polygonToParamsJson(polygon: Partial<PolygonGeometry>): string;
  export function normalizePolygonGeometry(polygon: Partial<PolygonGeometry>): PolygonGeometry;
  export function polygonFromRect(
    rect: Partial<RectGeometry>,
    bounds?: RoiImageBounds | null,
    minSize?: number
  ): PolygonGeometry;
  export function validatePolygonGeometry(
    polygon: Partial<PolygonGeometry>,
    bounds?: RoiImageBounds | null,
    options?: { minPoints?: number; minEdgeLength?: number }
  ): RoiValidationResult;
  export function computeRawAngleSpanDegrees(startAngle: number, endAngle: number): number;
  export function computeClockwiseAngleSpanDegrees(
    startAngle: number,
    endAngle: number,
    options?: { allowFullCircle?: boolean }
  ): number;
  export function parsePointPairs(value: unknown): PointSequenceGeometry | null;
  export function pointPairsToParamsJson(sequence: Partial<PointSequenceGeometry>): string;
  export function normalizePointSequenceGeometry(sequence: Partial<PointSequenceGeometry>): PointSequenceGeometry;
  export function validatePointSequenceGeometry(sequence: Partial<PointSequenceGeometry>, bounds?: RoiImageBounds | null): RoiValidationResult;
  export function getPointSequenceHandlePoints(sequence: Partial<PointSequenceGeometry>): Record<string, PointSequencePoint>;
  export function hitTestPointSequencePoint(point: Partial<RoiPoint>, sequence: Partial<PointSequenceGeometry>, viewport?: RoiViewport, handleSize?: number): string | null;
  export function movePointSequencePoint(sequence: Partial<PointSequenceGeometry>, pointIndex: number, point: Partial<RoiPoint>, bounds?: RoiImageBounds | null): PointSequenceGeometry;
  export function deletePointSequencePoint(sequence: Partial<PointSequenceGeometry>, pointIndex: number): PointSequenceGeometry;
  export function togglePointSequencePointEnabled(sequence: Partial<PointSequenceGeometry>, pointIndex: number): PointSequenceGeometry;
  export function reorderPointSequencePoint(sequence: Partial<PointSequenceGeometry>, pointIndex: number, direction: number): PointSequenceGeometry;
  export function screenToImagePoint(point: Partial<RoiPoint>, viewport?: RoiViewport): RoiPoint;
  export function imageToScreenPoint(point: Partial<RoiPoint>, viewport?: RoiViewport): RoiPoint;
}

declare module '@/engine/features/flow-editor/roiEditorSupport.mjs' {
  export interface RoiEditorSupportOptions {
    circleSearchV2ToolEnabled?: boolean;
    nPointCalibrationWorkbenchEnabled?: boolean;
    featureEnabled?: boolean;
  }

  export type RoiGeometryAdapter =
    | {
        kind: 'rectangle';
        paramKeys: import('@/engine/features/flow-editor/roiGeometry.mjs').RectParamKeys;
        enabledParamName?: string;
      }
    | {
        kind: 'circle';
        paramKeys: import('@/engine/features/flow-editor/roiGeometry.mjs').CircleParamKeys;
      }
    | {
        kind: 'annulusArc';
        paramKeys: import('@/engine/features/flow-editor/roiGeometry.mjs').AnnulusArcParamKeys;
      }
    | {
        kind: 'circleSearchV2';
        paramKeys: import('@/engine/features/flow-editor/roiGeometry.mjs').CircleSearchV2ParamKeys;
      }
    | {
        kind: 'polygon';
        paramKeys: import('@/engine/features/flow-editor/roiGeometry.mjs').PolygonParamKeys;
      }
    | {
        kind: 'pointSequence';
        paramKeys: import('@/engine/features/flow-editor/roiGeometry.mjs').PointPairsParamKeys;
      };

  export interface OperatorRoiConfig {
    supported: boolean;
    editable: boolean;
    shape: string;
    geometryAdapter: RoiGeometryAdapter;
    rectParamKeys: import('@/engine/features/flow-editor/roiGeometry.mjs').RectParamKeys;
    commitValues?: Record<string, unknown>;
    clearValues?: Record<string, unknown>;
    subtitle: string;
    readonlyMessage: string;
    description?: string;
  }

  export const CIRCLE_SEARCH_V2_TOOL_FEATURE_ID: string;
  export const CIRCLE_SEARCH_V2_TOOL_STARTUP_FLAG: string;
  export const NPOINT_CALIBRATION_WORKBENCH_FEATURE_ID: string;
  export const NPOINT_CALIBRATION_WORKBENCH_STARTUP_FLAG: string;
  export const TEMPLATE_MATCHING_ROI_PARAM_KEYS: import('@/engine/features/flow-editor/roiGeometry.mjs').RectParamKeys;

  export function isCircleSearchV2ToolEnabled(options?: RoiEditorSupportOptions): boolean;
  export function isNPointCalibrationWorkbenchEnabled(options?: RoiEditorSupportOptions): boolean;
  export function getOperatorRoiConfig(
    operator: Record<string, unknown> | null | undefined,
    options?: RoiEditorSupportOptions
  ): OperatorRoiConfig;
  export function geometryFromParams(
    values: Record<string, unknown>,
    config: OperatorRoiConfig | null | undefined,
    bounds?: import('@/engine/features/flow-editor/roiGeometry.mjs').RoiImageBounds | null
  ): import('@/engine/features/flow-editor/roiGeometry.mjs').RoiGeometry | null;
  export function geometryToParams(
    geometry: import('@/engine/features/flow-editor/roiGeometry.mjs').RoiGeometry | null | undefined,
    config: OperatorRoiConfig | null | undefined
  ): Record<string, unknown>;
}

declare module '@/engine/core/canvas/imageCanvas.js' {
  export type RoiOverlayChangePhase = 'dragging' | 'commit' | 'cancel';

  export interface ImageCanvasOptions {
    interactionMode?: 'legacy' | 'roi-rect' | string;
    onOverlayChanged?:
      | ((
          geometry: import('@/engine/features/flow-editor/roiGeometry.mjs').RoiGeometry | null,
          phase: RoiOverlayChangePhase
        ) => void)
      | null;
    enableRightButtonPan?: boolean;
    handleSize?: number;
    minimumOverlaySize?: number;
    stageTone?: 'theme' | 'darkroom';
    showLegacyInfoOverlay?: boolean;
    onViewStateChange?: ((state: { scale: number; offset: { x: number; y: number } }) => void) | null;
  }

  export interface ImageCanvasOverlayItem {
    id?: string;
    type: string;
    x: number;
    y: number;
    width: number;
    height: number;
    radius?: number;
    points?: Array<{ x: number; y: number }>;
    color?: string;
    lineWidth?: number;
    fill?: boolean;
    fillColor?: string;
    text?: string;
    fontSize?: number;
    visible?: boolean;
    selectable?: boolean;
    readOnly?: boolean;
    groupId?: string | null;
    layer?: string;
    zOrder?: number;
    [key: string]: unknown;
  }

  export class ImageCanvas {
    canvas: HTMLCanvasElement;
    image: HTMLImageElement | ImageBitmap | null;
    scale: number;
    offset: { x: number; y: number };
    handleSize: number;
    interactionMode: string;
    constructor(canvasId: string, options?: ImageCanvasOptions);
    loadImage(imageSource: string | Blob | ArrayBuffer | Uint8Array): Promise<HTMLImageElement | null>;
    resize(): void;
    resetView(): void;
    fitToScreen(): void;
    fitToWindow(): void;
    actualSize(): void;
    clear(): void;
    destroy(): void;
    addOverlay(type: string, x: number, y: number, width: number, height: number, options?: Record<string, unknown>): Record<string, unknown>;
    setOverlayGroup(groupId: string, overlays?: ImageCanvasOverlayItem[]): Record<string, unknown>[];
    clearOverlayGroup(groupId: string): void;
    removeOverlay(overlayId: string): void;
    clearOverlays(): void;
    getCanvasPoint(e: MouseEvent | PointerEvent | { clientX: number; clientY: number }): import('@/engine/features/flow-editor/roiGeometry.mjs').RoiPoint;
    getImagePointFromEvent(e: MouseEvent | PointerEvent | { clientX: number; clientY: number }): import('@/engine/features/flow-editor/roiGeometry.mjs').RoiPoint;
    setInteractionMode(mode: string): void;
    setOverlayChangedCallback(
      callback:
        | ((
            geometry: import('@/engine/features/flow-editor/roiGeometry.mjs').RoiGeometry | null,
            phase: RoiOverlayChangePhase
          ) => void)
        | null
    ): void;
    setEditableGeometry(
      geometry: import('@/engine/features/flow-editor/roiGeometry.mjs').RoiGeometry,
      options?: Record<string, unknown>
    ): Record<string, unknown>;
    setEditableRectangle(
      rect: Partial<import('@/engine/features/flow-editor/roiGeometry.mjs').RectGeometry>,
      options?: Record<string, unknown>
    ): Record<string, unknown>;
    clearEditableRectangle(): void;
    getPrimaryEditableOverlay(): Record<string, unknown> | null;
    readOverlayGeometry(
      overlay: Record<string, unknown> | null
    ): import('@/engine/features/flow-editor/roiGeometry.mjs').RoiGeometry | null;
    getImageBounds(): import('@/engine/features/flow-editor/roiGeometry.mjs').RoiImageBounds;
    getViewState(): { scale: number; offset: { x: number; y: number } };
    setViewState(state: { scale: number; offset: { x: number; y: number } }): void;
    undoGeometryDraft(): import('@/engine/features/flow-editor/roiGeometry.mjs').RoiGeometry | null;
    redoGeometryDraft(): import('@/engine/features/flow-editor/roiGeometry.mjs').RoiGeometry | null;
    applyRoiDraftHistory(
      nextGeometry: import('@/engine/features/flow-editor/roiGeometry.mjs').RoiGeometry | null
    ): boolean;
    invalidate(): void;
  }

  export default ImageCanvas;
}
