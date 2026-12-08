declare module '@/engine/features/flow-editor/wireSequenceAssist.js' {
  export interface WireSequenceParameterPatch {
    operatorId: string;
    parameters: Record<string, unknown>;
  }

  export interface WireSequenceSuggestionItem {
    parameterName?: string;
    currentValue?: unknown;
    suggestedValue?: unknown;
    reason?: string;
    expectedImprovement?: string;
    [key: string]: unknown;
  }

  export interface WireSequenceMissingResource {
    resourceType?: string;
    resourceKey?: string;
    ResourceKey?: string;
    description?: string;
    Description?: string;
    diagnosticCode?: string;
    [key: string]: unknown;
  }

  export interface WireSequenceFollowupHintOptions {
    scenarioKey?: string;
    diagnosticCodes?: string[];
    suggestions?: WireSequenceSuggestionItem[];
    finalParameters?: Record<string, unknown>;
    missingResources?: WireSequenceMissingResource[];
  }

  export function createWireSequenceParameterPatch(
    flowData: Record<string, unknown> | null | undefined,
    targetNodeId: string | null | undefined,
    finalParameters?: Record<string, unknown> | null
  ): WireSequenceParameterPatch | null;

  export function buildWireSequenceFollowupHint(
    options?: WireSequenceFollowupHintOptions
  ): string;
}
