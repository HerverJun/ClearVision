<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useRouter } from 'vue-router';
import {
  Search,
  RefreshCw,
  FolderOpen,
  Clock,
  LayoutGrid,
  List,
  FolderPlus,
  Upload,
  Download,
  PencilLine,
  Trash2,
  BookOpen,
  ArrowUpDown,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import CreateProjectDialog from '@/components/projects/CreateProjectDialog.vue';
import RenameProjectDialog from '@/components/projects/RenameProjectDialog.vue';
import DeleteProjectDialog from '@/components/projects/DeleteProjectDialog.vue';
import ImportProjectDialog from '@/components/projects/ImportProjectDialog.vue';
import DemoGuideDialog from '@/components/projects/DemoGuideDialog.vue';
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

const createDialogOpen = ref(false);
const importDialogOpen = ref(false);
const demoGuideOpen = ref(false);
const renameDialogOpen = ref(false);
const renameTarget = ref<ProjectSummary | null>(null);
const deleteDialogOpen = ref(false);
const deleteTarget = ref<ProjectSummary | null>(null);
const exportingProjectId = ref<string | null>(null);

const canEdit = computed(() => !auth.isAuthenticated || auth.canEditProject);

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

function openCreateDialog(): void {
  if (!canEdit.value) {
    pushToast('当前账号为只读模式，新建工程需要工程师或管理员权限', 'warning');
    return;
  }
  createDialogOpen.value = true;
}

function openImportDialog(): void {
  if (!canEdit.value) {
    pushToast('当前账号为只读模式，导入工程需要工程师或管理员权限', 'warning');
    return;
  }
  importDialogOpen.value = true;
}

function openRenameDialog(project: ProjectSummary): void {
  if (!canEdit.value) {
    pushToast('当前账号为只读模式，重命名工程需要工程师或管理员权限', 'warning');
    return;
  }
  renameTarget.value = project;
  renameDialogOpen.value = true;
}

function openDeleteDialog(project: ProjectSummary): void {
  if (!canEdit.value) {
    pushToast('当前账号为只读模式，删除工程需要工程师或管理员权限', 'warning');
    return;
  }
  deleteTarget.value = project;
  deleteDialogOpen.value = true;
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

async function handleCreated(payload: {
  project: ProjectDetail;
  openAfterCreate: boolean;
}): Promise<void> {
  if (payload.openAfterCreate) {
    await router.push({ name: 'workspace', params: { id: payload.project.id } });
  }
}

async function handleImported(payload: {
  project: ProjectDetail;
  openAfterImport: boolean;
}): Promise<void> {
  if (payload.openAfterImport) {
    await router.push({ name: 'workspace', params: { id: payload.project.id } });
  }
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
      <div class="flex shrink-0 flex-wrap items-center justify-between gap-2.5 border-b border-border px-4 py-3">
        <div class="flex flex-wrap items-center gap-2 min-w-0">
          <div class="relative w-56 sm:w-64">
            <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
            <input
              v-model="keyword"
              type="text"
              placeholder="搜索工程名称、描述或 ID..."
              data-testid="projects-search-input"
              class="h-8 w-full rounded-md border border-border bg-toolbar pl-8 pr-2.5 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
            />
          </div>

          <div class="relative inline-flex items-center">
            <ArrowUpDown class="pointer-events-none absolute left-2 size-3 text-fg-subtle" />
            <select
              v-model="sortBy"
              aria-label="工程排序方式"
              data-testid="projects-sort-select"
              class="h-8 rounded-md border border-border bg-toolbar pl-6.5 pr-6 text-xs text-fg focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 cursor-pointer"
            >
              <option value="modifiedAt">最近修改</option>
              <option value="createdAt">创建时间</option>
              <option value="name">名称排序</option>
            </select>
          </div>

          <span
            class="rounded border border-border bg-toolbar px-2 py-1 font-mono text-[11px] tabular-nums text-fg-muted"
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
            @click="openCreateDialog"
          >
            <FolderPlus class="size-3.5" />
            <span>新建工程</span>
          </UiButton>

          <UiButton
            variant="secondary"
            size="sm"
            :disabled="!canEdit"
            :title="canEdit ? '从 .cvproj.json / .json 导入为新工程' : '只读模式：导入工程需要工程师或管理员权限'"
            data-testid="btn-import-project"
            @click="openImportDialog"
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

          <div class="inline-flex h-8 items-center rounded-md border border-border bg-toolbar p-0.5">
            <button
              type="button"
              title="卡片视图"
              data-testid="btn-view-grid"
              class="inline-flex h-6.5 w-7 items-center justify-center rounded transition-colors cursor-pointer"
              :class="viewMode === 'grid' ? 'bg-surface text-action cv-shadow-card' : 'text-fg-subtle hover:text-fg'"
              @click="viewMode = 'grid'"
            >
              <LayoutGrid class="size-3.5" />
            </button>
            <button
              type="button"
              title="列表视图"
              data-testid="btn-view-list"
              class="inline-flex h-6.5 w-7 items-center justify-center rounded transition-colors cursor-pointer"
              :class="viewMode === 'list' ? 'bg-surface text-action cv-shadow-card' : 'text-fg-subtle hover:text-fg'"
              @click="viewMode = 'list'"
            >
              <List class="size-3.5" />
            </button>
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
          class="flex flex-col items-center justify-center py-24 text-xs text-fg-subtle"
        >
          <RefreshCw class="mb-2 size-5 animate-spin text-action" />
          正在读取本地工程列表...
        </div>

        <div
          v-else-if="filteredProjects.length === 0"
          class="flex flex-col items-center justify-center py-24 text-center"
          data-testid="projects-empty-state"
        >
          <FolderOpen class="mb-2.5 size-8 text-fg-subtle/60" />
          <p class="text-sm font-semibold text-fg">
            {{ keyword.trim() ? '未找到匹配工程' : '还没有工程' }}
          </p>
          <p class="mt-1 max-w-sm text-xs text-fg-subtle">
            {{
              keyword.trim()
                ? '尝试修改关键词或清空搜索框。'
                : canEdit
                  ? '可立即创建标准工程、生成示例工程，或从 .cvproj.json 文件导入工程。'
                  : '当前为只读账号，待工程师或管理员创建工程后刷新即可打开查看。'
            }}
          </p>
          <div v-if="!keyword.trim() && canEdit" class="mt-4 flex items-center gap-2">
            <UiButton variant="primary" size="sm" @click="openCreateDialog">
              <FolderPlus class="size-3.5" />
              <span>新建工程</span>
            </UiButton>
            <UiButton variant="secondary" size="sm" @click="openImportDialog">
              <Upload class="size-3.5" />
              <span>导入 JSON</span>
            </UiButton>
          </div>
        </div>

        <!-- Card Grid View -->
        <div
          v-else-if="viewMode === 'grid'"
          class="grid grid-cols-1 gap-3 md:grid-cols-2 xl:grid-cols-3"
        >
          <article
            v-for="project in filteredProjects"
            :key="project.id"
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
                  <div class="flex items-center gap-1.5">
                    <h2
                      class="truncate text-[13.5px] font-semibold text-fg"
                      :title="project.name"
                      :data-testid="`project-name-${project.id}`"
                    >
                      {{ project.name }}
                    </h2>
                    <span
                      v-if="workspace.currentProject?.id === project.id"
                      class="shrink-0 rounded border border-action/30 bg-action-soft px-1.5 py-0.25 text-[10px] font-medium text-action-soft-fg"
                      :data-testid="`project-current-badge-${project.id}`"
                    >
                      当前已打开
                    </span>
                  </div>
                  <p class="mt-1 line-clamp-2 min-h-[32px] text-xs leading-relaxed text-fg-muted">
                    {{ project.description || '暂无工程描述' }}
                  </p>
                </div>
                <span
                  class="shrink-0 rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-[10px] font-medium tabular-nums text-fg-muted"
                  :data-testid="`project-rev-${project.id}`"
                >
                  {{ revisionLabel(project) }}
                </span>
              </div>
            </div>

            <div class="mt-3.5 flex items-center justify-between gap-2 border-t border-border/70 pt-3">
              <span class="inline-flex min-w-0 items-center gap-1 truncate font-mono text-[11px] tabular-nums text-fg-subtle">
                <Clock class="size-3 shrink-0" />
                <span class="truncate">{{ formatDate(project.modifiedAt || project.createdAt) }}</span>
              </span>

              <div class="flex shrink-0 items-center gap-1">
                <button
                  type="button"
                  title="导出已保存工程 JSON"
                  :disabled="exportingProjectId === project.id"
                  :data-testid="`export-project-${project.id}`"
                  class="inline-flex size-7 items-center justify-center rounded-md border border-transparent text-fg-muted hover:border-border hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
                  @click="handleExportSaved(project)"
                >
                  <Download class="size-3.5" />
                </button>

                <button
                  type="button"
                  :disabled="!canEdit"
                  :title="canEdit ? '重命名工程' : '只读模式：重命名需要工程师或管理员权限'"
                  :data-testid="`rename-project-${project.id}`"
                  class="inline-flex size-7 items-center justify-center rounded-md border border-transparent text-fg-muted hover:border-border hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-35 disabled:cursor-not-allowed"
                  @click="openRenameDialog(project)"
                >
                  <PencilLine class="size-3.5" />
                </button>

                <button
                  type="button"
                  :disabled="!canEdit"
                  :title="canEdit ? '删除工程' : '只读模式：删除需要工程师或管理员权限'"
                  :data-testid="`delete-project-${project.id}`"
                  class="inline-flex size-7 items-center justify-center rounded-md border border-transparent text-fg-muted hover:border-ng/30 hover:bg-ng-soft hover:text-ng transition-colors cursor-pointer disabled:opacity-35 disabled:cursor-not-allowed"
                  @click="openDeleteDialog(project)"
                >
                  <Trash2 class="size-3.5" />
                </button>

                <UiButton
                  variant="primary"
                  size="xs"
                  :data-testid="`open-project-${project.id}`"
                  @click="handleOpen(project.id)"
                >
                  <FolderOpen class="size-3" />
                  <span>打开</span>
                </UiButton>
              </div>
            </div>
          </article>
        </div>

        <!-- Compact Table View -->
        <div v-else class="overflow-x-auto rounded-lg border border-border">
          <table class="w-full min-w-[680px] border-collapse text-left text-xs">
            <thead>
              <tr class="border-b border-border bg-toolbar text-[11px] text-fg-muted">
                <th class="px-3.5 py-2.5 font-medium">工程名称</th>
                <th class="px-3.5 py-2.5 font-medium">描述</th>
                <th class="w-24 px-3.5 py-2.5 font-medium">版本</th>
                <th class="w-40 px-3.5 py-2.5 font-medium">最近修改</th>
                <th class="w-48 px-3.5 py-2.5 text-right font-medium">操作</th>
              </tr>
            </thead>
            <tbody class="divide-y divide-border/70">
              <tr
                v-for="project in filteredProjects"
                :key="project.id"
                class="hover:bg-toolbar/80 transition-colors"
                :data-project-id="project.id"
              >
                <td class="px-3.5 py-2.5 font-medium text-fg">
                  <div class="flex items-center gap-2">
                    <span :data-testid="`project-name-${project.id}`">{{ project.name }}</span>
                    <span
                      v-if="workspace.currentProject?.id === project.id"
                      class="rounded border border-action/30 bg-action-soft px-1.5 py-0.25 text-[10px] font-medium text-action-soft-fg"
                      :data-testid="`project-current-badge-${project.id}`"
                    >
                      当前
                    </span>
                  </div>
                </td>
                <td class="max-w-md truncate px-3.5 py-2.5 text-fg-muted">
                  {{ project.description || '—' }}
                </td>
                <td class="px-3.5 py-2.5 font-mono tabular-nums text-fg-subtle">
                  <span
                    class="rounded border border-border bg-toolbar px-1.5 py-0.5 text-[10px]"
                    :data-testid="`project-rev-${project.id}`"
                  >
                    {{ revisionLabel(project) }}
                  </span>
                </td>
                <td class="px-3.5 py-2.5 font-mono tabular-nums text-fg-subtle">
                  <span class="inline-flex items-center gap-1">
                    <Clock class="size-3" />
                    {{ formatDate(project.modifiedAt || project.createdAt) }}
                  </span>
                </td>
                <td class="px-3.5 py-2.5 text-right">
                  <div class="inline-flex items-center justify-end gap-1">
                    <button
                      type="button"
                      title="导出已保存工程 JSON"
                      :disabled="exportingProjectId === project.id"
                      :data-testid="`export-project-${project.id}`"
                      class="inline-flex size-7 items-center justify-center rounded-md border border-transparent text-fg-muted hover:border-border hover:bg-surface hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
                      @click="handleExportSaved(project)"
                    >
                      <Download class="size-3.5" />
                    </button>

                    <button
                      type="button"
                      :disabled="!canEdit"
                      :title="canEdit ? '重命名工程' : '只读模式：重命名需要工程师或管理员权限'"
                      :data-testid="`rename-project-${project.id}`"
                      class="inline-flex size-7 items-center justify-center rounded-md border border-transparent text-fg-muted hover:border-border hover:bg-surface hover:text-fg transition-colors cursor-pointer disabled:opacity-35 disabled:cursor-not-allowed"
                      @click="openRenameDialog(project)"
                    >
                      <PencilLine class="size-3.5" />
                    </button>

                    <button
                      type="button"
                      :disabled="!canEdit"
                      :title="canEdit ? '删除工程' : '只读模式：删除需要工程师或管理员权限'"
                      :data-testid="`delete-project-${project.id}`"
                      class="inline-flex size-7 items-center justify-center rounded-md border border-transparent text-fg-muted hover:border-ng/30 hover:bg-ng-soft hover:text-ng transition-colors cursor-pointer disabled:opacity-35 disabled:cursor-not-allowed"
                      @click="openDeleteDialog(project)"
                    >
                      <Trash2 class="size-3.5" />
                    </button>

                    <UiButton
                      variant="primary"
                      size="xs"
                      :data-testid="`open-project-${project.id}`"
                      @click="handleOpen(project.id)"
                    >
                      <FolderOpen class="size-3" />
                      <span>打开</span>
                    </UiButton>
                  </div>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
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
  </div>
</template>
