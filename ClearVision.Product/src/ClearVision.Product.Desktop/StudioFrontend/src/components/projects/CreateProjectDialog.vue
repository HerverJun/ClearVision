<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue';
import {
  DialogRoot,
  DialogPortal,
  DialogOverlay,
  DialogContent,
  DialogTitle,
  DialogDescription,
} from 'reka-ui';
import { FolderPlus, Sparkles, Layers, BookOpen, Loader2, X, AlertCircle, Check } from 'lucide-vue-next';
import { useProjectsStore } from '@/stores/projects';
import { describeApiError, isDuplicateProjectNameError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import type { ProjectDetail } from '@/types/studio';

type CreateMode = 'standard' | 'demo-full' | 'demo-simple';

const props = defineProps<{
  open: boolean;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  created: [payload: { project: ProjectDetail; openAfterCreate: boolean }];
  'open-guide': [];
}>();

const projectsStore = useProjectsStore();

const mode = ref<CreateMode>('standard');
const name = ref('');
const nameInputRef = ref<HTMLInputElement | null>(null);
const description = ref('');
const openAfterCreate = ref(true);
const submitting = ref(false);
const errorMessage = ref('');

const isStandard = computed(() => mode.value === 'standard');

const submitLabel = computed(() => {
  if (submitting.value) return '创建中...';
  if (mode.value === 'demo-full') return '创建完整示例';
  if (mode.value === 'demo-simple') return '创建简化示例';
  return '创建工程';
});

watch(
  () => props.open,
  (isOpen) => {
    if (isOpen) {
      mode.value = 'standard';
      name.value = '';
      description.value = '';
      openAfterCreate.value = true;
      submitting.value = false;
      errorMessage.value = '';
    }
  }
);

watch(mode, () => {
  errorMessage.value = '';
});

function handleOpenChange(nextOpen: boolean): void {
  if (submitting.value && !nextOpen) return;
  emit('update:open', nextOpen);
}

async function handleSubmit(): Promise<void> {
  if (submitting.value) return;
  errorMessage.value = '';

  if (isStandard.value) {
    const trimmedName = name.value.trim();
    if (!trimmedName) {
      errorMessage.value = '请输入工程名称';
      return;
    }
    if (trimmedName.length > 200) {
      errorMessage.value = '工程名称不能超过 200 个字符';
      return;
    }
    if (description.value.trim().length > 1000) {
      errorMessage.value = '工程描述不能超过 1000 个字符';
      return;
    }
  }

  submitting.value = true;
  try {
    const project =
      mode.value === 'demo-full'
        ? await projectsStore.createDemoProject('full')
        : mode.value === 'demo-simple'
          ? await projectsStore.createDemoProject('simple')
          : await projectsStore.createProject({
              name: name.value.trim(),
              description: description.value.trim(),
            });

    pushToast(`已创建工程“${project.name}”`, 'success');
    emit('update:open', false);
    emit('created', {
      project,
      openAfterCreate: openAfterCreate.value,
    });
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    if (isDuplicateProjectNameError(err)) {
      if (mode.value === 'demo-full' || mode.value === 'demo-simple') {
        const demoName = mode.value === 'demo-full' ? 'PCB缺陷检测演示' : '简单检测演示';
        errorMessage.value = `已存在同名内置示例工程「${demoName}」，请先在工程列表中打开、重命名或删除该工程后再创建。`;
      } else {
        errorMessage.value = describeApiError(err, '创建工程失败');
        void nextTick(() => {
          nameInputRef.value?.focus();
          nameInputRef.value?.select();
        });
      }
    } else {
      errorMessage.value = describeApiError(err, '创建工程失败');
    }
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
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] max-h-[88vh] w-[min(500px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 overflow-y-auto rounded-[var(--cv-radius-sheet)] border p-6 focus:outline-none"
        data-testid="create-project-dialog"
      >
        <div class="flex items-start justify-between gap-3">
          <div class="flex items-center gap-3">
            <div class="grid size-10 shrink-0 place-items-center rounded-[12px] bg-action-soft text-action">
              <FolderPlus class="size-5" />
            </div>
            <div>
              <DialogTitle class="text-[16px] font-semibold tracking-[-0.015em] text-fg">新建工程</DialogTitle>
              <DialogDescription class="mt-0.5 text-[12.5px] text-fg-muted">
                创建空白标准工程，或一键生成内置示例工程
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

        <form class="mt-5 grid gap-4" novalidate data-testid="create-project-form" @submit.prevent="handleSubmit">
          <!-- Mode Selector (Only real backend-backed options, zero dead Blob demo) -->
          <div class="grid gap-2">
            <span class="text-xs font-medium text-fg-muted">创建方式</span>
            <div class="grid gap-2">
              <label
                class="relative flex items-start gap-3 rounded-[14px] px-3.5 py-3 text-xs cursor-pointer transition-all"
                :class="
                  mode === 'standard'
                    ? 'bg-action-soft/80 text-fg ring-[1.5px] ring-action/65'
                    : 'bg-toolbar/65 text-fg-muted hover:bg-surface-2/80'
                "
              >
                <input
                  v-model="mode"
                  type="radio"
                  value="standard"
                  name="create-project-mode"
                  data-testid="create-mode-standard"
                  class="absolute inset-0 z-10 h-full w-full cursor-pointer opacity-0"
                />
                <span
                  class="mt-0.5 grid size-8.5 shrink-0 place-items-center rounded-[10px] transition-colors"
                  :class="mode === 'standard' ? 'bg-action text-action-fg' : 'bg-action-soft text-action'"
                >
                  <FolderPlus class="size-4" />
                </span>
                <div class="min-w-0 flex-1">
                  <div class="text-[13px] font-semibold text-fg">标准空白工程</div>
                  <div class="mt-0.5 text-xs leading-relaxed text-fg-muted">自定义工程名称与描述，从空白流程画布开始搭建</div>
                </div>
                <span
                  class="mt-0.5 grid size-5 shrink-0 place-items-center rounded-full transition-colors"
                  :class="mode === 'standard' ? 'bg-action text-action-fg' : 'border border-border-strong bg-surface'"
                  aria-hidden="true"
                >
                  <Check v-if="mode === 'standard'" class="size-3" :stroke-width="2.6" />
                </span>
              </label>

              <label
                class="relative flex items-start gap-3 rounded-[14px] px-3.5 py-3 text-xs cursor-pointer transition-all"
                :class="
                  mode === 'demo-full'
                    ? 'bg-action-soft/80 text-fg ring-[1.5px] ring-action/65'
                    : 'bg-toolbar/65 text-fg-muted hover:bg-surface-2/80'
                "
              >
                <input
                  v-model="mode"
                  type="radio"
                  value="demo-full"
                  name="create-project-mode"
                  data-testid="create-mode-demo-full"
                  class="absolute inset-0 z-10 h-full w-full cursor-pointer opacity-0"
                />
                <span
                  class="mt-0.5 grid size-8.5 shrink-0 place-items-center rounded-[10px] transition-colors"
                  :class="mode === 'demo-full' ? 'bg-action text-action-fg' : 'bg-info-soft text-info-soft-fg'"
                >
                  <Sparkles class="size-4" />
                </span>
                <div class="min-w-0 flex-1">
                  <div class="text-[13px] font-semibold text-fg">完整示例工程（PCB 缺陷检测演示）</div>
                  <div class="mt-0.5 text-xs leading-relaxed text-fg-muted">
                    含 7 个算子与 6 条连线（图像采集 → 高斯滤波 → 边缘检测 → 阈值 → 轮廓查找 → 结果输出 / 结果判定）
                  </div>
                </div>
                <span
                  class="mt-0.5 grid size-5 shrink-0 place-items-center rounded-full transition-colors"
                  :class="mode === 'demo-full' ? 'bg-action text-action-fg' : 'border border-border-strong bg-surface'"
                  aria-hidden="true"
                >
                  <Check v-if="mode === 'demo-full'" class="size-3" :stroke-width="2.6" />
                </span>
              </label>

              <label
                class="relative flex items-start gap-3 rounded-[14px] px-3.5 py-3 text-xs cursor-pointer transition-all"
                :class="
                  mode === 'demo-simple'
                    ? 'bg-action-soft/80 text-fg ring-[1.5px] ring-action/65'
                    : 'bg-toolbar/65 text-fg-muted hover:bg-surface-2/80'
                "
              >
                <input
                  v-model="mode"
                  type="radio"
                  value="demo-simple"
                  name="create-project-mode"
                  data-testid="create-mode-demo-simple"
                  class="absolute inset-0 z-10 h-full w-full cursor-pointer opacity-0"
                />
                <span
                  class="mt-0.5 grid size-8.5 shrink-0 place-items-center rounded-[10px] transition-colors"
                  :class="mode === 'demo-simple' ? 'bg-action text-action-fg' : 'bg-ok-soft text-ok-soft-fg'"
                >
                  <Layers class="size-4" />
                </span>
                <div class="min-w-0 flex-1">
                  <div class="text-[13px] font-semibold text-fg">简化示例工程（简单检测演示）</div>
                  <div class="mt-0.5 text-xs leading-relaxed text-fg-muted">
                    最简 3 算子 2 连线示例（图像采集 → 结果输出 → 结果判定），含默认最终判定配置
                  </div>
                </div>
                <span
                  class="mt-0.5 grid size-5 shrink-0 place-items-center rounded-full transition-colors"
                  :class="mode === 'demo-simple' ? 'bg-action text-action-fg' : 'border border-border-strong bg-surface'"
                  aria-hidden="true"
                >
                  <Check v-if="mode === 'demo-simple'" class="size-3" :stroke-width="2.6" />
                </span>
              </label>
            </div>
          </div>

          <!-- Standard Project Inputs -->
          <template v-if="isStandard">
            <div class="group grid gap-1.5">
              <div class="flex items-baseline justify-between gap-2">
                <label for="create-project-name" class="text-xs font-medium text-fg-muted group-focus-within:text-action">
                  工程名称 <span class="text-ng">*</span>
                </label>
                <span class="font-mono text-xs text-fg-subtle">{{ name.trim().length }}/200</span>
              </div>
              <input
                id="create-project-name"
                ref="nameInputRef"
                v-model="name"
                type="text"
                maxlength="200"
                autocomplete="off"
                placeholder="例如：焊点缺陷检测_工位1"
                data-testid="create-project-name-input"
                class="h-9.5 w-full rounded-[10px] border border-border bg-surface px-3 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
              />
            </div>

            <div class="group grid gap-1.5">
              <div class="flex items-baseline justify-between gap-2">
                <label for="create-project-desc" class="text-xs font-medium text-fg-muted group-focus-within:text-action">
                  工程描述
                </label>
                <span class="font-mono text-xs text-fg-subtle">{{ description.trim().length }}/1000</span>
              </div>
              <textarea
                id="create-project-desc"
                v-model="description"
                rows="2"
                maxlength="1000"
                placeholder="可选：说明产线、检测目标或相机工位信息"
                data-testid="create-project-desc-input"
                class="w-full resize-none rounded-[10px] border border-border bg-surface px-3 py-2 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
              />
            </div>
          </template>

          <label class="inline-flex items-center gap-2 text-[12.5px] text-fg-muted select-none cursor-pointer">
            <input
              v-model="openAfterCreate"
              type="checkbox"
              data-testid="create-open-after-checkbox"
              class="rounded border-border accent-action"
            />
            <span>创建成功后立即进入流程工作台</span>
          </label>

          <div
            v-if="errorMessage"
            class="flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
            role="alert"
            data-testid="create-project-error"
          >
            <AlertCircle class="mt-0.5 size-3.5 shrink-0 text-ng" />
            <span>{{ errorMessage }}</span>
          </div>

          <div class="flex items-center justify-between gap-2 border-t border-[var(--cv-hairline)] pt-4">
            <UiButton
              type="button"
              variant="ghost"
              size="sm"
              class="rounded-full px-3"
              :disabled="submitting"
              data-testid="create-open-demo-guide-btn"
              @click="emit('open-guide')"
            >
              <BookOpen class="size-3.5" />
              <span>演示引导</span>
            </UiButton>

            <div class="flex items-center gap-2">
              <UiButton
                type="button"
                variant="secondary"
                size="sm"
                class="rounded-full px-4"
                :disabled="submitting"
                data-testid="create-project-cancel-btn"
                @click="handleOpenChange(false)"
              >
                取消
              </UiButton>
              <UiButton
                type="submit"
                variant="primary"
                size="sm"
                class="rounded-full px-4"
                :disabled="submitting"
                data-testid="create-project-submit-btn"
              >
                <Loader2 v-if="submitting" class="size-3.5 animate-spin" />
                <span>{{ submitLabel }}</span>
              </UiButton>
            </div>
          </div>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
