declare module '@legacy/core/canvas/flowCanvasAdapter.js' {
  export interface FlowCanvasHostOptions {
    readOnly?: boolean;
    onToast?: (message: string, type?: 'info' | 'success' | 'warning' | 'error') => void;
    onRunNode?: (node: Record<string, unknown>) => void;
    getOperatorMetadata?: (type: string) => Record<string, unknown> | undefined;
    onShowNodeHelp?: (payload: {
      node: Record<string, unknown>;
      metadata: Record<string, unknown>;
      content: string;
    }) => void;
  }

  export interface HostedFlowCanvasAdapter {
    readonly raw: {
      readOnly?: boolean;
      setReadOnly?: (readOnly: boolean) => void;
      nodes: Map<string, Record<string, unknown>>;
      connections: Record<string, unknown>[];
      selectedNode: string | null;
      scale: number;
      offset: { x: number; y: number };
      decisionConfiguration?: Record<string, unknown> | null;
      setGlobalVariableSchema?: (schema: Record<string, unknown> | null) => void;
      refreshThemePalette: (opts?: { invalidate?: boolean }) => boolean;
      getNodesBounds: () => { minX: number; minY: number; maxX: number; maxY: number; width: number; height: number } | null;
      subscribeViewState?: (listener: (state: { scale: number; offset: { x: number; y: number } }) => void) => () => void;
      notifyViewStateChanged?: () => void;
      invalidate?: () => void;
      onNodeDoubleClicked?: ((node: Record<string, unknown>) => void) | null;
      destroy: () => void;
    };
    serialize(): Record<string, unknown>;
    deserialize(flow: Record<string, unknown>): void;
    replaceFlow(flow: Record<string, unknown>): void;
    getSnapshot(): {
      flowRevision: number;
      selectionRevision: number;
      selectedNodeId: string | null;
      flow: Record<string, unknown>;
      selectedNode: Record<string, unknown> | null;
    };
    addNode(type: string, x: number, y: number, config?: Record<string, unknown>): Record<string, unknown>;
    selectNode(nodeId: string | null): boolean;
    patchNodeParameters(
      nodeId: string,
      parameterPatch: Record<string, unknown>,
      options?: { allowCreateParameters?: boolean; parameterDefinitions?: Record<string, unknown>[] }
    ): { updated: boolean; reason: string; missingParameters: string[] };
    resize(): void;
    render(): void;
    getRevision(): number;
    getViewState(): {
      selectedNode: string | null;
      selectedConnection: string | null;
      scale: number;
      offset: { x: number; y: number };
      nodeCount: number;
      connectionCount: number;
    };
    subscribeStructureState(listener: (state: unknown) => void): () => void;
    subscribeSelection(listener: (state: {
      selectedNodeId: string | null;
      selectedConnectionId: string | null;
      selectionRevision: number;
      flowRevision: number;
      reason: string;
    }) => void): () => void;
    dispose(): void;
  }

  export function createHostedFlowCanvasAdapter(
    canvasId: string,
    options?: { eventBus?: unknown; canvasOptions?: FlowCanvasHostOptions }
  ): HostedFlowCanvasAdapter;
}

declare module '@legacy/shared/operatorVisuals.js' {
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

declare module '@legacy/shared/operatorDisplayNames.js' {
  export function getOperatorTypeDisplayName(type: string, fallback?: string): string;
}

declare module '@legacy/shared/operatorSearch.js' {
  export function searchOperators<T extends Record<string, unknown>>(operators: T[], keyword: string): T[];
}

declare module '@legacy/features/flow-editor/previewCoordinator.js' {
  export interface OperatorPreviewCostPolicy {
    level: 'light' | 'high';
    autoPreviewAllowed: boolean;
    reason: string | null;
    timeoutMs: number;
  }

  export function getOperatorPreviewCostPolicy(
    node: Record<string, unknown> | null | undefined,
    metadata?: Record<string, unknown> | null
  ): OperatorPreviewCostPolicy;
}

declare module '@legacy/features/flow-editor/imagePixelProbe.mjs' {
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

declare module '@legacy/core/canvas/flowCanvas.js' {
  export default class FlowCanvas {
    readOnly: boolean;
    scale: number;
    offset: { x: number; y: number };
    nodes: Map<string, Record<string, unknown>>;
    connections: Record<string, unknown>[];
    selectedNode: string | null;
    selectedConnection: Record<string, unknown> | null;
    isConnecting: boolean;
    decisionConfiguration: Record<string, unknown> | null;
    constructor(canvasId: string, options?: Record<string, unknown>);
    setReadOnly(readOnly: boolean): void;
    setGlobalVariableSchema(schema: Record<string, unknown> | null): void;
    deserialize(flow: Record<string, unknown>): void;
    serialize(): { operators: Record<string, unknown>[]; connections: Record<string, unknown>[] };
    getPortPosition(nodeId: string, portIndex: number, isOutput: boolean): { x: number; y: number };
    hideContextMenu(): void;
    requestSelectionDelete(reason?: string): boolean;
    requestNodeDuplicate(nodeId: string, reason?: string): boolean;
    requestNodeDisabledToggle(nodeId: string, reason?: string): boolean;
    destroy(): void;
  }
}

declare module '@legacy/core/messaging/webMessageBridge.js' {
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

declare module '@legacy/features/auth/authStorage.js' {
  export function storeAuthSession(token: string, user?: Record<string, unknown> | null): void;
  export function clearAuthSession(): void;
  export function getStoredToken(): string | null;
}

declare module '@legacy/core/canvas/portTypeCompatibility.mjs' {
  export function arePortTypesCompatible(sourceType: string, targetType: string): boolean;
  export function getPortTypeColor(dataType: string): string;
  export function getPortTypeMismatchMessage(sourceType: string, targetType: string): string;
  export function buildPortTooltipModel(
    port: Record<string, unknown>,
    options?: { direction?: 'input' | 'output' }
  ): { text: string };
}
