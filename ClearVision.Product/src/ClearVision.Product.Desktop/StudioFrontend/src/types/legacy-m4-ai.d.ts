declare module '@legacy/features/settings/settingsValidators.js' {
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

declare module '@legacy/features/settings/settingsApi.js' {
  const settingsApi: {
    discoverAiModels(payload: Record<string, unknown>): Promise<Record<string, unknown>>;
    previewAiEndpoint(payload: Record<string, unknown>): Promise<Record<string, unknown>>;
    [key: string]: (...args: unknown[]) => Promise<unknown>;
  };
  export default settingsApi;
}

declare module '@legacy/features/settings/settingsNormalizers.js' {
  export function installSettingsNormalizers(SettingsView: { prototype: Record<string, unknown> }): void;
}

declare module '@legacy/features/settings/tabs/aiTab.js' {
  export function installAiTab(SettingsView: { prototype: Record<string, unknown> }): void;
}

declare module '@legacy/features/settings/tabs/aiProviderTools.js' {
  export function installAiProviderTools(SettingsView: { prototype: Record<string, unknown> }): void;
}
