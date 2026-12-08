declare module '@/engine/features/global-variables/globalVariableStore.js' {
  import type {
    GlobalVariableCoerceResult,
    GlobalVariableConversionMode,
    GlobalVariableDraft,
    GlobalVariableFieldErrors,
    GlobalVariableItem,
    GlobalVariableSerializeResult,
    GlobalVariableSourceBinding,
    GlobalVariableTargetBinding,
    GlobalVariableValueType,
    ProjectGlobalVariableSchema,
  } from '@/types/globalVariables';

  export const GLOBAL_VARIABLE_TYPES: readonly GlobalVariableValueType[];
  export const GLOBAL_VARIABLE_CONVERSION_MODES: readonly GlobalVariableConversionMode[];

  export function createEmptyGlobalVariableSchema(): ProjectGlobalVariableSchema;

  export function normalizeGlobalVariableSchema(
    schema?: Record<string, unknown> | ProjectGlobalVariableSchema | null
  ): ProjectGlobalVariableSchema;

  export function normalizeGlobalVariableDefinition(
    variable?: Record<string, unknown> | Partial<GlobalVariableItem> | null
  ): GlobalVariableItem;

  export function normalizeSourceBinding(
    binding?: Record<string, unknown> | Partial<GlobalVariableSourceBinding> | null
  ): GlobalVariableSourceBinding;

  export function normalizeTargetBinding(
    binding?: Record<string, unknown> | Partial<GlobalVariableTargetBinding> | null
  ): GlobalVariableTargetBinding;

  export function createGlobalVariableDefinition(
    input?: Partial<GlobalVariableItem>
  ): GlobalVariableItem;

  export function createVariableDraft(
    variable?: Partial<GlobalVariableItem> | null,
    nextOrder?: number
  ): GlobalVariableDraft;

  export function serializeVariableDraft(
    draft: GlobalVariableDraft,
    schema: ProjectGlobalVariableSchema | Record<string, unknown> | null | undefined,
    originalVariable?: Partial<GlobalVariableItem> | null
  ): GlobalVariableSerializeResult;

  export function validateVariableDraft(
    draft: GlobalVariableDraft,
    schema: ProjectGlobalVariableSchema | Record<string, unknown> | null | undefined,
    originalVariable?: Partial<GlobalVariableItem> | null
  ): GlobalVariableFieldErrors;

  export function coerceGlobalVariableValue(
    valueType: GlobalVariableValueType | string,
    rawValue: unknown
  ): GlobalVariableCoerceResult;

  export function isVariableCompatibleWithDataType(
    valueType: GlobalVariableValueType | string,
    dataType: string | null | undefined,
    conversionMode?: GlobalVariableConversionMode | string
  ): boolean;

  export function normalizeConversionMode(
    value?: string | null
  ): GlobalVariableConversionMode;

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
