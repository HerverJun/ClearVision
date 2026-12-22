declare module '@/engine/features/global-variables/globalVariableStore.js' {
  import type {
    GlobalVariableCoerceResult,
    GlobalVariableConversionMode,
    GlobalVariableDraft,
    GlobalVariableItem,
    GlobalVariableSerializeResult,
    GlobalVariableValueType,
    ProjectGlobalVariableSchema,
  } from '@/types/globalVariables';

  export const GLOBAL_VARIABLE_TYPES: readonly GlobalVariableValueType[];
  export const GLOBAL_VARIABLE_CONVERSION_MODES: readonly GlobalVariableConversionMode[];

  export function normalizeGlobalVariableSchema(
    schema?: Record<string, unknown> | ProjectGlobalVariableSchema | null
  ): ProjectGlobalVariableSchema;

  export function createVariableDraft(
    variable?: Partial<GlobalVariableItem> | null,
    nextOrder?: number
  ): GlobalVariableDraft;

  export function serializeVariableDraft(
    draft: GlobalVariableDraft,
    schema: ProjectGlobalVariableSchema | Record<string, unknown> | null | undefined,
    originalVariable?: Partial<GlobalVariableItem> | null
  ): GlobalVariableSerializeResult;

  export function coerceGlobalVariableValue(
    valueType: GlobalVariableValueType | string,
    rawValue: unknown
  ): GlobalVariableCoerceResult;

  export function isVariableCompatibleWithDataType(
    valueType: GlobalVariableValueType | string,
    dataType: string | null | undefined,
    conversionMode?: GlobalVariableConversionMode | string
  ): boolean;

  export function normalizeValueType(
    valueType?: string | null
  ): GlobalVariableValueType;

  export function formatValueForInput(
    valueType: GlobalVariableValueType | string,
    value: unknown
  ): string;

  export function formatGlobalVariableValue(value: unknown): string;

  export function getTypeLabel(
    valueType: GlobalVariableValueType | string
  ): string;

  export function sameId(left: unknown, right: unknown): boolean;
}
