<script setup lang="ts">
import { ref, watch } from 'vue';
import {
  DialogRoot,
  DialogPortal,
  DialogOverlay,
  DialogContent,
  DialogTitle,
  DialogDescription,
} from 'reka-ui';
import { Upload, FileJson2, AlertTriangle, AlertCircle, Loader2, X, CheckCircle2 } from 'lucide-vue-next';
import { useProjectsStore } from '@/stores/projects';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import {
  MAX_PROJECT_IMPORT_BYTES,
  buildCreateProjectImportPayload,
  parseAndValidateProjectImportJson,
  type ParsedProjectImport,
} from '@/lib/projectTransfer';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import type { ProjectDetail } from '@/types/studio';

const props = defineProps<{
  open: boolean;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  imported: [payload: { project: ProjectDetail; openAfterImport: boolean }];
}>();

const projectsStore = useProjectsStore();

const fileInputRef = ref<HTMLInputElement | null>(null);
const selectedFileName = ref('');
const parsedImport = ref<ParsedProjectImport | null>(null);
const importName = ref('');
const importDescription = ref('');
const openAfterImport = ref(true);
const submitting = ref(false);
const errorMessage = ref('');

watch(
  () => props.open,
  (isOpen) => {
    if (isOpen) {
      selectedFileName.value = '';
      parsedImport.value = null;
      importName.value = '';
      importDescription.value = '';
      openAfterImport.value = true;
      submitting.value = false;
      errorMessage.value = '';
      if (fileInputRef.value) {
        fileInputRef.value.value = '';
      }
    }
  }
);

function handleOpenChange(nextOpen: boolean): void {
  if (submitting.value && !nextOpen) return;
  emit('update:open', nextOpen);
}

function triggerFilePick(): void {
  fileInputRef.value?.click();
}

function readFileAsText(file: File): Promise<string> {
  if (typeof file.text === 'function') {
    return file.text();
  }
  return new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(typeof reader.result === 'string' ? reader.result : '');
    reader.onerror = () => reject(reader.error ?? new Error('读取所选工程文件失败'));
    reader.readAsText(file, 'utf-8');
  });
}

async function handleFileChange(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement | null;
  const file = input?.files?.[0];
  if (!file) return;

  errorMessage.value = '';
  parsedImport.value = null;
  selectedFileName.value = file.name;

  if (file.size > MAX_PROJECT_IMPORT_BYTES) {
    errorMessage.value = '所选文件超过 20 MB 限制，请确认是否为有效的工程 JSON 文件。';
    if (input) input.value = '';
    return;
  }

  try {
    const text = await readFileAsText(file);
    const existingNames = projectsStore.projects.map((p) => p.name);
    const parsed = parseAndValidateProjectImportJson(text, existingNames);
    parsedImport.value = parsed;
    importName.value = parsed.suggestedName;
    importDescription.value = parsed.description;
  } catch (err) {
    errorMessage.value = err instanceof Error ? err.message : '无法解析所选工程文件';
  } finally {
    if (input) input.value = '';
  }
}

async function handleSubmit(): Promise<void> {
  if (!parsedImport.value || submitting.value) return;
  errorMessage.value = '';

  const trimmedName = importName.value.trim();
  if (!trimmedName) {
    errorMessage.value = '请输入导入后的工程名称';
    return;
  }
  if (trimmedName.length > 200) {
    errorMessage.value = '工程名称不能超过 200 个字符';
    return;
  }
  if (importDescription.value.trim().length > 1000) {
    errorMessage.value = '工程描述不能超过 1000 个字符';
    return;
  }

  submitting.value = true;
  try {
    const payload = buildCreateProjectImportPayload(parsedImport.value, {
      name: trimmedName,
      description: importDescription.value.trim(),
    });
    const project = await projectsStore.importProject(payload);
    pushToast(`已导入新工程“${project.name}”`, 'success');
    emit('update:open', false);
    emit('imported', {
      project,
      openAfterImport: openAfterImport.value,
    });
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    errorMessage.value = describeApiError(err, '导入工程失败');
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
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] max-h-[88vh] w-[min(510px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 overflow-y-auto rounded-[var(--cv-radius-sheet)] border p-6 focus:outline-none"
        data-testid="import-project-dialog"
      >
        <div class="flex items-start justify-between gap-3">
          <div class="flex items-center gap-3">
            <div class="grid size-10 shrink-0 place-items-center rounded-[12px] bg-action-soft text-action">
              <Upload class="size-5" />
            </div>
            <div>
              <DialogTitle class="text-[16px] font-semibold tracking-[-0.015em] text-fg">导入工程 JSON</DialogTitle>
              <DialogDescription class="mt-0.5 text-[12.5px] text-fg-muted">
                导入为全新独立工程副本（自动分配新工程 ID，不影响原工程）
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

        <input
          ref="fileInputRef"
          type="file"
          accept=".cvproj.json,.json,application/json"
          class="hidden"
          data-testid="import-project-file-input"
          @change="handleFileChange"
        />

        <form class="mt-5 grid gap-4" novalidate data-testid="import-project-form" @submit.prevent="handleSubmit">
          <!-- File Picker Box -->
          <div class="flex items-center justify-between gap-3 rounded-[14px] border border-dashed border-border-strong/75 bg-toolbar/65 px-4 py-3.5">
            <div class="flex items-center gap-3 min-w-0">
              <span class="grid size-9 shrink-0 place-items-center rounded-[10px] bg-action-soft text-action">
                <FileJson2 class="size-4.5" />
              </span>
              <div class="min-w-0">
                <div class="truncate text-[13px] font-medium text-fg" data-testid="import-selected-filename">
                  {{ selectedFileName || '请选择 .cvproj.json 或 .json 工程文件' }}
                </div>
                <div class="mt-0.5 text-xs text-fg-muted">
                  兼容新版与旧入口导出的工程快照文件
                </div>
              </div>
            </div>
            <UiButton
              type="button"
              variant="secondary"
              size="xs"
              class="shrink-0 rounded-full px-3"
              :disabled="submitting"
              data-testid="import-pick-file-btn"
              @click="triggerFilePick"
            >
              {{ selectedFileName ? '重新选择' : '选择文件' }}
            </UiButton>
          </div>

          <!-- Parsed Summary & Editable Fields -->
          <template v-if="parsedImport">
            <div
              class="grid grid-cols-2 gap-2.5 rounded-[14px] bg-toolbar/65 px-3.5 py-3 text-xs sm:grid-cols-4"
              data-testid="import-summary-card"
            >
              <div>
                <div class="text-xs text-fg-subtle">算子节点</div>
                <div class="mt-0.5 font-mono font-semibold text-fg" data-testid="import-summary-operators">
                  {{ parsedImport.operatorCount }}
                </div>
              </div>
              <div>
                <div class="text-xs text-fg-subtle">连线数</div>
                <div class="mt-0.5 font-mono font-semibold text-fg" data-testid="import-summary-connections">
                  {{ parsedImport.connectionCount }}
                </div>
              </div>
              <div>
                <div class="text-xs text-fg-subtle">判定配置</div>
                <div class="mt-0.5 font-medium text-fg" data-testid="import-summary-decision">
                  {{ parsedImport.hasDecisionConfiguration ? '已包含' : '无' }}
                </div>
              </div>
              <div>
                <div class="text-xs text-fg-subtle">全局变量</div>
                <div class="mt-0.5 font-mono font-semibold text-fg" data-testid="import-summary-gvars">
                  {{ parsedImport.globalVariableCount }}
                </div>
              </div>
            </div>

            <!-- Asset / Station UI / GlobalSettings Notice -->
            <div
              v-if="parsedImport.hasAssets || parsedImport.hasStationUiProfile || parsedImport.hasGlobalSettings"
              class="flex items-start gap-2 rounded-xl border border-transparent bg-info-soft px-3.5 py-2.5 text-xs leading-relaxed text-info-soft-fg"
              data-testid="import-boundary-warning"
            >
              <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-info" />
              <span>
                检测到源文件含
                <template v-if="parsedImport.hasAssets">
                  标定/空间资产（{{ parsedImport.calibrationAssetCount + parsedImport.spatialAssetCount }} 项）
                </template>
                <template v-if="parsedImport.hasAssets && parsedImport.hasStationUiProfile">、</template>
                <template v-if="parsedImport.hasStationUiProfile">工站界面配置</template>
                <template v-if="(parsedImport.hasAssets || parsedImport.hasStationUiProfile) && parsedImport.hasGlobalSettings">以及</template>
                <template v-if="parsedImport.hasGlobalSettings">旧版全局设置</template>
                。导入时将一并迁移流程、全局变量、标定/空间资产与工站界面配置；旧版全局设置不会覆盖当前系统设置。
              </span>
            </div>

            <div class="group grid gap-1.5">
              <div class="flex items-baseline justify-between gap-2">
                <label for="import-project-name" class="text-xs font-medium text-fg-muted group-focus-within:text-action">
                  导入后工程名称 <span class="text-ng">*</span>
                </label>
                <span class="font-mono text-xs text-fg-subtle">{{ importName.trim().length }}/200</span>
              </div>
              <input
                id="import-project-name"
                v-model="importName"
                type="text"
                maxlength="200"
                autocomplete="off"
                data-testid="import-project-name-input"
                class="h-9.5 w-full rounded-[10px] border border-border bg-surface px-3 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
              />
            </div>

            <div class="group grid gap-1.5">
              <label for="import-project-desc" class="text-xs font-medium text-fg-muted group-focus-within:text-action">
                工程描述
              </label>
              <textarea
                id="import-project-desc"
                v-model="importDescription"
                rows="2"
                maxlength="1000"
                data-testid="import-project-desc-input"
                class="w-full resize-none rounded-[10px] border border-border bg-surface px-3 py-2 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
              />
            </div>

            <label class="inline-flex items-center gap-2 text-[12.5px] text-fg-muted select-none cursor-pointer">
              <input
                v-model="openAfterImport"
                type="checkbox"
                data-testid="import-open-after-checkbox"
                class="rounded border-border accent-action"
              />
              <span>导入成功后立即打开工作台</span>
            </label>
          </template>

          <div
            v-if="errorMessage"
            class="flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
            role="alert"
            data-testid="import-project-error"
          >
            <AlertCircle class="mt-0.5 size-3.5 shrink-0 text-ng" />
            <span>{{ errorMessage }}</span>
          </div>

          <div class="flex items-center justify-end gap-2 border-t border-[var(--cv-hairline)] pt-4">
            <UiButton
              type="button"
              variant="secondary"
              size="sm"
              class="rounded-full px-4"
              :disabled="submitting"
              data-testid="import-cancel-btn"
              @click="handleOpenChange(false)"
            >
              取消
            </UiButton>
            <UiButton
              type="submit"
              variant="primary"
              size="sm"
              class="rounded-full px-4"
              :disabled="!parsedImport || submitting"
              data-testid="import-submit-btn"
            >
              <Loader2 v-if="submitting" class="size-3.5 animate-spin" />
              <CheckCircle2 v-else class="size-3.5" />
              <span>{{ submitting ? '导入中...' : '确认导入' }}</span>
            </UiButton>
          </div>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
