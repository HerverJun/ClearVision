declare module '@/engine/features/settings/settingsValidators.js' {
  export interface AiValidationSuccess<T = unknown> {
    ok: true;
    value: T;
  }

  export interface AiValidationFailure {
    ok: false;
    message: string;
  }

  export type AiValidationResult<T = unknown> =
    | AiValidationSuccess<T>
    | AiValidationFailure;

  export interface AiModelDraftValidationPayload {
    name?: string | null;
    model?: string | null;
    timeoutMs?: number | string | null;
    protocol?: string | null;
    wireApi?: string | null;
    authMode?: string | null;
    apiKeyOperation?: string | null;
    apiKey?: string | null;
    roleBindings?: readonly string[] | null;
    priority?: number | string | null;
    baseUrl?: string | null;
  }

  export function validateAiModelDraftPayload<T extends AiModelDraftValidationPayload>(
    payload: T
  ): AiValidationResult<T>;

  export function assertValidation<T>(result: AiValidationResult<T>): T;
}
