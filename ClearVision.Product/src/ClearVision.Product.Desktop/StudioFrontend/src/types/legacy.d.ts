declare module '@legacy/core/canvas/flowCanvasAdapter.js' {
  export interface FlowCanvasHostOptions {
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
      nodes: Map<string, Record<string, unknown>>;
      connections: Record<string, unknown>[];
      selectedNode: string | null;
      scale: number;
      offset: { x: number; y: number };
      refreshThemePalette: (opts?: { invalidate?: boolean }) => boolean;
      getNodesBounds: () => { minX: number; minY: number; maxX: number; maxY: number; width: number; height: number } | null;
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
  export function buildOperatorNodeConfig(operator: Record<string, unknown>): Record<string, unknown>;
}

declare module '@legacy/shared/operatorDisplayNames.js' {
  export function getOperatorTypeDisplayName(type: string, fallback?: string): string;
}

declare module '@legacy/shared/operatorSearch.js' {
  export function searchOperators<T extends Record<string, unknown>>(operators: T[], keyword: string): T[];
}
