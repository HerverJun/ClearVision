<script setup lang="ts">
import { ArrowUpRight, BookOpen, FolderPlus, LayoutTemplate, RefreshCw, Sparkles, Upload } from 'lucide-vue-next';
import ClearVisionLogo from '@/components/ui/ClearVisionLogo.vue';
import UiButton from '@/components/ui/UiButton.vue';

defineProps<{
  canEdit: boolean;
  loading: boolean;
  loadError: string;
}>();

const emit = defineEmits<{
  'create-project': [];
  'goto-ai': [];
  'open-template': [];
  'import-project': [];
  'open-guide': [];
  refresh: [];
}>();
</script>

<template>
  <div
    class="cv-optical-stage relative flex h-full w-full flex-col overflow-y-auto px-5 py-6"
    data-testid="projects-empty-state"
  >
    <!-- Shared ClearVision Optical Aura + Reticle Grid -->
    <div aria-hidden="true" class="pointer-events-none absolute inset-0 overflow-hidden">
      <div class="cv-optical-aura absolute -inset-12" />
      <div class="cv-optical-grid absolute inset-0" />
    </div>

    <div
      v-if="loadError"
      class="relative z-10 mx-auto mb-4 w-full max-w-[680px] rounded-lg border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      data-testid="projects-load-error"
    >
      {{ loadError }}
    </div>

    <div class="cv-ai-step-enter relative z-10 mx-auto my-auto flex w-full max-w-[680px] flex-col items-center py-6 text-center">
      <div class="mb-4 grid size-13 place-items-center rounded-2xl border border-border/75 bg-surface/85 cv-shadow-card backdrop-blur-sm">
        <ClearVisionLogo class="size-8" />
      </div>

      <h1 class="cv-ai-hero-title text-[26px] text-fg sm:text-[32px]">
        开始你的视觉检测工程
      </h1>
      <p class="mt-2.5 max-w-lg text-[13.5px] leading-relaxed text-fg-muted">
        {{
          canEdit
            ? '手动新建流程工程，或直接用 AI 助手从样本图自动搭建、试跑与调参。'
            : '当前为只读账号，待工程师或管理员创建工程后刷新即可打开查看。'
        }}
      </p>

      <!-- Dual Primary Entry Cards -->
      <div class="mt-7 grid w-full grid-cols-1 gap-3.5 sm:grid-cols-2">
        <button
          type="button"
          :disabled="!canEdit"
          :title="canEdit ? '新建标准工程或示例工程' : '只读模式：新建工程需要工程师或管理员权限'"
          data-testid="btn-create-project"
          class="cv-ai-prompt-card group flex min-w-0 cursor-pointer items-start gap-3.5 rounded-2xl p-4 text-left focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30 disabled:cursor-not-allowed disabled:opacity-50"
          @click="emit('create-project')"
        >
          <span class="mt-0.5 grid size-10 shrink-0 place-items-center rounded-xl bg-action-soft text-action transition-transform duration-150 ease-out group-hover:scale-[1.04]">
            <FolderPlus class="size-5" :stroke-width="1.8" />
          </span>
          <span class="min-w-0 flex-1">
            <span class="flex items-center justify-between gap-2">
              <span class="text-[15px] font-semibold text-fg">新建工程</span>
              <ArrowUpRight class="size-4 shrink-0 text-fg-subtle opacity-0 transition-all duration-150 group-hover:translate-x-0.5 group-hover:-translate-y-0.5 group-hover:text-action group-hover:opacity-100" />
            </span>
            <span class="mt-1 block text-xs leading-relaxed text-fg-muted">
              创建空白流程，或从内置示例工程快速上手
            </span>
          </span>
        </button>

        <button
          type="button"
          :disabled="!canEdit"
          :title="canEdit ? '前往 AI 助手上传样本图并自动设计流程' : '只读模式：AI 设计流程需要工程师或管理员权限'"
          data-testid="btn-empty-goto-ai"
          class="cv-ai-prompt-card group flex min-w-0 cursor-pointer items-start gap-3.5 rounded-2xl p-4 text-left focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-info/35 disabled:cursor-not-allowed disabled:opacity-50"
          @click="emit('goto-ai')"
        >
          <span class="mt-0.5 grid size-10 shrink-0 place-items-center rounded-xl bg-info-soft text-info-soft-fg transition-transform duration-150 ease-out group-hover:scale-[1.04]">
            <Sparkles class="size-5" :stroke-width="1.8" />
          </span>
          <span class="min-w-0 flex-1">
            <span class="flex items-center justify-between gap-2">
              <span class="text-[15px] font-semibold text-fg">用 AI 从样本图设计</span>
              <ArrowUpRight class="size-4 shrink-0 text-fg-subtle opacity-0 transition-all duration-150 group-hover:translate-x-0.5 group-hover:-translate-y-0.5 group-hover:text-info-soft-fg group-hover:opacity-100" />
            </span>
            <span class="mt-1 block text-xs leading-relaxed text-fg-muted">
              上传样本图，自动搭链试跑并调参
            </span>
          </span>
        </button>
      </div>

      <!-- Quiet Secondary Actions -->
      <div class="mt-6 flex flex-wrap items-center justify-center gap-2">
        <UiButton
          variant="ghost"
          size="xs"
          :disabled="!canEdit"
          :title="canEdit ? '从内置或自定义流程模板创建工程' : '只读模式：从模板新建需要工程师或管理员权限'"
          data-testid="btn-create-from-template"
          class="rounded-full border border-border/70 bg-surface/65 backdrop-blur-sm"
          @click="emit('open-template')"
        >
          <LayoutTemplate class="size-3.5" />
          <span>从模板新建</span>
        </UiButton>
        <UiButton
          variant="ghost"
          size="xs"
          :disabled="!canEdit"
          :title="canEdit ? '从 .cvproj.json / .json 导入为新工程' : '只读模式：导入工程需要工程师或管理员权限'"
          data-testid="btn-import-project"
          class="rounded-full border border-border/70 bg-surface/65 backdrop-blur-sm"
          @click="emit('import-project')"
        >
          <Upload class="size-3.5" />
          <span>导入 JSON</span>
        </UiButton>
        <UiButton
          variant="ghost"
          size="xs"
          title="查看示例工程演示引导（只读）"
          data-testid="btn-demo-guide"
          class="rounded-full border border-border/70 bg-surface/65 backdrop-blur-sm"
          @click="emit('open-guide')"
        >
          <BookOpen class="size-3.5" />
          <span>演示引导</span>
        </UiButton>
        <UiButton
          variant="ghost"
          size="xs"
          :disabled="loading"
          data-testid="btn-refresh-projects"
          class="rounded-full border border-border/70 bg-surface/65 backdrop-blur-sm"
          @click="emit('refresh')"
        >
          <RefreshCw class="size-3.5" :class="loading && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>
      </div>
    </div>
  </div>
</template>
