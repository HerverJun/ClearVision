declare module '@/engine/shared/operatorVisuals.js' {
  export const DEFAULT_OPERATOR_COLOR: string;
  export const OPERATOR_ICON_PATHS: Readonly<Record<string, string>>;
  export const CATEGORY_ICON_PATHS: Readonly<Record<string, string>>;
  export function getOperatorIconPath(
    type: string,
    category?: string | null,
    iconName?: string | null
  ): string;
  export function getCategoryIconPath(category?: string | null): string;
  export function getOperatorColor(type: string, category?: string | null): string;
  export function buildOperatorNodeConfig(
    type: string,
    data?: Record<string, unknown> | null
  ): Record<string, unknown>;
}

declare module '@/engine/shared/operatorDisplayNames.js' {
  export function getOperatorTypeDisplayName(
    type: string,
    options?: string | { fallback?: string; includeType?: boolean }
  ): string;
}

declare module '@/engine/shared/operatorSearch.js' {
  export function searchOperators<T extends Record<string, unknown>>(operators: T[], keyword: string): T[];
}

declare module '@/engine/features/flow-editor/imagePixelProbe.mjs' {
  export const PIXEL_PROBE_DEFAULT_MESSAGE: string;
  export const PIXEL_PROBE_OUTSIDE_MESSAGE: string;
  export const PIXEL_PROBE_NO_IMAGE_MESSAGE: string;
  export const PIXEL_PROBE_LOADING_MESSAGE: string;
  export const PIXEL_PROBE_UNREADABLE_MESSAGE: string;

  export interface PixelProbeMappedPoint {
    inside: boolean;
    reason?: string;
    x?: number;
    y?: number;
    width?: number;
    height?: number;
    scale?: number;
    scaleX?: number;
    scaleY?: number;
  }

  export interface PixelProbeResult {
    kind: 'pixel' | 'outside' | 'loading' | 'unavailable';
    message: string;
    mapped?: PixelProbeMappedPoint;
    rgba?: Uint8ClampedArray | number[];
  }

  export function mapPointToImagePixel(options: {
    clientX: number;
    clientY: number;
    naturalWidth: number;
    naturalHeight: number;
    elementRect: { left: number; top: number; width: number; height: number } | null;
    clampToImage?: boolean;
  }): PixelProbeMappedPoint;

  export function formatPixelProbeStatus(options: {
    x?: number;
    y?: number;
    width?: number;
    height?: number;
    rgba?: Uint8ClampedArray | number[];
    scale?: number;
  }): string;

  export class ImagePixelProbe {
    constructor(options?: { createCanvas?: (() => HTMLCanvasElement) | null });
    reset(): void;
    mapPoint(
      point: { clientX: number; clientY: number },
      imageElement: HTMLImageElement | null,
      options?: { clampToImage?: boolean }
    ): PixelProbeMappedPoint;
    probePoint(
      point: { clientX: number; clientY: number },
      imageElement: HTMLImageElement | null
    ): PixelProbeResult;
  }
}

declare module '@/engine/core/messaging/webMessageBridge.js' {
  export interface WebMessageBridgeLike {
    mockMode: boolean;
    bindingId?: string;
    sendMessage(type: string, data?: Record<string, unknown> | null, expectResponse?: boolean): Promise<unknown>;
    clearPendingRequests?(error?: Error): void;
    on(type: string, handler: (payload: Record<string, unknown>) => void): () => void;
    off(type: string, handler?: ((payload: Record<string, unknown>) => void) | null): void;
  }

  const webMessageBridge: WebMessageBridgeLike;
  export default webMessageBridge;
}

declare module '@/engine/features/auth/authStorage.js' {
  export function storeAuthSession(token: string, user?: Record<string, unknown> | null): void;
  export function clearAuthSession(): void;
  export function getStoredToken(): string | null;
}

declare module '@/engine/core/canvas/portTypeCompatibility.mjs' {
  export interface IncompatibleFlowEdgeDiagnostic {
    edgeId: string;
    sourceNodeId: string;
    targetNodeId: string;
    sourcePortId: string;
    targetPortId: string;
    sourcePortName: string;
    targetPortName: string;
    sourceType: string;
    targetType: string;
    message: string;
  }
  export function normalizePortType(type: unknown): number;
  export function resolvePortTypeName(type: unknown): string;
  export function canonicalizeOperatorPortType(
    operatorType: string,
    portName: string,
    direction: 'input' | 'output',
    declaredType: unknown
  ): string | number;
  export function resolveCanonicalPortType(
    operatorType: string,
    portName: string,
    direction: 'input' | 'output',
    declaredType: unknown
  ): string;
  export function arePortTypesCompatible(sourceType: string, targetType: string): boolean;
  export function getPortTypeColor(dataType: string): string;
  export function getPortTypeMismatchMessage(sourceType: string, targetType: string): string;
  export function buildPortTooltipModel(
    port: Record<string, unknown>,
    options?: { direction?: 'input' | 'output'; incompatibilityMessage?: string }
  ): { text: string };
  export function findIncompatibleFlowEdges(
    nodes: ReadonlyArray<unknown>,
    edges: ReadonlyArray<unknown>
  ): IncompatibleFlowEdgeDiagnostic[];
}
