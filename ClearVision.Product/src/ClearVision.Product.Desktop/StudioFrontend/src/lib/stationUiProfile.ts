export type StationUiPreset = 'Auto' | 'Operator' | 'Engineer';

export type StationCardVisibility = 'Auto' | 'Show' | 'Hide';

export interface StationUiCardOverridesDto {
  cameraStatus?: StationCardVisibility;
  plcStatus?: StationCardVisibility;
  yieldMetrics?: StationCardVisibility;
  primaryOutputs?: StationCardVisibility;
  runtimeParameters?: StationCardVisibility;
  globalVariables?: StationCardVisibility;
  recentResults?: StationCardVisibility;
  runtimeLog?: StationCardVisibility;
}

export interface StationUiToolbarPolicyDto {
  allowLocalPackagePicker?: boolean | null;
  allowOfflineImageTest?: boolean | null;
  allowHardwareSettings?: boolean | null;
}

export interface StationUiProfileDto {
  preset: StationUiPreset;
  cards?: StationUiCardOverridesDto;
  toolbar?: StationUiToolbarPolicyDto;
  highlightedOutputs?: string[];
}

export function createDefaultStationUiProfile(): StationUiProfileDto {
  return {
    preset: 'Auto',
    cards: {
      cameraStatus: 'Auto',
      plcStatus: 'Auto',
      yieldMetrics: 'Auto',
      primaryOutputs: 'Auto',
      runtimeParameters: 'Auto',
      globalVariables: 'Auto',
      recentResults: 'Auto',
      runtimeLog: 'Auto',
    },
    toolbar: {
      allowLocalPackagePicker: null,
      allowOfflineImageTest: null,
      allowHardwareSettings: null,
    },
    highlightedOutputs: [],
  };
}

export function hasCustomStationUiProfile(profile: StationUiProfileDto | null | undefined): boolean {
  if (!profile) return false;
  if (profile.preset !== 'Auto') return true;
  if (profile.highlightedOutputs?.some((item) => item.trim().length > 0)) return true;
  const cards = profile.cards;
  if (cards && Object.values(cards).some((value) => value !== undefined && value !== 'Auto')) {
    return true;
  }
  const toolbar = profile.toolbar;
  if (
    toolbar &&
    ((toolbar.allowLocalPackagePicker !== null && toolbar.allowLocalPackagePicker !== undefined) ||
      (toolbar.allowOfflineImageTest !== null && toolbar.allowOfflineImageTest !== undefined) ||
      (toolbar.allowHardwareSettings !== null && toolbar.allowHardwareSettings !== undefined))
  ) {
    return true;
  }
  return false;
}

export function parseHighlightedOutputs(raw: string): string[] {
  return raw
    .split(/[,，;\n]/)
    .map((item) => item.trim())
    .filter((item) => item.length > 0);
}

export function normalizeStationUiProfile(
  profile: StationUiProfileDto | null | undefined
): StationUiProfileDto | undefined {
  if (!profile || !hasCustomStationUiProfile(profile)) return undefined;
  const highlightedOutputs = Array.from(
    new Set((profile.highlightedOutputs ?? []).map((item) => item.trim()).filter((item) => item.length > 0))
  ).slice(0, 20);

  const cards: StationUiCardOverridesDto = {};
  if (profile.cards) {
    for (const [key, value] of Object.entries(profile.cards)) {
      if (value && value !== 'Auto') {
        cards[key as keyof StationUiCardOverridesDto] = value;
      }
    }
  }

  const toolbar: StationUiToolbarPolicyDto = {};
  if (profile.toolbar) {
    if (profile.toolbar.allowLocalPackagePicker !== null && profile.toolbar.allowLocalPackagePicker !== undefined) {
      toolbar.allowLocalPackagePicker = profile.toolbar.allowLocalPackagePicker;
    }
    if (profile.toolbar.allowOfflineImageTest !== null && profile.toolbar.allowOfflineImageTest !== undefined) {
      toolbar.allowOfflineImageTest = profile.toolbar.allowOfflineImageTest;
    }
    if (profile.toolbar.allowHardwareSettings !== null && profile.toolbar.allowHardwareSettings !== undefined) {
      toolbar.allowHardwareSettings = profile.toolbar.allowHardwareSettings;
    }
  }

  return {
    preset: profile.preset,
    ...(Object.keys(cards).length > 0 ? { cards } : {}),
    ...(Object.keys(toolbar).length > 0 ? { toolbar } : {}),
    ...(highlightedOutputs.length > 0 ? { highlightedOutputs } : {}),
  };
}
