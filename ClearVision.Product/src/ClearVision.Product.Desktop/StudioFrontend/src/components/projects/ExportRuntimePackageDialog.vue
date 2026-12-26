<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue';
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
  CheckCircle2,
  Copy,
  Check,
  ShieldAlert,
} from 'lucide-vue-next';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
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
import StationUiProfileEditor from '@/components/projects/StationUiProfileEditor.vue';
import UiButton from '@/components/ui/UiButton.vue';
import type { ProjectFlowData } from '@/types/studio';

const props = defineProps<{
  open: boolean;
  projectId: string | null;
  projectName?: string;
  flowProvider?: () => Promise<ProjectFlowData | undefined>;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  exported: [result: ExportRuntimePackageResponse];
}>();

const targetRootDirectory = ref('');
const registerForStationDeployment = ref(true);
const stationUiProfile = ref<StationUiProfileDto>(createDefaultStationUiProfile());
const submitting = ref(false);
const errorMessage = ref('');
const validationIssues = ref<RuntimePackageValidationIssueDto[]>([]);
const exportResult = ref<ExportRuntimePackageResponse | null>(null);
const copiedField = ref<string | null>(null);
let copiedResetTimer: number | null = null;

function clearCopiedResetTimer(): void {
  if (copiedResetTimer !== null) {
    window.clearTimeout(copiedResetTimer);
    copiedResetTimer = null;
  }
}

watch(
  () => props.open,
  (isOpen) => {
    clearCopiedResetTimer();
    if (!isOpen) return;
    targetRootDirectory.value = '';
    registerForStationDeployment.value = true;
    stationUiProfile.value = createDefaultStationUiProfile();
    submitting.value = false;
    errorMessage.value = '';
    validationIssues.value = [];
    exportResult.value = null;
    copiedField.value = null;
  }
);

onBeforeUnmount(() => {
  clearCopiedResetTimer();
});

function handleOpenChange(nextOpen: boolean): void {
  if (submitting.value && !nextOpen) return;
  emit('update:open', nextOpen);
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
  if (!props.projectId || submitting.value) return;
  errorMessage.value = '';
  validationIssues.value = [];
  submitting.value = true;

  try {
    const flow = props.flowProvider ? await props.flowProvider() : undefined;
    const result = await exportRuntimePackage(props.projectId, {
      targetRootDirectory: targetRootDirectory.value.trim() || undefined,
      flow,
      registerForStationDeployment: registerForStationDeployment.value,
      stationUiProfile: stationUiProfile.value,
    });
    exportResult.value = result;
    pushToast(`运行包已导出：${result.packageId}`, 'success');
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
            <div class="grid gap-1">
              <span class="text-xs text-fg-subtle">导出路径（packageRootPath）</span>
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

            <div class="grid gap-2 sm:grid-cols-2">
              <div class="grid min-w-0 gap-0.5">
                <span class="text-xs text-fg-subtle">流程哈希（flowHash）</span>
                <code
                  class="truncate rounded-[10px] border border-[var(--cv-hairline)] bg-surface px-2.5 py-1.5 font-mono text-xs text-fg"
                  :title="exportResult.flowHash"
                  data-testid="runtime-export-flow-hash"
                >
                  {{ exportResult.flowHash }}
                </code>
              </div>
              <div class="grid min-w-0 gap-0.5">
                <span class="text-xs text-fg-subtle">工站部署注册</span>
                <div
                  class="min-w-0 truncate rounded-[10px] border border-[var(--cv-hairline)] bg-surface px-2.5 py-1.5 text-xs text-fg"
                  data-testid="runtime-export-station-status"
                >
                  <template v-if="exportResult.registeredForStationDeployment">
                    已注册<span v-if="exportResult.stationPackageId" class="ml-1 font-mono text-fg-muted">({{ exportResult.stationPackageId }})</span>
                  </template>
                  <template v-else>未注册到工站部署库</template>
                </div>
              </div>
            </div>

            <div v-if="exportResult.stationUiPreset" class="grid gap-0.5">
              <span class="text-xs text-fg-subtle">工站界面预设（stationUiPreset）</span>
              <div
                class="rounded-[10px] border border-[var(--cv-hairline)] bg-surface px-2.5 py-1.5 font-mono text-xs text-fg"
                data-testid="runtime-export-station-ui-preset"
              >
                {{ exportResult.stationUiPreset }}
              </div>
            </div>

            <div v-if="exportResult.readmePath" class="grid gap-1">
              <span class="text-xs text-fg-subtle">说明文档（readmePath）</span>
              <div class="flex items-center gap-1.5">
                <code
                  class="flex-1 break-all rounded-[10px] border border-[var(--cv-hairline)] bg-surface px-2.5 py-1.5 font-mono text-xs text-fg"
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
              class="grid gap-1.5 border-t border-[var(--cv-hairline)] pt-2.5"
              data-testid="runtime-export-validation-report"
            >
              <div class="flex items-center justify-between text-xs">
                <span class="font-medium text-fg-muted">校验报告摘要</span>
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
          <div class="grid gap-1.5">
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

          <label class="inline-flex items-center gap-2 text-[12.5px] text-fg-muted select-none cursor-pointer">
            <input
              v-model="registerForStationDeployment"
              type="checkbox"
              data-testid="runtime-register-station-checkbox"
              class="rounded border-border accent-action"
            />
            <span>导出后自动注册为工站部署包（registerForStationDeployment）</span>
          </label>

          <StationUiProfileEditor v-model="stationUiProfile" :disabled="submitting" />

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
              :disabled="!projectId || submitting"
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
