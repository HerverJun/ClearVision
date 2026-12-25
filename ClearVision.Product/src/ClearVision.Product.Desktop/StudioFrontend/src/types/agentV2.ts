import type { ProjectFlowData } from '@/types/studio';

export interface AgentV2ModelItem {
  id: string;
  name: string;
  model: string;
  protocol: string;
  wireApi: string;
  isActive: boolean;
  supportedByV2: boolean;
}

export interface AgentV2SessionInfo {
  sessionId: string;
  projectId: string | null;
  hasFlow: boolean;
  operatorCount: number;
}

export interface AgentV2Attachment {
  imageId: string;
  fileName: string;
  filePath: string;
  width: number;
  height: number;
  role: string;
  imageUrl: string;
  previewUrl?: string;
}

export interface DeleteAgentV2AttachmentResponse {
  removed: boolean;
  defaultSampleImageId: string | null;
  availableSampleImageIds: string[];
}

export interface BindAgentV2SampleImageResponse {
  bound: boolean;
  filePath: string | null;
  source: string;
  imageId?: string | null;
  fileName?: string | null;
  error?: string | null;
}

export type AgentV2CompletionStatus = 'completed' | 'max_iterations_reached' | 'incomplete_unverified';

export interface AgentV2EffectiveParameterItem {
  nodeAlias: string;
  nodeName: string;
  operatorType: string;
  parameterName: string;
  value: string | null;
  defaultValue: string | null;
}

export type AgentV2ImageRole = 'Input' | 'ActualOutput' | 'RenderedOverlay' | (string & {});

export interface AgentV2ImageArtifact {
  imageId: string;
  runIndex: number;
  nodeAlias: string;
  nodeName: string;
  operatorType: string;
  role: AgentV2ImageRole;
  sourceKey: string;
  width: number;
  height: number;
  note: string;
  imageUrl: string;
}

export interface AgentV2TurnImage extends AgentV2ImageArtifact {
  sentToModel: boolean;
  objectUrl: string;
  loading: boolean;
  loadError: boolean;
}

export interface AgentV2NodeRunSummary {
  nodeAlias: string;
  nodeName: string;
  operatorType: string;
  isSuccess: boolean;
  executionTimeMs: number;
  errorMessage: string | null;
  outputs: Record<string, unknown>;
}

export type AgentV2CommunicationSimMode = 'DryRun' | 'VirtualLive' | 'SkippedBranch' | 'Blocked';

export interface AgentV2CommunicationSimulationRecord {
  nodeAlias: string;
  nodeName: string;
  operatorType: string;
  mode: AgentV2CommunicationSimMode;
  direction: 'Read' | 'Write' | 'ReadWrite' | 'Trigger' | string;
  profileId: string;
  protocol: string;
  target: string;
  operation: string;
  isSuccess: boolean;
  resolvedValue?: string | null;
  encodedPreview?: string | null;
  responsePreview?: string | null;
  errorMessage?: string | null;
  note?: string | null;
}

export interface AgentV2SandboxRun {
  runIndex: number;
  isSuccess: boolean;
  executionTimeMs: number;
  errorMessage: string | null;
  skippedSideEffectNodes: string[];
  nodeSampleImageIds?: Record<string, string>;
  nodes: AgentV2NodeRunSummary[];
  images: AgentV2ImageArtifact[];
  communicationSimulations?: AgentV2CommunicationSimulationRecord[];
}

export type AgentV2SandboxRunRecord = AgentV2SandboxRun;

export interface AgentV2ParameterChange {
  stepIndex: number;
  nodeAlias: string;
  nodeId?: string;
  nodeName: string;
  parameterName: string;
  oldValue: string | null;
  newValue: string | null;
  timestampUtc?: string;
  draftRevision?: number;
}

export interface AgentV2DonePayload {
  sessionId: string;
  projectId: string | null;
  model: string;
  commitId: string | null;
  flow: ProjectFlowData | null;
  nodeSampleBindings?: Record<string, string> | null;
  draftRevision?: number;
  parameterChanges: AgentV2ParameterChange[];
  effectiveParameters?: AgentV2EffectiveParameterItem[];
  lintWarnings?: string[];
  runCount: number;
  assistantText: string;
  completionStatus?: AgentV2CompletionStatus;
  completionNotice?: string | null;
  turnSequence?: number;
  toolIterationsUsed?: number;
  maxToolIterations?: number;
}

export type AgentV2SseEventKind =
  | 'canvas_synced'
  | 'user_image_attached'
  | 'reasoning_delta'
  | 'tool_call'
  | 'flow_draft_updated'
  | 'parameter_changed'
  | 'sandbox_run_completed'
  | 'vision_image_sent'
  | 'text_delta'
  | 'done'
  | 'cancelled'
  | 'error';

export type AgentV2SseEvent =
  | { kind: 'canvas_synced'; message: string; data?: unknown }
  | { kind: 'user_image_attached'; message: string; data?: unknown }
  | { kind: 'reasoning_delta'; message: string; data?: unknown }
  | { kind: 'tool_call'; message: string; data?: unknown }
  | { kind: 'flow_draft_updated'; message: string; data?: unknown }
  | { kind: 'parameter_changed'; message: string; change?: AgentV2ParameterChange; data?: unknown }
  | { kind: 'sandbox_run_completed'; message: string; run?: AgentV2SandboxRun; data?: unknown }
  | { kind: 'vision_image_sent'; message: string; image?: AgentV2ImageArtifact; data?: unknown }
  | { kind: 'text_delta'; message: string; data?: unknown }
  | { kind: 'done'; message: string; data?: AgentV2DonePayload }
  | { kind: 'cancelled'; message: string; data?: unknown }
  | { kind: 'error'; message: string; data?: unknown };

export interface AgentV2StepItem {
  kind: AgentV2SseEventKind | string;
  message: string;
  ts: string;
}

export type AgentV2TimelineStatus = 'running' | 'done' | 'error';

export type AgentV2TimelineItem =
  | {
      id: string;
      kind: 'reasoning';
      text: string;
      ts: string;
    }
  | {
      id: string;
      kind: 'text';
      text: string;
      ts: string;
    }
  | {
      id: string;
      kind: 'tool';
      toolName: string;
      title: string;
      detail: string;
      status: AgentV2TimelineStatus;
      draftRevision?: number;
      operatorCount?: number;
      connectionCount?: number;
      ts: string;
    }
  | {
      id: string;
      kind: 'param_patch';
      title: string;
      detail: string;
      changes: AgentV2ParameterChange[];
      status: AgentV2TimelineStatus;
      ts: string;
    }
  | {
      id: string;
      kind: 'sandbox_run';
      title: string;
      detail: string;
      runIndex?: number;
      run?: AgentV2SandboxRun;
      communicationSimulations?: AgentV2CommunicationSimulationRecord[];
      imageIds: string[];
      status: AgentV2TimelineStatus;
      ts: string;
    }
  | {
      id: string;
      kind: 'inspect_image';
      title: string;
      detail: string;
      imageIds: string[];
      status: AgentV2TimelineStatus;
      ts: string;
    }
  | {
      id: string;
      kind: 'notice';
      tone: 'info' | 'warn' | 'error';
      title: string;
      detail: string;
      ts: string;
    };

export type AgentV2TurnStatus = 'streaming' | 'done' | 'cancelled' | 'error';

export interface AgentV2Turn {
  id: string;
  role: 'user' | 'assistant';
  status: AgentV2TurnStatus;
  text: string;
  promptText?: string;
  imageId?: string | null;
  imageIds?: string[];
  modelId?: string;
  attachment?: AgentV2Attachment | null;
  attachments?: AgentV2Attachment[];
  nodeSampleBindings?: Record<string, string>;
  steps: AgentV2StepItem[];
  timeline?: AgentV2TimelineItem[];
  parameterChanges: AgentV2ParameterChange[];
  runs: AgentV2SandboxRun[];
  images: AgentV2TurnImage[];
  errorMessage: string;
  retryable: boolean;
  modelName: string;
  commitId: string | null;
  flow: ProjectFlowData | null;
  appliedProjectId: string | null;
  draftRevision?: number;
  effectiveParameters?: AgentV2EffectiveParameterItem[];
  lintWarnings?: string[];
  completionStatus?: AgentV2CompletionStatus;
  completionNotice?: string | null;
  toolIterationsUsed?: number;
  maxToolIterations?: number;
  sourceProjectId?: string | null;
}

export interface AppliedAiTurnRecord {
  turnId: string;
  projectId: string;
  previousFlow: ProjectFlowData;
  appliedRevision: number | null;
  boundSamplePath?: string | null;
}

export interface CreateAgentV2SessionPayload {
  projectId?: string | null;
  currentFlow?: ProjectFlowData | null;
  canvasFlowHash?: string | null;
  sampleImagePath?: string | null;
}

export interface AgentV2ChatRequestPayload {
  message: string;
  imageId?: string | null;
  imageIds?: string[];
  projectId?: string | null;
  currentFlow?: ProjectFlowData | null;
  canvasFlowHash?: string | null;
  modelId: string;
  clientTurnId?: string;
}

export interface AgentV2LightboxImage {
  src: string;
  title: string;
  meta: string;
}
