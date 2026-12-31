<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import {
  DialogRoot,
  DialogPortal,
  DialogOverlay,
  DialogContent,
  DialogTitle,
  DialogDescription,
} from 'reka-ui';
import {
  Package,
  Loader2,
  X,
  AlertCircle,
  AlertTriangle,
  CheckCircle2,
  Copy,
  Check,
  Save,
  ShieldAlert,
} from 'lucide-vue-next';
import { apiClient, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { readPersistenceRevision } from '@/lib/utils';
import { pushToast } from '@/lib/toast';
import {
  exportRuntimePackage,
  extractRuntimeValidationIssues,
  type ExportRuntimePackageResponse,
  type RuntimePackageValidationIssueDto,
} from '@/lib/templateFlowConverter';
import {
  createDefaultStationUiProfile,
  type StationUiProfileDto,
} from '@/lib/stationUiProfile';
import { useWorkspaceStore } from '@/stores/workspace';
import StationUiProfileEditor from '@/components/projects/StationUiProfileEditor.vue';
import UiButton from '@/components/ui/UiButton.vue';
import type { ProjectDetail } from '@/types/studio';

const props = defineProps<{
  open: boolean;
  projectId: string | null;
  projectName?: string;
  expectedPersistenceRevision?: number | null;
  hasUnsavedChanges?: boolean;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  exported: [result: ExportRuntimePackageResponse];
}>();

const workspace = useWorkspaceStore();

const targetRootDirectory = ref('');
const registerForStationDeployment = ref(true);
const stationUiProfile = ref<StationUiProfileDto>(createDefaultStationUiProfile());
const resolvedRevision = ref<number | null>(null);
const loadingMeta = ref(false);
const savingFirst = ref(false);
const submitting = ref(false);
const errorMessage = ref('');
const validationIssues = ref<RuntimePackageValidationIssueDto[]>([]);
const exportResult = ref<ExportRuntimePackageResponse | null>(null);
const copiedField = ref<string | null>(null);
let copiedResetTimer: number | null = null;

const hasPendingUnsavedDraft = computed(
  () =>
    Boolean(props.hasUnsavedChanges) ||
    Boolean(props.projectId && workspace.currentProject?.id === props.projectId && workspace.dirty)
);

const STATION_PRESET_LABELS: Readonly<Record<string, string>> = {
  Auto: '自动适配角色',
  Operator: '操作员简洁模式',
  Engineer: '工程师调优模式',
};

function clearCopiedResetTimer(): void {
  if (copiedResetTimer !== null) {
    window.clearTimeout(copiedResetTimer);
    copiedResetTimer = null;
  }
}

function hydrateFromSavedDetail(detail: ProjectDetail): void {
  const rev = readPersistenceRevision(detail as unknown as Record<string, unknown>);
  if (rev !== null) resolvedRevision.value = rev;
  const savedUi = detail.stationUiProfile;
  if (savedUi) {
    const def = createDefaultStationUiProfile();
    stationUiProfile.value = {
      preset: savedUi.preset ?? def.preset,
      cards: { ...def.cards, ...(savedUi.cards ?? {}) },
      toolbar: { ...def.toolbar, ...(savedUi.toolbar ?? {}) },
      highlightedOutputs: [...(savedUi.highlightedOutputs ?? [])],
    };
  }
}

async function loadSavedProjectDefaults(projectId: string): Promise<void> {
  if (workspace.currentProject?.id === projectId) {
    hydrateFromSavedDetail(workspace.currentProject);
    if (workspace.persistenceRevision !== null) {
      resolvedRevision.value = workspace.persistenceRevision;
    }
    return;
  }
  loadingMeta.value = true;
  try {
    const detail = await apiClient.get<ProjectDetail>(`/projects/${encodeURIComponent(projectId)}`);
    if (props.projectId === projectId) {
      hydrateFromSavedDetail(detail);
    }
  } catch {
    // 保留外部传入的预期版本
  } finally {
    loadingMeta.value = false;
  }
}

watch(
  () => [props.open, props.projectId] as const,
  ([isOpen, projectId]) => {
    clearCopiedResetTimer();
    if (!isOpen) return;
    targetRootDirectory.value = '';
    registerForStationDeployment.value = true;
    stationUiProfile.value = createDefaultStationUiProfile();
    resolvedRevision.value =
      props.expectedPersistenceRevision !== undefined ? props.expectedPersistenceRevision : null;
    savingFirst.value = false;
    submitting.value = false;
    errorMessage.value = '';
    validationIssues.value = [];
    exportResult.value = null;
    copiedField.value = null;
    if (projectId) {
      void loadSavedProjectDefaults(projectId);
    }
  },
  { immediate: true }
);

onBeforeUnmount(() => {
  clearCopiedResetTimer();
});

function handleOpenChange(nextOpen: boolean): void {
  if ((submitting.value || savingFirst.value) && !nextOpen) return;
  emit('update:open', nextOpen);
}

async function handleSaveUnsavedFirst(): Promise<void> {
  if (!props.projectId || savingFirst.value || submitting.value) return;
  savingFirst.value = true;
  errorMessage.value = '';
  try {
    const { revision } = await workspace.saveProject();
    if (revision !== null && Number.isFinite(revision)) {
      resolvedRevision.value = revision;
    }
    pushToast('工程修改已保存，可以导出最新运行包', 'success');
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    errorMessage.value = describeApiError(err, '保存当前工程失败');
  } finally {
    savingFirst.value = false;
  }
}

async function copyText(field: string, value: string | null | undefined): Promise<void> {
  if (!value) return;
  try {
    await navigator.clipboard.writeText(value);
    copiedField.value = field;
    pushToast('已复制到剪贴板', 'success');
    clearCopiedResetTimer();
    copiedResetTimer = window.setTimeout(() => {
      copiedResetTimer = null;
      if (copiedField.value === field) copiedField.value = null;
    }, 1500);
  } catch {
    pushToast('复制失败，请手动选中复制', 'warning');
  }
}

async function handleSubmit(): Promise<void> {
  if (!props.projectId || submitting.value || hasPendingUnsavedDraft.value) return;
  errorMessage.value = '';
  validationIssues.value = [];
  submitting.value = true;

  try {
    let expectedRev = resolvedRevision.value;
    if (expectedRev === null || !Number.isFinite(expectedRev)) {
      const detail = await apiClient.get<ProjectDetail>(
        `/projects/${encodeURIComponent(props.projectId)}`
      );
      expectedRev = readPersistenceRevision(detail as unknown as Record<string, unknown>);
      resolvedRevision.value = expectedRev;
    }
    const result = await exportRuntimePackage(props.projectId, {
      expectedPersistenceRevision: expectedRev ?? undefined,
      targetRootDirectory: targetRootDirectory.value.trim() || undefined,
      registerForStationDeployment: registerForStationDeployment.value,
      stationUiProfile: stationUiProfile.value,
    });
    exportResult.value = result;
    pushToast(`运行包已导出：${result.packageName || result.packageId}`, 'success');
    emit('exported', result);
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    validationIssues.value = extractRuntimeValidationIssues(err);
    errorMessage.value = describeApiError(err, '导出工站运行包失败');
  } finally {
    submitting.value = false;
  }
}
</script>

<template>
  <DialogRoot :open="open" @update:open="handleOpenChange">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
      <DialogContent
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] flex max-h-[85vh] w-[min(570px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-[var(--cv-radius-sheet)] border p-0 focus:outline-none"
        data-testid="export-runtime-package-dialog"
      >
        <div class="flex shrink-0 items-start justify-between gap-3 border-b border-[var(--cv-hairline)] px-6 pt-6 pb-4">
          <div class="flex min-w-0 items-center gap-3">
            <div class="grid size-10 shrink-0 place-items-center rounded-[12px] bg-action-soft text-action">
              <Package class="size-5" />
            </div>
            <div class="min-w-0">
              <DialogTitle class="text-[16px] font-semibold tracking-[-0.015em] text-fg">导出工站运行包</DialogTitle>
              <DialogDescription class="mt-0.5 truncate text-[12.5px] text-fg-muted" :title="projectName || undefined">
                {{ projectName ? `目标工程：${projectName}` : '打包可执行流程与资源，供工站端部署运行' }}
              </DialogDescription>
            </div>
          </div>
          <button
            type="button"
            aria-label="关闭"
            :disabled="submitting"
            class="cv-modal-close-btn grid size-7 shrink-0 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
            @click="handleOpenChange(false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <!-- Export Success Report -->
        <div v-if="exportResult" class="flex min-h-0 flex-1 flex-col overflow-hidden" data-testid="runtime-export-result">
          <div class="min-h-0 flex-1 overflow-y-auto px-6 py-4">
          <div class="grid gap-3.5">
          <div class="flex items-center gap-2.5 rounded-xl border border-transparent bg-ok-soft px-3.5 py-3 text-xs text-ok-soft-fg">
            <CheckCircle2 class="size-4 shrink-0 text-ok" />
            <div class="min-w-0">
              <div class="font-semibold">运行包导出成功</div>
              <div class="break-all font-mono text-xs opacity-90">
                {{ exportResult.packageName }} · {{ exportResult.packageId }}
              </div>
            </div>
          </div>

          <div class="grid gap-2.5 rounded-[14px] bg-toolbar/65 p-3.5 text-xs">
            <div class="grid gap-2 sm:grid-cols-2">
              <div class="grid min-w-0 gap-0.5">
                <span class="text-xs text-fg-subtle">工站部署注册</span>
                <div
                  class="min-w-0 truncate rounded-[10px] border border-[var(--cv-hairline)] bg-surface px-2.5 py-1.5 text-xs text-fg"
                  data-testid="runtime-export-station-status"
                >
                  <template v-if="exportResult.registeredForStationDeployment">
                    已注册到工站部署库
                  </template>
                  <template v-else>仅导出本地运行包</template>
                </div>
              </div>
              <div v-if="exportResult.stationUiPreset" class="grid min-w-0 gap-0.5">
                <span class="text-xs text-fg-subtle">工站界面预设</span>
                <div
                  class="rounded-[10px] border border-[var(--cv-hairline)] bg-surface px-2.5 py-1.5 text-xs text-fg"
                  data-testid="runtime-export-station-ui-preset"
                >
                  {{ STATION_PRESET_LABELS[exportResult.stationUiPreset] ?? exportResult.stationUiPreset }}
                </div>
              </div>
            </div>

            <div class="grid gap-1">
              <span class="text-xs text-fg-subtle">导出位置</span>
              <div class="flex items-center gap-1.5">
                <code
                  class="flex-1 break-all rounded-[10px] border border-[var(--cv-hairline)] bg-surface px-2.5 py-1.5 font-mono text-xs text-fg"
                  data-testid="runtime-export-root-path"
                >
                  {{ exportResult.packageRootPath }}
                </code>
                <UiButton
                  type="button"
                  variant="secondary"
                  size="xs"
                  class="shrink-0 rounded-full px-3"
                  data-testid="runtime-export-copy-root-btn"
                  @click="copyText('root', exportResult.packageRootPath)"
                >
                  <Check v-if="copiedField === 'root'" class="size-3 text-ok" />
                  <Copy v-else class="size-3" />
                  <span>{{ copiedField === 'root' ? '已复制' : '复制路径' }}</span>
                </UiButton>
              </div>
            </div>

            <details class="rounded-[10px] border border-[var(--cv-hairline)] bg-surface/65 px-3 py-2">
              <summary class="cursor-pointer select-none text-xs font-medium text-fg-muted">
                高级诊断与校验摘要
              </summary>
              <div class="mt-2.5 grid gap-2">
                <div class="grid min-w-0 gap-0.5">
                  <span class="text-xs text-fg-subtle">流程指纹</span>
                  <code
                    class="truncate rounded-[8px] border border-[var(--cv-hairline)] bg-surface px-2.5 py-1 font-mono text-xs text-fg"
                    :title="exportResult.flowHash"
                    data-testid="runtime-export-flow-hash"
                  >
                    {{ exportResult.flowHash }}
                  </code>
                </div>

                <div v-if="exportResult.readmePath" class="grid gap-1">
                  <span class="text-xs text-fg-subtle">运行说明文件</span>
                  <div class="flex items-center gap-1.5">
                    <code
                      class="flex-1 break-all rounded-[8px] border border-[var(--cv-hairline)] bg-surface px-2.5 py-1 font-mono text-xs text-fg"
                      data-testid="runtime-export-readme-path"
                    >
                      {{ exportResult.readmePath }}
                    </code>
                    <UiButton
                      type="button"
                      variant="ghost"
                      size="xs"
                      class="rounded-full"
                      @click="copyText('readme', exportResult.readmePath)"
                    >
                      <Check v-if="copiedField === 'readme'" class="size-3 text-ok" />
                      <Copy v-else class="size-3" />
                    </UiButton>
                  </div>
                </div>

                <div
                  v-if="exportResult.validationReport"
                  class="grid gap-1.5 border-t border-[var(--cv-hairline)] pt-2"
                  data-testid="runtime-export-validation-report"
                >
                  <div class="flex items-center justify-between text-xs">
                    <span class="font-medium text-fg-muted">校验结果</span>
                    <span :class="exportResult.validationReport.isValid ? 'text-ok' : 'text-ng'">
                      {{ exportResult.validationReport.isValid ? '校验通过' : '存在告警/错误' }}
                    </span>
                  </div>
                  <ul
                    v-if="exportResult.validationReport.notes?.length"
                    class="flex flex-wrap gap-1.5 font-mono text-xs text-fg-subtle"
                  >
                    <li
                      v-for="note in exportResult.validationReport.notes"
                      :key="note"
                      class="rounded-full border border-[var(--cv-hairline)] bg-surface px-2 py-0.5"
                    >
                      {{ note }}
                    </li>
                  </ul>
                  <ul v-if="exportResult.validationReport.warnings?.length" class="list-disc pl-4 text-xs text-warn-soft-fg">
                    <li v-for="(warn, idx) in exportResult.validationReport.warnings" :key="idx">{{ warn }}</li>
                  </ul>
                </div>
              </div>
            </details>
          </div>

          </div>
          </div>

          <div class="flex shrink-0 items-center justify-end gap-2 border-t border-[var(--cv-hairline)] bg-toolbar/35 px-6 py-4" data-testid="runtime-export-footer">
            <UiButton type="button" variant="secondary" size="sm" class="rounded-full px-4" @click="exportResult = null">
              重新导出
            </UiButton>
            <UiButton
              type="button"
              variant="primary"
              size="sm"
              class="rounded-full px-4"
              data-testid="runtime-export-done-btn"
              @click="handleOpenChange(false)"
            >
              完成
            </UiButton>
          </div>
        </div>

        <!-- Export Config Form -->
        <form
          v-else
          class="flex min-h-0 flex-1 flex-col overflow-hidden"
          novalidate
          data-testid="export-runtime-package-form"
          @submit.prevent="handleSubmit"
        >
          <div class="min-h-0 flex-1 overflow-y-auto px-6 py-4">
          <div class="grid gap-4">
          <div
            v-if="hasPendingUnsavedDraft"
            class="flex items-start justify-between gap-3 rounded-xl border border-warn/30 bg-warn-soft px-3.5 py-2.5 text-xs text-warn-soft-fg"
            data-testid="runtime-export-unsaved-warning"
          >
            <div class="flex items-start gap-2">
              <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
              <span>当前工作台有未保存修改；为确保线上运行包与已保存流程一致，请先保存后再导出。</span>
            </div>
            <UiButton
              type="button"
              variant="secondary"
              size="xs"
              class="shrink-0 rounded-full px-3"
              :disabled="savingFirst"
              data-testid="runtime-export-save-first-btn"
              @click="handleSaveUnsavedFirst"
            >
              <Loader2 v-if="savingFirst" class="size-3 animate-spin" />
              <Save v-else class="size-3" />
              <span>{{ savingFirst ? '保存中...' : '立即保存' }}</span>
            </UiButton>
          </div>

          <label class="inline-flex items-center gap-2 text-[12.5px] text-fg-muted select-none cursor-pointer">
            <input
              v-model="registerForStationDeployment"
              type="checkbox"
              data-testid="runtime-register-station-checkbox"
              class="rounded border-border accent-action"
            />
            <span>导出后自动注册到工站部署库</span>
          </label>

          <StationUiProfileEditor v-model="stationUiProfile" :disabled="submitting" />

          <details class="rounded-[12px] border border-[var(--cv-hairline)] bg-toolbar/35 px-3.5 py-2.5">
            <summary class="cursor-pointer select-none text-xs font-medium text-fg-muted">
              高级选项（自定义导出目录）
            </summary>
            <div class="mt-2.5 grid gap-1.5">
              <label for="runtime-target-root" class="text-xs font-medium text-fg-muted">
                目标导出根目录（选填）
              </label>
              <input
                id="runtime-target-root"
                v-model="targetRootDirectory"
                type="text"
                autocomplete="off"
                placeholder="留空则写入系统默认受控导出目录"
                data-testid="runtime-target-root-input"
                class="h-9.5 w-full rounded-[10px] border border-border bg-surface px-3 font-mono text-[13px] text-fg placeholder:font-sans placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              />
            </div>
          </details>

          <div
            v-if="errorMessage"
            class="grid gap-2 rounded-xl border border-transparent bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
            role="alert"
            data-testid="runtime-export-error"
          >
            <div class="flex items-start gap-2">
              <AlertCircle class="mt-0.5 size-3.5 shrink-0 text-ng" />
              <span class="whitespace-pre-line">{{ errorMessage }}</span>
            </div>

            <div
              v-if="validationIssues.length > 0"
              class="grid gap-1 border-t border-ng/20 pt-2"
              data-testid="runtime-export-validation-issues"
            >
              <div class="flex items-center gap-1 font-medium text-ng">
                <ShieldAlert class="size-3.5" />
                <span>运行包校验问题（{{ validationIssues.length }} 项）</span>
              </div>
              <ul class="grid gap-1 text-xs">
                <li
                  v-for="(issue, idx) in validationIssues"
                  :key="`${issue.code}-${idx}`"
                  class="rounded-lg border border-ng/20 bg-surface/80 px-2.5 py-1.5 text-fg"
                >
                  <span class="font-mono font-semibold text-ng">[{{ issue.severity }}] {{ issue.code }}</span>
                  <span class="ml-1">{{ issue.message }}</span>
                  <span v-if="issue.relativePath" class="ml-1 font-mono text-xs text-fg-subtle">
                    ({{ issue.relativePath }})
                  </span>
                </li>
              </ul>
            </div>
          </div>

          </div>
          </div>

          <div class="flex shrink-0 items-center justify-end gap-2 border-t border-[var(--cv-hairline)] bg-toolbar/35 px-6 py-4" data-testid="runtime-export-footer">
            <UiButton type="button" variant="secondary" size="sm" class="rounded-full px-4" :disabled="submitting" @click="handleOpenChange(false)">
              取消
            </UiButton>
            <UiButton
              type="submit"
              variant="primary"
              size="sm"
              class="rounded-full px-4"
              :disabled="!projectId || submitting || loadingMeta || savingFirst || hasPendingUnsavedDraft"
              data-testid="runtime-export-submit-btn"
            >
              <Loader2 v-if="submitting" class="size-3.5 animate-spin" />
              <Package v-else class="size-3.5" />
              <span>{{ submitting ? '正在导出...' : '开始导出' }}</span>
            </UiButton>
          </div>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
