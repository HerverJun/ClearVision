export type StorageSavePolicy = 'All' | 'NgOnly' | 'None';

export const STORAGE_SAVE_POLICIES: readonly StorageSavePolicy[] = ['All', 'NgOnly', 'None'] as const;

export const STORAGE_SAVE_POLICY_META: Readonly<
  Record<StorageSavePolicy, { label: string; description: string }>
> = Object.freeze({
  All: {
    label: '保存所有图像',
    description: '记录全部检测图像（OK 与 NG），便于全量追溯。',
  },
  NgOnly: {
    label: '仅保存 NG 图像',
    description: '仅在检测不合格时落盘，兼顾异常复盘与磁盘占用。',
  },
  None: {
    label: '不保存图像',
    description: '运行检测期间不将图像写入磁盘。',
  },
});

export interface StorageSettingsDto {
  imageSavePath: string;
  savePolicy: StorageSavePolicy;
  retentionDays: number;
  /** 历史配置兼容字段，仅只读展示，保存时不提交。 */
  minFreeSpaceGb: number;
}

export interface StorageSettingsUpdateSection {
  imageSavePath: string;
  savePolicy: StorageSavePolicy;
  retentionDays: number;
}

export interface StorageSettingsUpdatePayload {
  saveScope: 'storage';
  expectedRevision: number;
  storage: StorageSettingsUpdateSection;
}

export interface DiskUsageDto {
  driveName: string;
  sourcePath: string;
  isAccessible: boolean;
  canWrite: boolean;
  totalBytes: number;
  usedBytes: number;
  freeBytes: number;
  totalGb: number;
  usedGb: number;
  freeGb: number;
  usedPercent: number;
}

export interface StorageValidationIssue {
  field: string;
  message: string;
  code?: string;
}

export interface SettingsGetResponse {
  safeSubset?: boolean;
  revision?: number;
  storage?: Partial<StorageSettingsDto>;
}

export interface SettingsPutResponse {
  message?: string;
  config?: {
    revision?: number;
    storage?: Partial<StorageSettingsDto>;
  };
  revision?: number;
  noOp?: boolean;
}

export function createDefaultStorageSettings(): StorageSettingsDto {
  return {
    imageSavePath: 'D:\\VisionData\\Images',
    savePolicy: 'NgOnly',
    retentionDays: 30,
    minFreeSpaceGb: 5,
  };
}

export function normalizeSavePolicy(value: unknown): StorageSavePolicy {
  if (value === 'All' || value === 'NgOnly' || value === 'None') {
    return value;
  }
  return 'NgOnly';
}

function toFiniteNumber(value: unknown, fallback: number): number {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

export function normalizeStorageSettings(
  raw: Partial<StorageSettingsDto> | null | undefined,
  fallbackMinFreeSpaceGb?: number
): StorageSettingsDto {
  const defaults = createDefaultStorageSettings();
  return {
    imageSavePath: typeof raw?.imageSavePath === 'string' ? raw.imageSavePath : defaults.imageSavePath,
    savePolicy: normalizeSavePolicy(raw?.savePolicy),
    retentionDays: toFiniteNumber(raw?.retentionDays, defaults.retentionDays),
    minFreeSpaceGb: toFiniteNumber(
      raw?.minFreeSpaceGb,
      fallbackMinFreeSpaceGb ?? defaults.minFreeSpaceGb
    ),
  };
}

export function normalizeDiskUsage(raw: Partial<DiskUsageDto> | null | undefined): DiskUsageDto {
  return {
    driveName: String(raw?.driveName ?? ''),
    sourcePath: String(raw?.sourcePath ?? ''),
    isAccessible: Boolean(raw?.isAccessible),
    canWrite: Boolean(raw?.canWrite),
    totalBytes: toFiniteNumber(raw?.totalBytes, 0),
    usedBytes: toFiniteNumber(raw?.usedBytes, 0),
    freeBytes: toFiniteNumber(raw?.freeBytes, 0),
    totalGb: toFiniteNumber(raw?.totalGb, 0),
    usedGb: toFiniteNumber(raw?.usedGb, 0),
    freeGb: toFiniteNumber(raw?.freeGb, 0),
    usedPercent: Math.min(100, Math.max(0, toFiniteNumber(raw?.usedPercent, 0))),
  };
}

export function normalizeStorageValidationIssues(raw: unknown): StorageValidationIssue[] {
  if (!Array.isArray(raw)) return [];
  const issues: StorageValidationIssue[] = [];
  for (const item of raw) {
    if (!item || typeof item !== 'object') continue;
    const record = item as Record<string, unknown>;
    const message = String(record.message ?? record.Message ?? '').trim();
    if (!message) continue;
    issues.push({
      field: String(record.field ?? record.Field ?? '').trim(),
      message,
      code: record.code ? String(record.code) : undefined,
    });
  }
  return issues;
}
