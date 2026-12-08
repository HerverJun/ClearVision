declare module '@/engine/features/inspection/inspectionSseClient.mjs' {
  export interface ParsedSseFrame<TPayload = unknown> {
    eventName: string;
    eventId: string | null;
    payload: TPayload;
  }
  export function buildSseHeaders(token?: string | null, lastEventId?: string | number | null): Record<string, string>;
  export function buildSseUrl(url: string, lastEventId?: string | number | null): string;
  export function parseSseFrame<TPayload = unknown>(frame: string): ParsedSseFrame<TPayload> | null;
}

declare module '@/engine/features/inspection/canonicalOutcome.mjs' {
  export type CanonicalOutcomeCategory =
    | 'ok' | 'ng' | 'undetermined' | 'notApplicable' | 'invalid'
    | 'failed' | 'cancelled' | 'timedOut' | 'skipped';
  export type CanonicalOutcomeTone = 'ok' | 'ng' | 'warning' | 'muted' | 'invalid' | 'error';

  export interface CanonicalOutcomeDefinition {
    readonly key: CanonicalOutcomeCategory;
    readonly label: string;
    readonly tone: CanonicalOutcomeTone;
  }

  export interface NormalizedCanonicalOutcome extends CanonicalOutcomeDefinition {
    executionOutcome: string;
    decisionOutcome: string;
    isLegacyProjection: boolean;
    category: CanonicalOutcomeCategory;
  }

  export interface CanonicalStatistics {
    total: number;
    executionSucceeded: number;
    validDecisions: number;
    ok: number;
    ng: number;
    undetermined: number;
    notApplicable: number;
    invalid: number;
    failed: number;
    cancelled: number;
    timedOut: number;
    skipped: number;
    executionFailures: number;
    yieldRate: number;
    decisionCoverageRate: number;
  }

  export interface NormalizedCanonicalStatistics extends CanonicalStatistics {
    avgTime: number;
  }

  export function normalizeCanonicalOutcome(source?: Record<string, unknown> | null): NormalizedCanonicalOutcome;
  export function calculateCanonicalStatistics(
    records?: ReadonlyArray<Record<string, unknown> | null | undefined>
  ): CanonicalStatistics;
  export function normalizeCanonicalStatistics(source?: Record<string, unknown> | null): NormalizedCanonicalStatistics;
  export function matchesCanonicalOutcomeFilter(
    record: Record<string, unknown> | null | undefined,
    filter?: string | null
  ): boolean;
  export function getCanonicalOutcomeDefinition(category: CanonicalOutcomeCategory | string): CanonicalOutcomeDefinition;
}

declare module '@/engine/features/results/portDataTypeRenderer.mjs' {
  export type PortDataType =
    | 'Image' | 'Integer' | 'Float' | 'Boolean' | 'String' | 'Point' | 'Rectangle'
    | 'Contour' | 'PointList' | 'DetectionResult' | 'DetectionList' | 'CircleData' | 'LineData' | 'Any';

  export interface ResultField {
    key: string;
    label?: string;
    value: unknown;
    dataType?: PortDataType | string | null;
    unit?: string;
    displayHint?: string;
    status?: string;
    category?: string;
  }

  export interface ResultCard {
    id: string;
    category: string;
    title: string;
    status?: string;
    priority?: number;
    fields: ResultField[];
    meta?: Record<string, unknown> | null;
  }

  export function escapeHtml(value: unknown): string;
  export function inferPortDataType(
    key: string | null | undefined,
    value: unknown,
    explicitType?: string | null
  ): PortDataType | string;
  export function inferResultCategory(field: Pick<ResultField, 'key' | 'value' | 'dataType' | 'category'>): string;
  export function renderPortDataTypeValue(field: ResultField | null | undefined): string;
  export function normalizeAnalysisCard(
    card: Record<string, unknown> | Partial<ResultCard> | null | undefined,
    fallbackStatus?: string
  ): ResultCard;
  export function buildResultCardsFromOutputData(
    outputData: Record<string, unknown> | null | undefined,
    options?: { labelMap?: Record<string, string>; portTypes?: Record<string, string>; status?: string }
  ): ResultCard[];
  export function renderResultCardHtml(
    card: Record<string, unknown> | Partial<ResultCard> | null | undefined,
    options?: { fallbackStatus?: string; maxFields?: number }
  ): string;
  export function summarizeResultField(field: ResultField | null | undefined): string;
}

declare module '@/engine/shared/csvSanitizer.js' {
  export function sanitizeCsvText(value: unknown): string;
  export function formatCsvField(value: unknown): string;
  export function formatCsvRow(fields: Iterable<unknown> | ArrayLike<unknown> | null | undefined): string;
}
