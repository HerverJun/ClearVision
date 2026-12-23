<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useRouter } from 'vue-router';
import { m } from 'motion-v';
import { SPRING_SNAPPY } from '@/lib/motion';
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
    ? `rev #${project.persistenceRevision}`
    : project.version || 'v1.0';
}

onMounted(() => {
  void refresh();
});
</script>

<template>
  <div class="flex h-full flex-col overflow-hidden bg-bg p-3">
    <!-- Floating Island Project Surface -->
    <div class="flex h-full flex-col overflow-hidden rounded-lg border border-border bg-surface">
      <!-- Toolbar Row -->
      <div class="flex shrink-0 flex-wrap items-center justify-between gap-3 border-b border-border px-4 py-3">
        <div class="flex flex-wrap items-center gap-2.5 min-w-0">
          <div class="relative w-64 sm:w-72">
            <Search class="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-fg-subtle" />
            <input
              v-model="keyword"
              type="text"
              placeholder="搜索工程名称、描述或 ID..."
              data-testid="projects-search-input"
              class="h-9 w-full rounded-md border border-border bg-toolbar pl-9 pr-3 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
            />
          </div>

          <div class="w-40">
            <UiSelect
              :model-value="sortBy"
              :options="SORT_OPTIONS"
              aria-label="工程排序方式"
              test-id="projects-sort-select"
              @update:model-value="(v) => (sortBy = v as SortKey)"
            >
              <template #prefix>
                <ArrowUpDown class="size-3.5 shrink-0 text-fg-subtle" />
              </template>
            </UiSelect>
          </div>

          <span
            class="rounded-md border border-border bg-toolbar px-2.5 py-1.5 font-mono text-xs tabular-nums text-fg-muted"
            data-testid="projects-count-badge"
          >
            {{ filteredProjects.length }} / {{ projectsStore.projects.length }} 个工程
          </span>
        </div>

        <div class="flex flex-wrap items-center gap-2">
          <UiButton
            variant="primary"
            size="sm"
            :disabled="!canEdit"
            :title="canEdit ? '新建标准工程或示例工程' : '只读模式：新建工程需要工程师或管理员权限'"
            data-testid="btn-create-project"
            @click="createDialogOpen = true"
          >
            <FolderPlus class="size-3.5" />
            <span>新建工程</span>
          </UiButton>

          <UiButton
            variant="secondary"
            size="sm"
            :disabled="!canEdit"
            :title="canEdit ? '从内置或自定义流程模板创建工程' : '只读模式：从模板新建需要工程师或管理员权限'"
            data-testid="btn-create-from-template"
            @click="templateDialogOpen = true"
          >
            <LayoutTemplate class="size-3.5" />
            <span>从模板新建</span>
          </UiButton>

          <UiButton
            variant="secondary"
            size="sm"
            :disabled="!canEdit"
            :title="canEdit ? '从 .cvproj.json / .json 导入为新工程' : '只读模式：导入工程需要工程师或管理员权限'"
            data-testid="btn-import-project"
            @click="importDialogOpen = true"
          >
            <Upload class="size-3.5" />
            <span>导入 JSON</span>
          </UiButton>

          <UiButton
            variant="ghost"
            size="sm"
            title="查看示例工程演示引导（只读）"
            data-testid="btn-demo-guide"
            @click="demoGuideOpen = true"
          >
            <BookOpen class="size-3.5" />
            <span class="hidden lg:inline">演示引导</span>
          </UiButton>

          <span class="h-4 w-px bg-border" aria-hidden="true" />

          <div class="inline-flex h-8.5 items-center rounded-md border border-border bg-toolbar p-0.5">
            <UiTooltip content="卡片视图">
              <button
                type="button"
                aria-label="卡片视图"
                data-testid="btn-view-grid"
                class="relative inline-flex h-7 w-7.5 items-center justify-center rounded transition-colors cursor-pointer"
                :class="viewMode === 'grid' ? 'text-action' : 'text-fg-subtle hover:text-fg'"
                @click="viewMode = 'grid'"
              >
                <m.span
                  v-if="viewMode === 'grid'"
                  layout-id="projects-view-pill"
                  :transition="SPRING_SNAPPY"
                  aria-hidden="true"
                  class="pointer-events-none absolute inset-0 rounded bg-surface cv-shadow-card"
                />
                <LayoutGrid class="relative z-10 size-4" />
              </button>
            </UiTooltip>
            <UiTooltip content="列表视图">
              <button
                type="button"
                aria-label="列表视图"
                data-testid="btn-view-list"
                class="relative inline-flex h-7 w-7.5 items-center justify-center rounded transition-colors cursor-pointer"
                :class="viewMode === 'list' ? 'text-action' : 'text-fg-subtle hover:text-fg'"
                @click="viewMode = 'list'"
              >
                <m.span
                  v-if="viewMode === 'list'"
                  layout-id="projects-view-pill"
                  :transition="SPRING_SNAPPY"
                  aria-hidden="true"
                  class="pointer-events-none absolute inset-0 rounded bg-surface cv-shadow-card"
                />
                <List class="relative z-10 size-4" />
              </button>
            </UiTooltip>
          </div>

          <UiButton
            variant="secondary"
            size="sm"
            :disabled="projectsStore.loadingProjects"
            data-testid="btn-refresh-projects"
            @click="refresh"
          >
            <RefreshCw class="size-3.5" :class="projectsStore.loadingProjects && 'animate-spin'" />
            <span class="hidden sm:inline">刷新</span>
          </UiButton>
        </div>
      </div>

      <!-- Content Area -->
      <div class="flex-1 overflow-y-auto p-4">
        <div
          v-if="loadError"
          class="mb-4 rounded-md border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
          data-testid="projects-load-error"
        >
          {{ loadError }}
        </div>

        <div
          v-if="projectsStore.loadingProjects && projectsStore.projects.length === 0"
          class="grid grid-cols-1 gap-3.5 md:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4"
        >
          <div
            v-for="idx in 8"
            :key="idx"
            class="rounded-lg border border-border bg-surface p-4 space-y-3"
          >
            <div class="h-5 w-2/3 rounded cv-skeleton" />
            <div class="h-9 w-full rounded cv-skeleton" />
            <div class="flex justify-between pt-2 border-t border-border/60">
              <div class="h-4 w-28 rounded cv-skeleton" />
              <div class="h-6 w-16 rounded cv-skeleton" />
            </div>
          </div>
        </div>

        <div
          v-else-if="filteredProjects.length === 0"
          class="flex flex-col items-center justify-center py-24 text-center"
          data-testid="projects-empty-state"
        >
          <FolderOpen class="mb-3 size-10 text-fg-subtle/60" />
          <p class="text-base font-semibold text-fg">
            {{ keyword.trim() ? '未找到匹配工程' : '还没有工程' }}
          </p>
          <p class="mt-1.5 max-w-md text-[13px] text-fg-subtle">
            {{
              keyword.trim()
                ? '尝试修改关键词或清空搜索框。'
                : canEdit
                  ? '可立即创建标准工程、生成示例工程，或从 .cvproj.json 文件导入工程。'
                  : '当前为只读账号，待工程师或管理员创建工程后刷新即可打开查看。'
            }}
          </p>
          <div v-if="!keyword.trim() && canEdit" class="mt-5 flex items-center gap-2.5">
            <UiButton variant="primary" size="sm" @click="createDialogOpen = true">
              <FolderPlus class="size-4" /><span>新建工程</span>
            </UiButton>
            <UiButton variant="secondary" size="sm" @click="templateDialogOpen = true">
              <LayoutTemplate class="size-4" /><span>从模板新建</span>
            </UiButton>
            <UiButton variant="secondary" size="sm" @click="importDialogOpen = true">
              <Upload class="size-4" /><span>导入 JSON</span>
            </UiButton>
          </div>
        </div>

        <!-- Card Grid View (4 columns on 1080P full-screen; bounded FLIP <= 60 items) -->
        <div
          v-else-if="viewMode === 'grid'"
          class="cv-view-enter grid grid-cols-1 gap-3.5 md:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4"
        >
          <m.article
            v-for="project in filteredProjects"
            :key="project.id"
            :layout="filteredProjects.length <= 60 ? 'position' : false"
            :transition="SPRING_SNAPPY"
            :data-project-id="project.id"
            class="group flex flex-col justify-between rounded-lg border bg-surface p-4 cv-shadow-card transition-colors duration-100 hover:border-border-strong"
            :class="
              workspace.currentProject?.id === project.id
                ? 'border-action/65 ring-2 ring-action/12'
                : 'border-border'
            "
          >
            <div>
              <div class="flex items-start justify-between gap-2">
                <div class="min-w-0">
                  <div class="flex items-center gap-2">
                    <h2
                      class="truncate text-[15px] font-semibold text-fg"
                      :title="project.name"
                      :data-testid="`project-name-${project.id}`"
                    >
                      {{ project.name }}
                    </h2>
                    <span
                      v-if="workspace.currentProject?.id === project.id"
                      class="shrink-0 rounded border border-action/30 bg-action-soft px-1.5 py-0.5 text-xs font-medium text-action-soft-fg"
                      :data-testid="`project-current-badge-${project.id}`"
                    >
                      当前已打开
                    </span>
                  </div>
                  <p class="mt-1.5 line-clamp-2 min-h-[38px] text-[13px] leading-relaxed text-fg-muted">
                    {{ project.description || '暂无工程描述' }}
                  </p>
                </div>
                <span
                  class="shrink-0 rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-xs font-medium tabular-nums text-fg-muted"
                  :data-testid="`project-rev-${project.id}`"
                >
                  {{ revisionLabel(project) }}
                </span>
              </div>
            </div>

            <div class="mt-4 flex items-center justify-between gap-2 border-t border-border/70 pt-3">
              <span class="inline-flex min-w-0 items-center gap-1.5 truncate font-mono text-xs tabular-nums text-fg-subtle">
                <Clock class="size-3.5 shrink-0" />
                <span class="truncate">{{ formatDate(project.modifiedAt || project.createdAt) }}</span>
              </span>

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
        <UiDataTable
          v-else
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

    <!-- M1-B Management Dialogs -->
    <CreateProjectDialog
      v-model:open="createDialogOpen"
      @created="handleCreated"
      @open-guide="demoGuideOpen = true"
    />

    <ImportProjectDialog
      v-model:open="importDialogOpen"
      @imported="handleImported"
    />

    <RenameProjectDialog
      v-model:open="renameDialogOpen"
      :project="renameTarget"
    />

    <DeleteProjectDialog
      v-model:open="deleteDialogOpen"
      :project="deleteTarget"
    />

    <DemoGuideDialog v-model:open="demoGuideOpen" />

    <TemplateLibraryDialog
      v-model:open="templateDialogOpen"
      mode="create-project"
      @created="(detail) => handleOpen(detail.id)"
    />

    <ExportRuntimePackageDialog
      v-model:open="runtimeExportOpen"
      :project-id="runtimeExportTarget?.id ?? null"
      :project-name="runtimeExportTarget?.name"
    />
  </div>
</template>
