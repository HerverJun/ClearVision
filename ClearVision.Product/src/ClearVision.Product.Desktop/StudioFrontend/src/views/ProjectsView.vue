<script setup lang="ts">
import { computed, inject, onMounted, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { Clock, FolderOpen } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import UiDataTable, { type UiDataTableColumn } from '@/components/ui/UiDataTable.vue';
import type { UiSelectOption } from '@/components/ui/UiSelect.vue';
import CreateProjectDialog from '@/components/projects/CreateProjectDialog.vue';
import RenameProjectDialog from '@/components/projects/RenameProjectDialog.vue';
import DeleteProjectDialog from '@/components/projects/DeleteProjectDialog.vue';
import ImportProjectDialog from '@/components/projects/ImportProjectDialog.vue';
import DemoGuideDialog from '@/components/projects/DemoGuideDialog.vue';
import ExportRuntimePackageDialog from '@/components/projects/ExportRuntimePackageDialog.vue';
import ProjectsEmptyStage from '@/components/projects/ProjectsEmptyStage.vue';
import ProjectsTopbarActions from '@/components/projects/ProjectsTopbarActions.vue';
import ProjectGalleryCard from '@/components/projects/ProjectGalleryCard.vue';
import ProjectInspectorPane from '@/components/projects/ProjectInspectorPane.vue';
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
const viewMode = ref<'grid' | 'list'>('list');
const sortBy = ref<SortKey>('modifiedAt');
const selectedProjectId = ref<string | null>(null);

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
    headerClass: 'min-w-[180px]',
    cellClass: 'font-medium text-fg whitespace-nowrap',
  },
  {
    id: 'description',
    header: '描述',
    accessor: (p) => p.description || '',
    cellClass: 'max-w-[220px] xl:max-w-[280px] truncate text-fg-muted',
  },
  {
    id: 'revision',
    header: '版本',
    sortable: true,
    accessor: (p) => p.persistenceRevision ?? 0,
    headerClass: 'w-16',
    cellClass: 'font-mono tabular-nums text-fg-subtle whitespace-nowrap',
  },
  {
    id: 'modifiedAt',
    header: '最近修改',
    sortable: true,
    accessor: (p) => parseTimestamp(p.modifiedAt || p.createdAt),
    headerClass: 'w-32',
    cellClass: 'font-mono text-xs tabular-nums text-fg-subtle whitespace-nowrap',
  },
  {
    id: 'actions',
    header: '操作',
    align: 'right',
    headerClass: 'w-44',
    cellClass: 'whitespace-nowrap',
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

const topbarActionsReady = inject(STUDIO_TOPBAR_READY_KEY, ref(false));
const useMacTopbar = computed(() => topbarActionsReady.value && !isTrulyEmpty.value);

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

watch(
  filteredProjects,
  (list) => {
    if (list.length === 0) {
      selectedProjectId.value = null;
      return;
    }
    if (selectedProjectId.value && list.some((p) => p.id === selectedProjectId.value)) {
      return;
    }
    const currentId = workspace.currentProject?.id;
    selectedProjectId.value =
      currentId && list.some((p) => p.id === currentId) ? currentId : list[0].id;
  },
  { immediate: true }
);

const selectedProject = computed<ProjectSummary | null>(() => {
  if (!selectedProjectId.value) return filteredProjects.value[0] ?? null;
  return filteredProjects.value.find((p) => p.id === selectedProjectId.value) ?? null;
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

async function handleGoInspection(projectId: string): Promise<void> {
  await router.push({ name: 'inspection', query: { projectId } });
}

function handleSelectRow(project: ProjectSummary): void {
  selectedProjectId.value = project.id;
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

function formatCompactDate(raw?: string): string {
  if (!raw) return '--';
  const d = new Date(raw);
  if (Number.isNaN(d.getTime())) return raw;
  const pad = (n: number) => String(n).padStart(2, '0');
  const md = `${pad(d.getMonth() + 1)}/${pad(d.getDate())}`;
  return d.getFullYear() === new Date().getFullYear()
    ? `${md} ${pad(d.getHours())}:${pad(d.getMinutes())}`
    : `${d.getFullYear()}/${md}`;
}

function revisionLabel(project: { persistenceRevision?: number; version?: string }): string {
  return project.persistenceRevision !== undefined
    ? `v${project.persistenceRevision}`
    : project.version || 'v1.0';
}

const gridColumnsClass = computed(() => {
  const count = filteredProjects.value.length;
  if (count === 1) return 'grid-cols-1 max-w-[440px]';
  if (count === 2) return 'grid-cols-1 md:grid-cols-2 max-w-[900px]';
  return 'grid-cols-1 md:grid-cols-2 xl:grid-cols-3';
});

onMounted(() => {
  void refresh();
});
</script>

<template>
  <div class="flex h-full flex-col overflow-hidden bg-bg">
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

    <!-- Finder Master-Detail Workspace -->
    <template v-else>
      <ProjectsTopbarActions
        :use-mac-topbar="useMacTopbar"
        :can-edit="canEdit"
        :keyword="keyword"
        :sort-by="sortBy"
        :sort-options="SORT_OPTIONS"
        :view-mode="viewMode"
        :loading="projectsStore.loadingProjects"
        :filtered-count="filteredProjects.length"
        :total-count="projectsStore.projects.length"
        @update:keyword="(v) => (keyword = v)"
        @update:sort-by="(v) => (sortBy = v as SortKey)"
        @update:view-mode="(v) => (viewMode = v)"
        @open-guide="demoGuideOpen = true"
        @refresh="refresh"
        @open-template="templateDialogOpen = true"
        @open-import="importDialogOpen = true"
        @open-create="createDialogOpen = true"
      />

      <div class="flex flex-1 min-h-0 overflow-hidden">
        <!-- Main Document List / Gallery Column -->
        <div class="flex flex-1 flex-col min-w-0 min-h-0">
          <div
            v-if="loadError"
            class="shrink-0 border-b border-ng/30 bg-ng-soft px-4 py-2 text-xs text-ng-soft-fg"
            data-testid="projects-load-error"
          >
            {{ loadError }}
          </div>

          <div class="flex-1 overflow-y-auto min-h-0">
            <!-- Initial Skeleton Rows -->
            <div
              v-if="projectsStore.loadingProjects && projectsStore.projects.length === 0"
              class="divide-y divide-[var(--cv-hairline)]"
            >
              <div
                v-for="idx in 6"
                :key="idx"
                class="flex items-center justify-between gap-4 px-5 py-3.5"
              >
                <div class="h-4 w-48 rounded cv-skeleton" />
                <div class="h-4 w-72 rounded cv-skeleton hidden md:block" />
                <div class="h-4 w-24 rounded cv-skeleton" />
              </div>
            </div>

            <!-- Empty Search Result -->
            <div
              v-else-if="filteredProjects.length === 0"
              class="flex min-h-[320px] flex-col items-center justify-center px-6 py-16 text-center"
              data-testid="projects-empty-state"
            >
              <div class="mb-3 grid size-11 place-items-center rounded-[12px] bg-toolbar text-fg-subtle">
                <FolderOpen class="size-5" />
              </div>
              <p class="text-[14px] font-semibold tracking-[-0.01em] text-fg">未找到匹配工程</p>
              <p class="mt-1 max-w-md text-xs text-fg-subtle">尝试修改关键词或清空搜索框。</p>
              <UiButton
                v-if="keyword.trim()"
                variant="secondary"
                size="sm"
                class="mt-3.5 rounded-[8px] px-3.5"
                data-testid="btn-clear-project-search"
                @click="keyword = ''"
              >
                清空搜索
              </UiButton>
            </div>

            <!-- Finder Compact Full-Bleed Table View (Default) -->
            <UiDataTable
              v-else-if="viewMode === 'list'"
              :key="sortBy"
              :rows="filteredProjects"
              :columns="projectTableColumns"
              :row-key="(project) => project.id"
              :row-attrs="(project) => ({ 'data-project-id': project.id })"
              :active-row-key="selectedProject?.id ?? null"
              sticky-header
              row-clickable
              table-class="w-full"
              test-id="projects-table"
              @row-click="handleSelectRow"
              @row-dblclick="(project) => handleOpen(project.id)"
            >
              <template #cell-name="{ row: project }">
                <div class="flex items-center gap-2">
                  <span :data-testid="`project-name-${project.id}`">{{ project.name }}</span>
                  <span
                    v-if="workspace.currentProject?.id === project.id"
                    class="inline-flex items-center gap-1 rounded-full bg-brand-soft px-2 py-0.5 text-[10.5px] font-semibold text-brand"
                    :data-testid="`project-current-badge-${project.id}`"
                  >
                    <span class="size-1.5 rounded-full bg-brand" aria-hidden="true" />
                    当前
                  </span>
                </div>
              </template>

              <template #cell-description="{ row: project }">
                {{ project.description || '—' }}
              </template>

              <template #cell-revision="{ row: project }">
                <span
                  class="rounded-full bg-toolbar px-2 py-0.5 text-[11.5px] text-fg-muted"
                  :data-testid="`project-rev-${project.id}`"
                >
                  {{ revisionLabel(project) }}
                </span>
              </template>

              <template #cell-modifiedAt="{ row: project }">
                <span class="inline-flex items-center gap-1.5">
                  <Clock class="size-3 text-fg-subtle" />
                  {{ formatCompactDate(project.modifiedAt || project.createdAt) }}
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

            <!-- Gallery Grid View (Optional) -->
            <div v-else class="grid gap-3.5 p-5" :class="gridColumnsClass">
              <ProjectGalleryCard
                v-for="project in filteredProjects"
                :key="project.id"
                :project="project"
                :is-current="workspace.currentProject?.id === project.id"
                :revision-label="revisionLabel(project)"
                :compact-date="formatCompactDate(project.modifiedAt || project.createdAt)"
                :full-date="formatDate(project.modifiedAt || project.createdAt)"
                :enable-layout="filteredProjects.length <= 60"
                :can-edit="canEdit"
                :can-export-runtime="canExportRuntime"
                :exporting-json="exportingProjectId === project.id"
                @open="handleOpen"
                @export-json="handleExportSaved"
                @export-runtime="openRuntimeExportDialog"
                @rename="openRenameDialog"
                @delete="openDeleteDialog"
              />
            </div>
          </div>

          <!-- Finder Bottom Status Bar -->
          <footer
            class="flex h-7 shrink-0 items-center justify-between border-t border-[var(--cv-hairline)] bg-[var(--cv-sidebar-bg)]/55 px-4 text-[11px] text-fg-subtle"
          >
            <span class="font-mono tabular-nums" data-testid="projects-count-badge">
              {{ filteredProjects.length }} / {{ projectsStore.projects.length }} 个工程
            </span>
            <span class="hidden sm:inline">单击预览详情 · 双击或点打开进入流程工作台</span>
          </footer>
        </div>

        <!-- Right Finder Quick Look Inspector Pane -->
        <ProjectInspectorPane
          :project="selectedProject"
          :is-current="Boolean(selectedProject && workspace.currentProject?.id === selectedProject.id)"
          :revision-label="selectedProject ? revisionLabel(selectedProject) : 'v1'"
          :modified-date="selectedProject ? formatDate(selectedProject.modifiedAt || selectedProject.createdAt) : '--'"
          :created-date="selectedProject ? formatDate(selectedProject.createdAt) : '--'"
          :can-edit="canEdit"
          :can-export-runtime="canExportRuntime"
          :exporting-json="Boolean(selectedProject && exportingProjectId === selectedProject.id)"
          @open="handleOpen"
          @go-inspection="handleGoInspection"
          @export-json="handleExportSaved"
          @export-runtime="openRuntimeExportDialog"
          @rename="openRenameDialog"
          @delete="openDeleteDialog"
        />
      </div>
    </template>

    <!-- Management Dialogs -->
    <CreateProjectDialog v-model:open="createDialogOpen" @created="handleCreated" @open-guide="demoGuideOpen = true" />
    <ImportProjectDialog v-model:open="importDialogOpen" @imported="handleImported" />
    <RenameProjectDialog v-model:open="renameDialogOpen" :project="renameTarget" />
    <DeleteProjectDialog v-model:open="deleteDialogOpen" :project="deleteTarget" />
    <DemoGuideDialog v-model:open="demoGuideOpen" />
    <TemplateLibraryDialog v-model:open="templateDialogOpen" mode="create-project" @created="(detail) => handleOpen(detail.id)" />
    <ExportRuntimePackageDialog v-model:open="runtimeExportOpen" :project-id="runtimeExportTarget?.id ?? null" :project-name="runtimeExportTarget?.name" />
  </div>
</template>
