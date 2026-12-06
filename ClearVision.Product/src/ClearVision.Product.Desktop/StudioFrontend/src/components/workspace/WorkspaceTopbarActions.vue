<script setup lang="ts">
import { inject, ref } from 'vue';
import {
  Save,
  Maximize2,
  RefreshCw,
  Play,
  Download,
  Variable,
  ShieldCheck,
  LayoutTemplate,
  Package,
} from 'lucide-vue-next';
import { STUDIO_TOPBAR_ACTIONS_SELECTOR, STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import UiButton from '@/components/ui/UiButton.vue';

defineProps<{
  hasProject: boolean;
  hasSelectedNode: boolean;
  dirty: boolean;
  saving: boolean;
  loadingProject: boolean;
  exportingDraft: boolean;
  previewLoading: boolean;
  canPreview: boolean;
  isReadOnly: boolean;
  isAdmin: boolean;
}>();

const emit = defineEmits<{
  'open-template-library': [];
  'open-global-variables': [];
  'open-final-decision': [];
  'fit-canvas': [];
  'export-json': [];
  'open-runtime-package-export': [];
  reload: [];
  preview: [];
  save: [];
}>();

const topbarActionsReady = inject(STUDIO_TOPBAR_READY_KEY, ref(false));
</script>

<template>
  <Teleport v-if="topbarActionsReady" :to="STUDIO_TOPBAR_ACTIONS_SELECTOR">
    <UiButton
      variant="ghost"
      size="xs"
      :disabled="!hasProject"
      title="打开流程模板库（套用模板或保存当前流程为模板）"
      data-testid="btn-open-template-library"
      @click="emit('open-template-library')"
    >
      <LayoutTemplate class="size-3.5 shrink-0" />
      <span class="hidden 2xl:inline">模板库</span>
    </UiButton>
    <UiButton
      variant="ghost"
      size="xs"
      :disabled="!hasProject"
      title="管理工程全局变量与算子绑定"
      data-testid="btn-open-global-variables"
      @click="emit('open-global-variables')"
    >
      <Variable class="size-3.5 shrink-0" />
      <span class="hidden 2xl:inline">全局变量</span>
    </UiButton>
    <UiButton
      variant="ghost"
      size="xs"
      :disabled="!hasProject"
      title="配置工程最终 OK/NG 判定来源"
      data-testid="btn-open-final-decision"
      @click="emit('open-final-decision')"
    >
      <ShieldCheck class="size-3.5 shrink-0" />
      <span class="hidden 2xl:inline">最终判定</span>
    </UiButton>
    <UiButton
      variant="ghost"
      size="xs"
      title="适应画布视口"
      data-testid="btn-fit-canvas"
      @click="emit('fit-canvas')"
    >
      <Maximize2 class="size-3.5 shrink-0" />
      <span class="hidden 2xl:inline">适应视口</span>
    </UiButton>
    <UiButton
      variant="ghost"
      size="xs"
      :disabled="!hasProject || exportingDraft"
      :title="dirty ? '导出当前工作台草稿 JSON（包含未保存修改）' : '导出当前工程 JSON'"
      data-testid="btn-export-draft-json"
      @click="emit('export-json')"
    >
      <Download class="size-3.5 shrink-0" />
      <span class="hidden 2xl:inline">{{ dirty ? '导出草稿' : '导出' }}</span>
    </UiButton>
    <UiButton
      v-if="isAdmin"
      variant="ghost"
      size="xs"
      :disabled="!hasProject"
      title="导出工站运行包"
      data-testid="btn-open-runtime-package-export"
      @click="emit('open-runtime-package-export')"
    >
      <Package class="size-3.5 shrink-0" />
      <span class="hidden 2xl:inline">导出运行包</span>
    </UiButton>
    <UiButton
      variant="secondary"
      size="xs"
      :disabled="loadingProject"
      title="从服务端重新加载最新权威工程"
      data-testid="btn-reload-project"
      @click="emit('reload')"
    >
      <RefreshCw class="size-3.5 shrink-0" :class="loadingProject && 'animate-spin'" />
      <span class="hidden xl:inline">重载</span>
    </UiButton>
    <UiButton
      variant="secondary"
      size="xs"
      :disabled="!canPreview || !hasSelectedNode || previewLoading"
      :title="!canPreview ? '只读浏览模式：节点预览需要工程师或管理员权限' : '预览当前选中节点'"
      data-testid="btn-topbar-preview"
      @click="emit('preview')"
    >
      <Play class="size-3.5 shrink-0 text-action" />
      <span class="hidden lg:inline">预览</span>
    </UiButton>
    <UiButton
      variant="primary"
      size="xs"
      :disabled="isReadOnly || saving || !hasProject"
      :title="isReadOnly ? '只读模式：保存工程需要工程师或管理员权限' : '保存工程 (Ctrl+S)'"
      data-testid="btn-save-project"
      @click="emit('save')"
    >
      <Save class="size-3.5 shrink-0" />
      <span>{{ saving ? '保存中...' : '保存' }}</span>
    </UiButton>
  </Teleport>
</template>
