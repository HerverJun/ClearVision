<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useRouter } from 'vue-router';
import { m } from 'motion-v';
import { SPRING_MAC_FLUID, SPRING_MAC_SHEET } from '@/lib/motion';
import { handleCardPointerLeave, handleCardPointerMove } from '@/lib/pointerGlow';
import {
  Search, RefreshCw, FolderOpen, Clock, LayoutGrid, List,
  FolderPlus, LayoutTemplate, Upload, BookOpen, ArrowUpDown,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import UiDataTable, { type UiDataTableColumn } from '@/components/ui/UiDataTable.vue';
import UiSelect, { type UiSelectOption } from '@/components/ui/UiSelect.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';
import CreateProjectDialog from '@/components/projects/CreateProjectDialog.vue';
import RenameProjectDialog from '@/components/projects/RenameProjectDialog.vue';
import DeleteProjectDialog from '@/components/projects/DeleteProjectDialog.vue';
import ImportProjectDialog from '@/components/projects/ImportProjectDialog.vue';
import DemoGuideDialog from '@/components/projects/DemoGuideDialog.vue';
import ExportRuntimePackageDialog from '@/components/projects/ExportRuntimePackageDialog.vue';
import ProjectsEmptyStage from '@/components/projects/ProjectsEmptyStage.vue';
import ProjectRowActions from '@/components/projects/ProjectRowActions.vue';
import TemplateLibraryDialog from '@/components/workspace/TemplateLibraryDialog.vue';
import type { ProjectDetail, ProjectSummary } from '@/types/studio';

type SortKey = 'modifiedAt' | 'createdAt' | 'name';

const router = useRouter();
const auth = useAuthStore();
const projectsStore = useProjectsStore();
const workspace = useWorkspaceStore();

const keyword = ref('');
const loadError = ref('');
const viewMode = ref<'grid' | 'list'>('grid');
const sortBy = ref<SortKey>('modifiedAt');

const SORT_OPTIONS: readonly UiSelectOption[] = [
  { value: 'modifiedAt', label: '最近修改' },
  { value: 'createdAt', label: '创建时间' },
  { value: 'name', label: '名称排序' },
];

const projectTableColumns: readonly UiDataTableColumn<ProjectSummary>[] = [
  {
    id: 'name',
    header: '工程名称',
    sortable: true,
    accessor: (p) => p.name,
    cellClass: 'font-medium text-fg',
  },
  {
    id: 'description',
    header: '描述',
    accessor: (p) => p.description || '',
    cellClass: 'max-w-lg truncate text-fg-muted',
  },
  {
    id: 'revision',
    header: '版本',
    sortable: true,
    accessor: (p) => p.persistenceRevision ?? 0,
    headerClass: 'w-28',
    cellClass: 'font-mono tabular-nums text-fg-subtle',
  },
  {
    id: 'modifiedAt',
    header: '最近修改',
    sortable: true,
    accessor: (p) => parseTimestamp(p.modifiedAt || p.createdAt),
    headerClass: 'w-48',
    cellClass: 'font-mono text-xs tabular-nums text-fg-subtle',
  },
  {
    id: 'actions',
    header: '操作',
    align: 'right',
    headerClass: 'w-52',
  },
];

const createDialogOpen = ref(false);
const templateDialogOpen = ref(false);
const importDialogOpen = ref(false);
const demoGuideOpen = ref(false);
const renameDialogOpen = ref(false);
const renameTarget = ref<ProjectSummary | null>(null);
const deleteDialogOpen = ref(false);
const deleteTarget = ref<ProjectSummary | null>(null);
const runtimeExportOpen = ref(false);
const runtimeExportTarget = ref<ProjectSummary | null>(null);
const exportingProjectId = ref<string | null>(null);

const canEdit = computed(() => !auth.isAuthenticated || auth.canEditProject);
const canExportRuntime = computed(() => auth.isAdmin);
const isTrulyEmpty = computed(
  () => !projectsStore.loadingProjects && projectsStore.projects.length === 0 && !keyword.value.trim()
);

function handleGotoAi(): void {
  void router.push({ name: 'ai' });
}

function parseTimestamp(raw?: string): number {
  if (!raw) return 0;
  const ts = new Date(raw).getTime();
  return Number.isFinite(ts) ? ts : 0;
}

const filteredProjects = computed(() => {
  const q = keyword.value.trim().toLowerCase();
  const base = !q
    ? [...projectsStore.projects]
    : projectsStore.projects.filter(
        (p) =>
          p.name.toLowerCase().includes(q) ||
          (p.description ?? '').toLowerCase().includes(q) ||
          p.id.toLowerCase().includes(q)
      );

  base.sort((a, b) => {
    if (sortBy.value === 'name') {
      return a.name.localeCompare(b.name, 'zh-CN');
    }
    if (sortBy.value === 'createdAt') {
      return parseTimestamp(b.createdAt) - parseTimestamp(a.createdAt);
    }
    const ta = parseTimestamp(a.modifiedAt || a.createdAt);
    const tb = parseTimestamp(b.modifiedAt || b.createdAt);
    return tb - ta;
  });

  return base;
});

async function refresh(): Promise<void> {
  loadError.value = '';
  try {
    await projectsStore.fetchProjects();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    loadError.value = describeApiError(err, '加载工程列表失败');
    pushToast(loadError.value, 'error');
  }
}

async function handleOpen(projectId: string): Promise<void> {
  await router.push({ name: 'workspace', params: { id: projectId } });
}

function openRenameDialog(project: ProjectSummary): void {
  renameTarget.value = project;
  renameDialogOpen.value = true;
}

function openDeleteDialog(project: ProjectSummary): void {
  deleteTarget.value = project;
  deleteDialogOpen.value = true;
}

function openRuntimeExportDialog(project: ProjectSummary): void {
  runtimeExportTarget.value = project;
  runtimeExportOpen.value = true;
}

async function handleExportSaved(project: ProjectSummary): Promise<void> {
  if (exportingProjectId.value) return;
  exportingProjectId.value = project.id;
  try {
    const { filename } = await projectsStore.exportProjectJson({
      projectId: project.id,
      mode: 'saved',
    });
    pushToast(`已导出已保存版本：${filename}`, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '导出工程 JSON 失败'), 'error');
  } finally {
    exportingProjectId.value = null;
  }
}

async function handleCreated(payload: { project: ProjectDetail; openAfterCreate: boolean }): Promise<void> {
  if (payload.openAfterCreate) await handleOpen(payload.project.id);
}

async function handleImported(payload: { project: ProjectDetail; openAfterImport: boolean }): Promise<void> {
  if (payload.openAfterImport) await handleOpen(payload.project.id);
}

function formatDate(raw?: string): string {
  if (!raw) return '--';
  const d = new Date(raw);
  if (Number.isNaN(d.getTime())) return raw;
  return d.toLocaleString('zh-CN', { hour12: false });
}

function revisionLabel(project: { persistenceRevision?: number; version?: string }): string {
  return project.persistenceRevision !== undefined
    ? `v${project.persistenceRevision}`
    : project.version || 'v1.0';
}

const gridColumnsClass = computed(() => {
  const count = filteredProjects.value.length;
  if (count === 1) return 'grid-cols-1 max-w-[460px]';
  if (count === 2) return 'grid-cols-1 md:grid-cols-2 max-w-[940px]';
  if (count === 3) return 'grid-cols-1 md:grid-cols-2 lg:grid-cols-3';
  return 'grid-cols-1 md:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4';
});

onMounted(() => {
  void refresh();
});
</script>

<template>
  <div class="flex h-full flex-col overflow-hidden" :class="!isTrulyEmpty && 'bg-bg'">
    <ProjectsEmptyStage
      v-if="isTrulyEmpty"
      :can-edit="canEdit"
      :loading="projectsStore.loadingProjects"
      :load-error="loadError"
      @create-project="createDialogOpen = true"
      @goto-ai="handleGotoAi"
      @open-template="templateDialogOpen = true"
      @import-project="importDialogOpen = true"
      @open-guide="demoGuideOpen = true"
      @refresh="refresh"
    />
    <!-- Apple Gallery Canvas Surface -->
    <div v-else class="flex-1 overflow-y-auto px-5 py-5 sm:px-7">
      <div class="mx-auto flex max-w-[1600px] flex-col gap-5">
        <!-- Apple Large Title Header + Primary Action Capsules -->
        <div class="flex flex-wrap items-end justify-between gap-4">
          <div class="min-w-0">
            <div class="flex items-baseline gap-3">
              <h1 class="text-[28px] font-semibold tracking-[-0.03em] text-fg leading-tight">工程管理</h1>
              <span
                class="font-mono text-xs tabular-nums text-fg-subtle"
                data-testid="projects-count-badge"
              >
                {{ filteredProjects.length }} / {{ projectsStore.projects.length }} 个工程
              </span>
            </div>
            <p class="mt-1 text-[13px] text-fg-muted">管理视觉检测流程工程、模板与工站运行包</p>
          </div>

          <div class="flex flex-wrap items-center gap-2">
            <UiButton
              variant="secondary"
              size="sm"
              class="rounded-full px-3.5"
              :disabled="!canEdit"
              :title="canEdit ? '从内置或自定义流程模板创建工程' : '只读模式：从模板新建需要工程师或管理员权限'"
              data-testid="btn-create-from-template"
              @click="templateDialogOpen = true"
            >
              <LayoutTemplate class="size-3.5" />
              <span>模板</span>
            </UiButton>

            <UiButton
              variant="secondary"
              size="sm"
              class="rounded-full px-3.5"
              :disabled="!canEdit"
              :title="canEdit ? '从 .cvproj.json / .json 导入为新工程' : '只读模式：导入工程需要工程师或管理员权限'"
              data-testid="btn-import-project"
              @click="importDialogOpen = true"
            >
              <Upload class="size-3.5" />
              <span>导入</span>
            </UiButton>

            <UiButton
              variant="primary"
              size="sm"
              class="rounded-full px-4"
              :disabled="!canEdit"
              :title="canEdit ? '新建标准工程或示例工程' : '只读模式：新建工程需要工程师或管理员权限'"
              data-testid="btn-create-project"
              @click="createDialogOpen = true"
            >
              <FolderPlus class="size-3.5" />
              <span>新建工程</span>
            </UiButton>
          </div>
        </div>

        <!-- Frameless Filter & View Segmented Bar -->
        <header class="flex shrink-0 flex-wrap items-center justify-between gap-3">
          <div class="flex flex-wrap items-center gap-2.5 min-w-0">
            <div class="relative w-64 sm:w-80">
              <Search class="pointer-events-none absolute top-1/2 left-3.5 size-4 -translate-y-1/2 text-fg-subtle" />
              <input
                v-model="keyword"
                type="text"
                placeholder="搜索工程名称、描述或 ID..."
                data-testid="projects-search-input"
                class="h-9.5 w-full rounded-full border border-transparent bg-surface pl-10 pr-4 text-[13.5px] text-fg cv-shadow-card placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-[3px] focus:ring-action/18 transition-all"
              />
            </div>

            <div class="w-38">
              <UiSelect
                :model-value="sortBy"
                :options="SORT_OPTIONS"
                size="sm"
                aria-label="工程排序方式"
                test-id="projects-sort-select"
                trigger-class="h-9.5 rounded-full border-transparent bg-surface px-3.5 cv-shadow-card"
                @update:model-value="(v) => (sortBy = v as SortKey)"
              >
                <template #prefix>
                  <ArrowUpDown class="size-3.5 shrink-0 text-fg-subtle" />
                </template>
              </UiSelect>
            </div>
          </div>

          <div class="flex items-center gap-2">
            <UiTooltip content="示例工程演示引导（只读）">
              <UiButton
                variant="ghost"
                size="xs"
                class="rounded-full"
                aria-label="演示引导"
                data-testid="btn-demo-guide"
                @click="demoGuideOpen = true"
              >
                <BookOpen class="size-3.5" />
              </UiButton>
            </UiTooltip>

            <div class="inline-flex h-9 items-center rounded-full bg-toolbar p-1">
              <UiTooltip content="卡片视图">
                <button
                  type="button"
                  aria-label="卡片视图"
                  data-testid="btn-view-grid"
                  class="relative inline-flex h-7 w-8.5 items-center justify-center rounded-full transition-colors cursor-pointer"
                  :class="viewMode === 'grid' ? 'text-fg' : 'text-fg-subtle hover:text-fg'"
                  @click="viewMode = 'grid'"
                >
                  <m.span
                    v-if="viewMode === 'grid'"
                    layout-id="projects-view-pill"
                    :transition="SPRING_MAC_FLUID"
                    aria-hidden="true"
                    class="pointer-events-none absolute inset-0 rounded-full bg-surface cv-shadow-card"
                  />
                  <LayoutGrid class="relative z-10 size-3.5" />
                </button>
              </UiTooltip>
              <UiTooltip content="列表视图">
                <button
                  type="button"
                  aria-label="列表视图"
                  data-testid="btn-view-list"
                  class="relative inline-flex h-7 w-8.5 items-center justify-center rounded-full transition-colors cursor-pointer"
                  :class="viewMode === 'list' ? 'text-fg' : 'text-fg-subtle hover:text-fg'"
                  @click="viewMode = 'list'"
                >
                  <m.span
                    v-if="viewMode === 'list'"
                    layout-id="projects-view-pill"
                    :transition="SPRING_MAC_FLUID"
                    aria-hidden="true"
                    class="pointer-events-none absolute inset-0 rounded-full bg-surface cv-shadow-card"
                  />
                  <List class="relative z-10 size-3.5" />
                </button>
              </UiTooltip>
            </div>

            <UiTooltip content="刷新工程列表">
              <UiButton
                variant="ghost"
                size="xs"
                class="rounded-full"
                aria-label="刷新"
                :disabled="projectsStore.loadingProjects"
                data-testid="btn-refresh-projects"
                @click="refresh"
              >
                <RefreshCw class="size-3.5" :class="projectsStore.loadingProjects && 'animate-spin'" />
              </UiButton>
            </UiTooltip>
          </div>
        </header>

        <!-- Content Area -->
        <div>
          <div
            v-if="loadError"
            class="mb-3.5 rounded-xl border border-ng/30 bg-ng-soft px-4 py-2.5 text-xs text-ng-soft-fg"
            data-testid="projects-load-error"
          >
            {{ loadError }}
          </div>

          <div
            v-if="projectsStore.loadingProjects && projectsStore.projects.length === 0"
            class="grid grid-cols-1 gap-3.5 md:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4"
          >
            <div
              v-for="idx in 6"
              :key="idx"
              class="rounded-xl border border-border bg-surface p-4 space-y-3"
            >
              <div class="h-5 w-2/3 rounded cv-skeleton" />
              <div class="h-10 w-full rounded cv-skeleton" />
              <div class="flex justify-between border-t border-border/60 pt-2.5">
                <div class="h-4 w-28 rounded cv-skeleton" />
                <div class="h-6 w-16 rounded cv-skeleton" />
              </div>
            </div>
          </div>

          <div
            v-else-if="filteredProjects.length === 0"
            class="cv-panel-surface relative flex min-h-[320px] flex-col items-center justify-center overflow-hidden rounded-xl border border-border bg-surface py-16 text-center"
            data-testid="projects-empty-state"
          >
            <div class="cv-optical-grid pointer-events-none absolute inset-0 opacity-50" aria-hidden="true" />
            <div class="relative z-10 flex flex-col items-center">
              <div class="mb-3 grid size-11 place-items-center rounded-xl border border-border bg-toolbar text-fg-subtle">
                <FolderOpen class="size-5" />
              </div>
              <p class="text-sm font-semibold text-fg">未找到匹配工程</p>
              <p class="mt-1.5 max-w-md text-xs text-fg-subtle">尝试修改关键词或清空搜索框。</p>
            </div>
          </div>

          <!-- Apple Gallery Card Grid View -->
          <div
            v-else-if="viewMode === 'grid'"
            class="cv-view-enter grid gap-4"
            :class="gridColumnsClass"
          >
            <m.article
              v-for="(project, idx) in filteredProjects"
              :key="project.id"
              :layout="filteredProjects.length <= 60 ? 'position' : false"
              :transition="SPRING_MAC_SHEET"
              :data-project-id="project.id"
              :style="{ '--cv-stagger-i': idx }"
              class="cv-mac-card cv-panel-surface cv-mac-stagger cv-mac-specular cv-mac-tactile group relative flex min-h-[184px] flex-col justify-between overflow-hidden rounded-[20px] border bg-surface p-5 transition-[transform,box-shadow] duration-200 hover:-translate-y-1 cursor-pointer"
              :class="workspace.currentProject?.id === project.id ? 'border-action/55 ring-2 ring-action/25' : 'border-border'"
              @pointermove="handleCardPointerMove"
              @pointerleave="handleCardPointerLeave"
              @click="handleOpen(project.id)"
            >
              <div>
                <div class="flex items-start justify-between gap-3">
                  <div class="flex min-w-0 items-center gap-3">
                    <span
                      class="grid size-10 shrink-0 place-items-center rounded-2xl transition-colors"
                      :class="workspace.currentProject?.id === project.id ? 'bg-action text-action-fg' : 'bg-toolbar text-fg-muted group-hover:bg-action-soft group-hover:text-action'"
                    >
                      <FolderOpen class="size-[19px]" :stroke-width="1.85" />
                    </span>
                    <div class="min-w-0">
                      <div class="flex items-center gap-2">
                        <h2
                          class="truncate text-[15.5px] font-semibold tracking-[-0.015em] text-fg transition-colors group-hover:text-action"
                          :title="project.name"
                          :data-testid="`project-name-${project.id}`"
                        >
                          {{ project.name }}
                        </h2>
                        <span
                          v-if="workspace.currentProject?.id === project.id"
                          class="shrink-0 rounded-full bg-action-soft px-2 py-0.5 text-[11px] font-semibold text-action-soft-fg"
                          :data-testid="`project-current-badge-${project.id}`"
                        >
                          当前
                        </span>
                      </div>
                      <div class="mt-0.5 flex items-center gap-1.5 font-mono text-[11.5px] text-fg-subtle tabular-nums">
                        <span class="rounded-full bg-toolbar px-2 py-0.25 text-fg-muted" :data-testid="`project-rev-${project.id}`">{{ revisionLabel(project) }}</span>
                        <span aria-hidden="true">·</span>
                        <span class="truncate">{{ formatDate(project.modifiedAt || project.createdAt) }}</span>
                      </div>
                    </div>
                  </div>
                </div>

                <p class="mt-3.5 line-clamp-2 min-h-[42px] text-[13.5px] leading-relaxed text-fg-muted">
                  {{ project.description || '暂无工程描述' }}
                </p>
              </div>

              <div class="mt-4 flex items-center justify-end border-t border-border/50 pt-3">
                <ProjectRowActions
                  :project="project"
                  :can-edit="canEdit"
                  :can-export-runtime="canExportRuntime"
                  :exporting-json="exportingProjectId === project.id"
                  variant="card"
                  @export-json="handleExportSaved"
                  @export-runtime="openRuntimeExportDialog"
                  @rename="openRenameDialog"
                  @delete="openDeleteDialog"
                  @open="handleOpen"
                />
              </div>
            </m.article>
          </div>

          <!-- Compact Table View (TanStack Table v9) -->
          <div v-else class="cv-panel-surface overflow-hidden rounded-xl border border-border bg-surface">
            <UiDataTable
              :key="sortBy"
              :rows="filteredProjects"
              :columns="projectTableColumns"
              :row-key="(project) => project.id"
              :row-attrs="(project) => ({ 'data-project-id': project.id })"
              :active-row-key="workspace.currentProject?.id ?? null"
              table-class="min-w-[760px]"
              test-id="projects-table"
            >
              <template #cell-name="{ row: project }">
                <div class="flex items-center gap-2">
                  <span :data-testid="`project-name-${project.id}`">{{ project.name }}</span>
                  <span
                    v-if="workspace.currentProject?.id === project.id"
                    class="rounded border border-action/30 bg-action-soft px-1.5 py-0.5 text-xs font-medium text-action-soft-fg"
                    :data-testid="`project-current-badge-${project.id}`"
                  >
                    当前
                  </span>
                </div>
              </template>

              <template #cell-description="{ row: project }">
                {{ project.description || '—' }}
              </template>

              <template #cell-revision="{ row: project }">
                <span
                  class="rounded border border-border bg-toolbar px-2 py-0.5 text-xs"
                  :data-testid="`project-rev-${project.id}`"
                >
                  {{ revisionLabel(project) }}
                </span>
              </template>

              <template #cell-modifiedAt="{ row: project }">
                <span class="inline-flex items-center gap-1.5">
                  <Clock class="size-3.5" />
                  {{ formatDate(project.modifiedAt || project.createdAt) }}
                </span>
              </template>

              <template #cell-actions="{ row: project }">
                <ProjectRowActions
                  :project="project"
                  :can-edit="canEdit"
                  :can-export-runtime="canExportRuntime"
                  :exporting-json="exportingProjectId === project.id"
                  variant="table"
                  @export-json="handleExportSaved"
                  @export-runtime="openRuntimeExportDialog"
                  @rename="openRenameDialog"
                  @delete="openDeleteDialog"
                  @open="handleOpen"
                />
              </template>
            </UiDataTable>
          </div>
        </div>
      </div>
    </div>

    <!-- M1-B Management Dialogs -->
    <CreateProjectDialog v-model:open="createDialogOpen" @created="handleCreated" @open-guide="demoGuideOpen = true" />
    <ImportProjectDialog v-model:open="importDialogOpen" @imported="handleImported" />
    <RenameProjectDialog v-model:open="renameDialogOpen" :project="renameTarget" />
    <DeleteProjectDialog v-model:open="deleteDialogOpen" :project="deleteTarget" />
    <DemoGuideDialog v-model:open="demoGuideOpen" />
    <TemplateLibraryDialog v-model:open="templateDialogOpen" mode="create-project" @created="(detail) => handleOpen(detail.id)" />
    <ExportRuntimePackageDialog v-model:open="runtimeExportOpen" :project-id="runtimeExportTarget?.id ?? null" :project-name="runtimeExportTarget?.name" />
  </div>
</template>
