<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import {
  DialogRoot,
  DialogPortal,
  DialogOverlay,
  DialogContent,
  DialogTitle,
  DialogDescription,
} from 'reka-ui';
import {
  LayoutTemplate,
  Search,
  RefreshCw,
  Loader2,
  X,
  AlertCircle,
  Save,
  CheckCircle2,
  Layers,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { apiClient, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import {
  convertTemplateToCanvasFlow,
  createTemplate,
  estimateTemplateOperatorCount,
  getTemplate,
  isCustomTemplate,
  listTemplates,
  updateTemplate,
  type FlowTemplateDto,
} from '@/lib/templateFlowConverter';
import UiButton from '@/components/ui/UiButton.vue';
import type { OperatorMetadata, ProjectDetail, ProjectFlowData } from '@/types/studio';

const props = withDefaults(
  defineProps<{
    open: boolean;
    mode?: 'create-project' | 'workspace';
    currentFlowProvider?: () => ProjectFlowData | null;
    currentFlow?: ProjectFlowData | null;
    activeTemplateId?: string | null;
    operatorMetadata?: Map<string, OperatorMetadata> | OperatorMetadata[];
  }>(),
  { mode: 'workspace', currentFlow: null, activeTemplateId: null }
);

const emit = defineEmits<{
  'update:open': [value: boolean];
  created: [detail: ProjectDetail];
  'apply-flow': [payload: { template: FlowTemplateDto; flow: ProjectFlowData }];
  saved: [template: FlowTemplateDto];
}>();

const auth = useAuthStore();
const projectsStore = useProjectsStore();

const canEdit = computed(() => !auth.isAuthenticated || auth.canEditProject);
const isCreateMode = computed(() => props.mode === 'create-project');

const activeTab = ref<'browse' | 'save'>('browse');
const templates = ref<FlowTemplateDto[]>([]);
const cachedOperators = ref<OperatorMetadata[]>([]);
const loading = ref(false);
const submitting = ref(false);
const errorMessage = ref('');

const keyword = ref('');
const selectedIndustry = ref('');
const selectedTag = ref('');
const selectedTemplateId = ref<string | null>(null);

const projectName = ref('');
const projectDescription = ref('');
const projectNameTouched = ref(false);

const saveMode = ref<'create' | 'update'>('create');
const updateTargetId = ref('');
const tplName = ref('');
const tplDescription = ref('');
const tplIndustry = ref('');
const tplTagsInput = ref('');

const industries = computed(() =>
  Array.from(new Set(templates.value.map((t) => t.industry).filter(Boolean))).sort((a, b) =>
    a.localeCompare(b, 'zh-CN')
  )
);
const allTags = computed(() =>
  Array.from(new Set(templates.value.flatMap((t) => t.tags ?? []).filter(Boolean))).sort((a, b) =>
    a.localeCompare(b, 'zh-CN')
  )
);
const filteredTemplates = computed(() => {
  const q = keyword.value.trim().toLowerCase();
  return templates.value.filter((t) => {
    const matchQ =
      !q ||
      (t.name ?? '').toLowerCase().includes(q) ||
      (t.description ?? '').toLowerCase().includes(q) ||
      (t.tags ?? []).some((tag) => tag.toLowerCase().includes(q));
    return (
      matchQ &&
      (!selectedIndustry.value || t.industry === selectedIndustry.value) &&
      (!selectedTag.value || (t.tags ?? []).includes(selectedTag.value))
    );
  });
});
const selectedTemplate = computed(
  () => templates.value.find((t) => t.id === selectedTemplateId.value) ?? null
);
const customTemplates = computed(() => templates.value.filter((t) => isCustomTemplate(t)));
const resolvedOperatorMetadata = computed(() => props.operatorMetadata ?? cachedOperators.value);

function parseTags(raw: string): string[] {
  return Array.from(new Set(raw.split(/[,，]/).map((s) => s.trim()).filter(Boolean)));
}

function selectTemplate(template: FlowTemplateDto): void {
  selectedTemplateId.value = template.id;
  errorMessage.value = '';
  if (isCreateMode.value && !projectNameTouched.value) {
    projectName.value = template.name;
    projectDescription.value = template.description ?? '';
  }
}

function fillSaveForm(template: FlowTemplateDto | null): void {
  tplName.value = template?.name ?? '';
  tplDescription.value = template?.description ?? '';
  tplIndustry.value = template?.industry ?? '';
  tplTagsInput.value = (template?.tags ?? []).join(', ');
}

function switchToSaveTab(): void {
  activeTab.value = 'save';
  errorMessage.value = '';
  const preferred =
    customTemplates.value.find((t) => t.id === selectedTemplateId.value) ??
    customTemplates.value.find((t) => t.id === props.activeTemplateId) ??
    customTemplates.value[0] ??
    null;
  saveMode.value = 'create';
  updateTargetId.value = preferred?.id ?? '';
  if (!tplName.value.trim()) {
    tplName.value = `自定义模板-${new Date().toISOString().slice(0, 10)}`;
  }
}

watch(saveMode, (next) => {
  errorMessage.value = '';
  if (next === 'update') {
    const target =
      customTemplates.value.find((t) => t.id === updateTargetId.value) ??
      customTemplates.value[0] ??
      null;
    updateTargetId.value = target?.id ?? '';
    fillSaveForm(target);
  } else if (!tplName.value.trim()) {
    tplName.value = `自定义模板-${new Date().toISOString().slice(0, 10)}`;
  }
});

watch(updateTargetId, (id) => {
  if (saveMode.value === 'update') {
    fillSaveForm(customTemplates.value.find((t) => t.id === id) ?? null);
  }
});

async function loadData(): Promise<void> {
  loading.value = true;
  errorMessage.value = '';
  try {
    const needsOps = !props.operatorMetadata && cachedOperators.value.length === 0;
    const [tplList, ops] = await Promise.all([
      listTemplates(),
      needsOps
        ? apiClient.get<OperatorMetadata[]>('/operators/library').catch(() => [])
        : Promise.resolve(null),
    ]);
    templates.value = tplList;
    if (Array.isArray(ops)) cachedOperators.value = ops;
    if (selectedTemplateId.value && !tplList.some((t) => t.id === selectedTemplateId.value)) {
      selectedTemplateId.value = null;
    }
    if (!selectedTemplateId.value && tplList.length > 0) {
      selectTemplate(tplList[0]!);
    }
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    errorMessage.value = describeApiError(err, '加载流程模板列表失败');
  } finally {
    loading.value = false;
  }
}

watch(
  () => props.open,
  (isOpen) => {
    if (!isOpen) return;
    activeTab.value = 'browse';
    errorMessage.value = '';
    keyword.value = '';
    selectedIndustry.value = '';
    selectedTag.value = '';
    selectedTemplateId.value = props.activeTemplateId ?? null;
    projectName.value = '';
    projectDescription.value = '';
    projectNameTouched.value = false;
    saveMode.value = 'create';
    fillSaveForm(null);
    submitting.value = false;
    void loadData();
  },
  { immediate: true }
);

function handleOpenChange(nextOpen: boolean): void {
  if (submitting.value && !nextOpen) return;
  emit('update:open', nextOpen);
}

async function resolveSelectedFlow(): Promise<{ template: FlowTemplateDto; flow: ProjectFlowData }> {
  const current = selectedTemplate.value;
  if (!current) throw new Error('请先选择一个流程模板');
  const full = current.flowJson ? current : await getTemplate(current.id);
  if (!full?.flowJson) throw new Error('模板内容为空，无法使用');
  return { template: full, flow: convertTemplateToCanvasFlow(full, resolvedOperatorMetadata.value) };
}

async function handleCreateProjectFromTemplate(): Promise<void> {
  if (submitting.value) return;
  errorMessage.value = '';
  const trimmedName = projectName.value.trim();
  if (!trimmedName) {
    errorMessage.value = '请输入工程名称';
    return;
  }
  submitting.value = true;
  try {
    const { flow } = await resolveSelectedFlow();
    const detail = await projectsStore.createProject({
      name: trimmedName,
      description: projectDescription.value.trim(),
      flow,
    });
    pushToast(`已从模板创建工程“${detail.name}”`, 'success');
    emit('update:open', false);
    emit('created', detail);
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    errorMessage.value = describeApiError(err, '从模板创建工程失败');
  } finally {
    submitting.value = false;
  }
}

async function handleApplyTemplate(): Promise<void> {
  if (submitting.value) return;
  errorMessage.value = '';
  submitting.value = true;
  try {
    emit('apply-flow', await resolveSelectedFlow());
    emit('update:open', false);
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    errorMessage.value = describeApiError(err, '套用模板失败');
  } finally {
    submitting.value = false;
  }
}

async function handleSaveTemplate(): Promise<void> {
  if (submitting.value) return;
  errorMessage.value = '';
  const trimmedName = tplName.value.trim();
  if (!trimmedName) {
    errorMessage.value = '请输入模板名称';
    return;
  }
  const flowData = props.currentFlowProvider ? props.currentFlowProvider() : props.currentFlow;
  if (!flowData || !Array.isArray(flowData.operators) || flowData.operators.length === 0) {
    errorMessage.value = '当前流程为空，无法保存模板';
    return;
  }
  if (saveMode.value === 'update' && !updateTargetId.value) {
    errorMessage.value = '请选择要更新的自定义模板';
    return;
  }

  submitting.value = true;
  try {
    const payload = {
      name: trimmedName,
      description: tplDescription.value.trim(),
      industry: tplIndustry.value.trim(),
      tags: parseTags(tplTagsInput.value),
      flowData,
    };
    const saved =
      saveMode.value === 'update'
        ? await updateTemplate(updateTargetId.value, payload)
        : await createTemplate(payload);
    pushToast(saveMode.value === 'update' ? `模板“${saved.name}”已更新` : `已另存为模板“${saved.name}”`, 'success');
    selectedTemplateId.value = saved.id;
    emit('saved', saved);
    activeTab.value = 'browse';
    await loadData();
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    errorMessage.value = describeApiError(err, saveMode.value === 'update' ? '更新模板失败' : '保存模板失败');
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
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] flex max-h-[86vh] w-[min(760px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-xl border focus:outline-none"
        data-testid="template-library-dialog"
      >
        <div class="flex shrink-0 items-start justify-between gap-3 border-b border-[var(--cv-hairline)] px-5 py-3.5">
          <div class="flex items-center gap-3">
            <div class="grid size-9 shrink-0 place-items-center rounded-xl border-0 bg-action-soft text-action">
              <LayoutTemplate class="size-4.5" />
            </div>
            <div>
              <DialogTitle class="text-sm font-semibold text-fg">
                {{ isCreateMode ? '从流程模板新建工程' : '流程模板库' }}
              </DialogTitle>
              <DialogDescription class="text-xs text-fg-subtle">
                {{ isCreateMode ? '选择模板并填写工程名称，一步创建含算子连线的新工程' : '套用模板到画布，或将当前流程另存/更新为模板' }}
              </DialogDescription>
            </div>
          </div>

          <div class="flex items-center gap-2">
            <div v-if="!isCreateMode" class="inline-flex h-8 items-center rounded-full bg-toolbar p-0.5 text-xs">
              <button
                type="button"
                data-testid="template-tab-browse"
                class="rounded-full px-2.5 py-1 transition-colors cursor-pointer"
                :class="activeTab === 'browse' ? 'bg-surface font-medium text-action cv-shadow-card dark:bg-white/14 dark:text-fg' : 'text-fg-muted hover:text-fg'"
                @click="activeTab = 'browse'"
              >选择模板</button>
              <button
                type="button"
                :disabled="!canEdit"
                :title="canEdit ? '将当前画布保存或更新为模板' : '只读模式：保存模板需要工程师或管理员权限'"
                data-testid="template-tab-save"
                class="rounded-full px-2.5 py-1 transition-colors cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
                :class="activeTab === 'save' ? 'bg-surface font-medium text-action cv-shadow-card dark:bg-white/14 dark:text-fg' : 'text-fg-muted hover:text-fg'"
                @click="switchToSaveTab"
              >保存/更新模板</button>
            </div>
            <button
              type="button"
              aria-label="关闭"
              :disabled="submitting"
              class="cv-modal-close-btn grid size-7 shrink-0 place-items-center rounded-full text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
              @click="handleOpenChange(false)"
            ><X class="size-4" /></button>
          </div>
        </div>

        <div
          v-if="errorMessage"
          class="mx-5 mt-3 flex shrink-0 items-start gap-2 rounded-xl border border-ng/30 bg-ng-soft px-3.5 py-2 text-xs text-ng-soft-fg"
          role="alert"
          data-testid="template-dialog-error"
        >
          <AlertCircle class="mt-0.5 size-3.5 shrink-0 text-ng" /><span>{{ errorMessage }}</span>
        </div>

        <template v-if="activeTab === 'browse'">
          <div class="flex shrink-0 flex-wrap items-center gap-2 border-b border-[var(--cv-hairline)] bg-toolbar/40 px-5 py-2.5">
            <div class="relative flex-1 min-w-[180px]">
              <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
              <input
                v-model="keyword"
                type="text"
                placeholder="搜索模板名称、描述或标签..."
                data-testid="template-search-input"
                class="h-8 w-full rounded-[10px] border border-transparent bg-surface pl-8 pr-2.5 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors"
              />
            </div>
            <select
              v-model="selectedIndustry"
              aria-label="行业筛选"
              data-testid="template-industry-select"
              class="cv-native-select appearance-none h-8 rounded-[10px] border border-transparent bg-surface pl-2.5 pr-8 text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors"
            >
              <option value="">全部行业</option>
              <option v-for="ind in industries" :key="ind" :value="ind">{{ ind }}</option>
            </select>
            <UiButton variant="secondary" size="xs" :disabled="loading" @click="loadData">
              <RefreshCw class="size-3" :class="loading && 'animate-spin'" />
              <span>刷新</span>
            </UiButton>
            <div v-if="allTags.length > 0" class="flex w-full flex-wrap items-center gap-1.5 pt-0.5">
              <button
                type="button"
                class="rounded-full border-0 px-2.5 py-0.5 text-xs font-medium transition-colors cursor-pointer"
                :class="!selectedTag ? 'bg-action-soft text-action-soft-fg' : 'bg-surface-2/75 text-fg-muted hover:bg-surface-2 hover:text-fg'"
                @click="selectedTag = ''"
              >全部标签</button>
              <button
                v-for="tag in allTags"
                :key="tag"
                type="button"
                class="rounded-full border-0 px-2.5 py-0.5 text-xs font-medium transition-colors cursor-pointer"
                :class="selectedTag === tag ? 'bg-action-soft text-action-soft-fg' : 'bg-surface-2/75 text-fg-muted hover:bg-surface-2 hover:text-fg'"
                @click="selectedTag = selectedTag === tag ? '' : tag"
              >{{ tag }}</button>
            </div>
          </div>

          <div class="min-h-0 flex-1 overflow-y-auto px-5 py-3.5">
            <div v-if="loading && templates.length === 0" class="flex items-center justify-center gap-2 py-16 text-xs text-fg-subtle">
              <Loader2 class="size-4 animate-spin text-action" />
              <span>正在加载流程模板...</span>
            </div>
            <div v-else-if="filteredTemplates.length === 0" class="flex flex-col items-center justify-center py-14 text-center text-xs text-fg-subtle">
              <Layers class="mb-2 size-6 opacity-50" />
              <span>没有匹配的流程模板</span>
            </div>
            <div v-else class="grid grid-cols-1 gap-2.5 sm:grid-cols-2" data-testid="template-list-grid">
              <button
                v-for="tpl in filteredTemplates"
                :key="tpl.id"
                type="button"
                :data-testid="`template-card-${tpl.id}`"
                class="flex min-w-0 flex-col justify-between overflow-hidden rounded-xl border p-3.5 text-left transition-all cursor-pointer"
                :class="selectedTemplateId === tpl.id ? 'border-action/65 bg-action-soft/45 ring-2 ring-action/15' : 'border-[var(--cv-hairline)] bg-surface hover:border-border-strong/70 hover:cv-shadow-card'"
                @click="selectTemplate(tpl)"
              >
                <div class="min-w-0">
                  <div class="flex min-w-0 items-start justify-between gap-2">
                    <span class="min-w-0 truncate text-xs font-semibold text-fg" :title="tpl.name">{{ tpl.name }}</span>
                    <div class="flex shrink-0 items-center gap-1">
                      <span v-if="isCustomTemplate(tpl)" class="rounded-full border-0 bg-action-soft px-2 py-0.25 text-[11px] font-medium text-action-soft-fg">自定义</span>
                      <span class="rounded-full border-0 bg-toolbar px-2 py-0.25 text-[11px] text-fg-muted">{{ tpl.industry || '通用' }}</span>
                    </div>
                  </div>
                  <p class="mt-1 line-clamp-2 text-xs leading-relaxed text-fg-muted">{{ tpl.description || '暂无模板描述' }}</p>
                </div>
                <div class="mt-2.5 flex flex-wrap items-center justify-between gap-1.5 border-t border-[var(--cv-hairline)] pt-2 text-xs text-fg-subtle">
                  <span class="font-mono">{{ estimateTemplateOperatorCount(tpl.flowJson) }} 个算子</span>
                  <div class="flex flex-wrap gap-1">
                    <span v-for="tag in (tpl.tags ?? []).slice(0, 3)" :key="tag" class="rounded-full bg-toolbar px-2 py-0.25 text-[11px] text-fg-muted">{{ tag }}</span>
                  </div>
                </div>
              </button>
            </div>
          </div>

          <form
            v-if="isCreateMode"
            class="shrink-0 grid gap-2.5 border-t border-[var(--cv-hairline)] bg-toolbar/40 px-5 py-3.5"
            novalidate
            data-testid="template-create-project-form"
            @submit.prevent="handleCreateProjectFromTemplate"
          >
            <div class="grid gap-2.5 sm:grid-cols-2">
              <div class="grid gap-1">
                <label for="tpl-project-name" class="text-xs font-medium text-fg-muted">工程名称 <span class="text-ng">*</span></label>
                <input
                  id="tpl-project-name"
                  v-model="projectName"
                  type="text"
                  maxlength="200"
                  placeholder="请输入新工程名称"
                  data-testid="template-project-name-input"
                  class="h-8 w-full rounded-[10px] border border-transparent bg-surface px-2.5 text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors"
                  @input="projectNameTouched = true"
                />
              </div>
              <div class="grid gap-1">
                <label for="tpl-project-desc" class="text-xs font-medium text-fg-muted">工程描述</label>
                <input
                  id="tpl-project-desc"
                  v-model="projectDescription"
                  type="text"
                  maxlength="1000"
                  placeholder="可选描述"
                  data-testid="template-project-desc-input"
                  class="h-8 w-full rounded-[10px] border border-transparent bg-surface px-2.5 text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors"
                />
              </div>
            </div>
            <div class="flex items-center justify-end gap-2">
              <UiButton type="button" variant="secondary" size="sm" :disabled="submitting" @click="handleOpenChange(false)">取消</UiButton>
              <UiButton type="submit" variant="primary" size="sm" :disabled="!canEdit || !selectedTemplate || submitting" data-testid="template-create-submit-btn">
                <Loader2 v-if="submitting" class="size-3.5 animate-spin" />
                <CheckCircle2 v-else class="size-3.5" />
                <span>{{ submitting ? '创建中...' : '从模板创建工程' }}</span>
              </UiButton>
            </div>
          </form>

          <div v-else class="shrink-0 flex items-center justify-between gap-2 border-t border-[var(--cv-hairline)] bg-toolbar/40 px-5 py-3.5">
            <span class="truncate text-xs text-fg-subtle">{{ selectedTemplate ? `已选：${selectedTemplate.name}` : '请选择要套用的模板' }}</span>
            <div class="flex items-center gap-2">
              <UiButton type="button" variant="secondary" size="sm" :disabled="submitting" @click="handleOpenChange(false)">取消</UiButton>
              <UiButton type="button" variant="primary" size="sm" :disabled="!canEdit || !selectedTemplate || submitting" data-testid="template-apply-btn" @click="handleApplyTemplate">
                <Loader2 v-if="submitting" class="size-3.5 animate-spin" />
                <span>{{ submitting ? '套用中...' : '套用模板到画布' }}</span>
              </UiButton>
            </div>
          </div>
        </template>

        <form v-else class="flex-1 overflow-y-auto grid gap-3 px-5 py-4" novalidate data-testid="template-save-form" @submit.prevent="handleSaveTemplate">
          <div class="flex flex-wrap gap-2">
            <label class="flex flex-1 min-w-[180px] items-center gap-2 rounded-xl border px-3 py-2 text-xs cursor-pointer transition-colors" :class="saveMode === 'create' ? 'border-action/65 bg-action-soft/50 text-fg' : 'border-[var(--cv-hairline)] bg-toolbar/50 text-fg-muted'">
              <input v-model="saveMode" type="radio" value="create" data-testid="template-save-mode-create" class="accent-action" />
              <span>另存为新模板</span>
            </label>
            <label class="flex flex-1 min-w-[180px] items-center gap-2 rounded-xl border px-3 py-2 text-xs cursor-pointer transition-colors" :class="saveMode === 'update' ? 'border-action/65 bg-action-soft/50 text-fg' : 'border-[var(--cv-hairline)] bg-toolbar/50 text-fg-muted'">
              <input v-model="saveMode" type="radio" value="update" :disabled="customTemplates.length === 0" data-testid="template-save-mode-update" class="accent-action" />
              <span>更新已有自定义模板 ({{ customTemplates.length }})</span>
            </label>
          </div>

          <div v-if="saveMode === 'update'" class="grid gap-1">
            <label for="tpl-update-target" class="text-xs font-medium text-fg-muted">选择要更新的自定义模板</label>
            <select id="tpl-update-target" v-model="updateTargetId" data-testid="template-update-target-select" class="cv-native-select appearance-none h-9 rounded-[10px] border border-transparent bg-toolbar pl-3 pr-8 text-xs text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors">
              <option v-for="tpl in customTemplates" :key="tpl.id" :value="tpl.id">{{ tpl.name }}{{ tpl.industry ? ` (${tpl.industry})` : '' }}</option>
            </select>
          </div>

          <div class="grid gap-1">
            <label for="tpl-save-name" class="text-xs font-medium text-fg-muted">模板名称 <span class="text-ng">*</span></label>
            <input id="tpl-save-name" v-model="tplName" type="text" maxlength="120" placeholder="例如：表面划痕检测标准流程" data-testid="template-save-name-input" class="h-9 rounded-[10px] border border-transparent bg-toolbar px-3 text-xs text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors" />
          </div>

          <div class="grid gap-3 sm:grid-cols-2">
            <div class="grid gap-1">
              <label for="tpl-save-industry" class="text-xs font-medium text-fg-muted">行业</label>
              <input id="tpl-save-industry" v-model="tplIndustry" type="text" maxlength="60" placeholder="例如：3C电子、线束装配" data-testid="template-save-industry-input" class="h-9 rounded-[10px] border border-transparent bg-toolbar px-3 text-xs text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors" />
            </div>
            <div class="grid gap-1">
              <label for="tpl-save-tags" class="text-xs font-medium text-fg-muted">标签（逗号分隔）</label>
              <input id="tpl-save-tags" v-model="tplTagsInput" type="text" placeholder="例如：缺陷检测, 定位" data-testid="template-save-tags-input" class="h-9 rounded-[10px] border border-transparent bg-toolbar px-3 text-xs text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors" />
            </div>
          </div>

          <div class="grid gap-1">
            <label for="tpl-save-desc" class="text-xs font-medium text-fg-muted">模板描述</label>
            <textarea id="tpl-save-desc" v-model="tplDescription" rows="2" maxlength="500" placeholder="可选：说明适用工位、输入条件或关键参数" data-testid="template-save-desc-input" class="w-full resize-none rounded-[10px] border border-transparent bg-toolbar px-3 py-2 text-xs text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors" />
          </div>

          <div class="flex items-center justify-end gap-2 border-t border-[var(--cv-hairline)] pt-3">
            <UiButton type="button" variant="secondary" size="sm" :disabled="submitting" @click="activeTab = 'browse'">返回模板列表</UiButton>
            <UiButton type="submit" variant="primary" size="sm" :disabled="!canEdit || submitting" data-testid="template-save-submit-btn">
              <Loader2 v-if="submitting" class="size-3.5 animate-spin" />
              <Save v-else class="size-3.5" />
              <span>{{ submitting ? '保存中...' : saveMode === 'update' ? '更新模板' : '另存为模板' }}</span>
            </UiButton>
          </div>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
