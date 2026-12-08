declare module '@/engine/shared/parameterDependencyRules.js' {
  export interface ParameterDependencyCondition {
    parameter?: string;
    equals?: unknown;
    notEquals?: unknown;
    empty?: boolean;
    notEmpty?: boolean;
    in?: unknown[];
    notIn?: unknown[];
    truthy?: boolean;
    falsy?: boolean;
    all?: ParameterDependencyCondition[];
    any?: ParameterDependencyCondition[];
  }

  export interface ParameterDependencyRule {
    required?: boolean;
    requiredWhen?: ParameterDependencyCondition | null;
    enabledWhen?: ParameterDependencyCondition | null;
    disabledWhen?: ParameterDependencyCondition | null;
    visibleWhen?: ParameterDependencyCondition | null;
    hiddenWhen?: ParameterDependencyCondition | null;
    ignoredWhen?: ParameterDependencyCondition | null;
    atLeastOneGroup?: string | null;
    atLeastOneOf?: string[];
    mutuallyExclusiveGroup?: string | null;
    mutuallyExclusiveWith?: string[];
    aliasFor?: string | null;
    deprecated?: boolean;
    resourceKind?: string | null;
    reasonCode?: string | null;
    disabledReason?: string;
    atLeastOneMessage?: string;
  }

  export interface ParameterEffectiveState {
    parameterName: string;
    rawRequired: boolean;
    effectiveRequired: boolean;
    effectiveDisabled: boolean;
    effectiveVisible: boolean;
    effectiveIgnored: boolean;
    disabledReason: string;
    rule: ParameterDependencyRule | null;
  }

  export interface OutputAvailabilityState {
    outputName: string;
    isAvailable: boolean;
    isGuaranteed: boolean;
    reasonCode: string;
    rule: Record<string, unknown> | null;
  }

  export interface EffectiveRequiredParameterError {
    name: string;
    parameterNames: string[];
    kind: 'required' | 'atLeastOneOf';
    message: string;
  }

  export interface ParameterEvaluationOptions {
    values?: Record<string, unknown> | null;
    getLabel?: (param: Record<string, unknown>, name: string) => string;
  }

  export function normalizeParameterName(name: unknown): string;
  export function normalizeOperatorType(operatorOrType: unknown): string;
  export function isPendingParameterSentinel(value: unknown): boolean;
  export function isEmptyParameterValue(value: unknown): boolean;
  export function normalizeAcquisitionSourceType(value: unknown): string;
  export function getParameterRawName(param: unknown): string;
  export function isParameterRawRequired(param: unknown): boolean;
  export function getParameterEffectiveValue(param: unknown): unknown;
  export function getOperatorParameterValue(
    operator: Record<string, unknown> | null | undefined,
    parameterName: string,
    values?: Record<string, unknown> | null
  ): unknown;
  export function getOperatorParameterRule(
    operatorOrType: Record<string, unknown> | string | null | undefined,
    parameterName: string
  ): ParameterDependencyRule | null;
  export function getParameterEffectiveState(
    operator: Record<string, unknown> | null | undefined,
    paramOrName: string | Record<string, unknown>,
    options?: ParameterEvaluationOptions
  ): ParameterEffectiveState;
  export function getOperatorParameterStates(
    operator: Record<string, unknown> | null | undefined,
    params?: Record<string, unknown>[] | null,
    options?: ParameterEvaluationOptions
  ): Map<string, ParameterEffectiveState>;
  export function getOutputAvailabilityState(
    operator: Record<string, unknown> | null | undefined,
    outputOrName: string | Record<string, unknown>,
    options?: ParameterEvaluationOptions
  ): OutputAvailabilityState;
  export function getOperatorOutputAvailabilityStates(
    operator: Record<string, unknown> | null | undefined,
    outputs?: Record<string, unknown>[] | null,
    options?: ParameterEvaluationOptions
  ): Map<string, OutputAvailabilityState>;
  export function shouldIncludePendingParameter(
    operator: Record<string, unknown> | null | undefined,
    parameterName: string,
    options?: ParameterEvaluationOptions
  ): boolean;
  export function collectEffectiveRequiredParameterErrors(
    operator: Record<string, unknown> | null | undefined,
    params?: Record<string, unknown>[] | null,
    options?: ParameterEvaluationOptions
  ): EffectiveRequiredParameterError[];
}
