<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useRouter } from 'vue-router';
import { Search, RefreshCw, FolderOpen, Clock, LayoutGrid, List } from 'lucide-vue-next';
import { useWorkspaceStore } from '@/stores/workspace';
import { isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';

const router = useRouter();
const workspace = useWorkspaceStore();
const keyword = ref('');
const loadError = ref('');
const viewMode = ref<'grid' | 'list'>('grid');

const filteredProjects = computed(() => {
  const q = keyword.value.trim().toLowerCase();
  if (!q) return workspace.projects;
  return workspace.projects.filter(
    (p) =>
      p.name.toLowerCase().includes(q) ||
      (p.description ?? '').toLowerCase().includes(q) ||
      p.id.toLowerCase().includes(q)
  );
});

async function refresh(): Promise<void> {
  loadError.value = '';
  try {
    await workspace.fetchProjects();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    loadError.value = err instanceof Error ? err.message : '加载工程列表失败';
    pushToast(loadError.value, 'error');
  }
}

async function handleOpen(projectId: string): Promise<void> {
  await router.push({ name: 'workspace', params: { id: projectId } });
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
        <div class="flex items-center gap-2.5 min-w-0">
          <div class="relative w-64 sm:w-72">
            <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
            <input
              v-model="keyword"
              type="text"
              placeholder="搜索工程名称、描述或 ID..."
              class="h-8 w-full rounded-md border border-border bg-toolbar pl-8 pr-2.5 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
            />
          </div>
          <span class="rounded border border-border bg-toolbar px-2 py-1 font-mono text-[11px] tabular-nums text-fg-muted">
            {{ filteredProjects.length }} / {{ workspace.projects.length }} 个工程
          </span>
        </div>

        <div class="flex items-center gap-2">
          <div class="inline-flex h-8 items-center rounded-md border border-border bg-toolbar p-0.5">
            <button
              type="button"
              title="卡片视图"
              class="inline-flex h-6.5 w-7 items-center justify-center rounded transition-colors cursor-pointer"
              :class="viewMode === 'grid' ? 'bg-surface text-action cv-shadow-card' : 'text-fg-subtle hover:text-fg'"
              @click="viewMode = 'grid'"
            >
              <LayoutGrid class="size-3.5" />
            </button>
            <button
              type="button"
              title="列表视图"
              class="inline-flex h-6.5 w-7 items-center justify-center rounded transition-colors cursor-pointer"
              :class="viewMode === 'list' ? 'bg-surface text-action cv-shadow-card' : 'text-fg-subtle hover:text-fg'"
              @click="viewMode = 'list'"
            >
              <List class="size-3.5" />
            </button>
          </div>

          <UiButton variant="secondary" size="sm" :disabled="workspace.loadingProjects" @click="refresh">
            <RefreshCw class="size-3.5" :class="workspace.loadingProjects && 'animate-spin'" />
            <span>刷新</span>
          </UiButton>
        </div>
      </div>

      <!-- Content Area -->
      <div class="flex-1 overflow-y-auto p-4">
        <div
          v-if="loadError"
          class="mb-4 rounded-md border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
        >
          {{ loadError }}
        </div>

        <div
          v-if="workspace.loadingProjects && workspace.projects.length === 0"
          class="flex flex-col items-center justify-center py-24 text-xs text-fg-subtle"
        >
          <RefreshCw class="mb-2 size-5 animate-spin text-action" />
          正在读取本地工程列表...
        </div>

        <div
          v-else-if="filteredProjects.length === 0"
          class="flex flex-col items-center justify-center py-24 text-center"
        >
          <FolderOpen class="mb-2.5 size-8 text-fg-subtle/60" />
          <p class="text-sm font-semibold text-fg">
            {{ keyword.trim() ? '未找到匹配工程' : '还没有工程' }}
          </p>
          <p class="mt-1 text-xs text-fg-subtle">
            {{ keyword.trim() ? '尝试修改关键词或清空搜索框。' : '在旧入口创建或导入工程后，刷新即可在此打开。' }}
          </p>
        </div>

        <!-- Card Grid View (real fields only) -->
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
                    <h2 class="truncate text-[13.5px] font-semibold text-fg" :title="project.name">
                      {{ project.name }}
                    </h2>
                    <span
                      v-if="workspace.currentProject?.id === project.id"
                      class="shrink-0 rounded border border-action/30 bg-action-soft px-1.5 py-0.25 text-[10px] font-medium text-action-soft-fg"
                    >
                      当前已打开
                    </span>
                  </div>
                  <p class="mt-1 line-clamp-2 min-h-[32px] text-xs leading-relaxed text-fg-muted">
                    {{ project.description || '暂无工程描述' }}
                  </p>
                </div>
                <span class="shrink-0 rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-[10px] font-medium tabular-nums text-fg-muted">
                  {{ revisionLabel(project) }}
                </span>
              </div>
            </div>

            <div class="mt-3.5 flex items-center justify-between border-t border-border/70 pt-3">
              <span class="inline-flex items-center gap-1 font-mono text-[11px] tabular-nums text-fg-subtle">
                <Clock class="size-3" />
                {{ formatDate(project.modifiedAt || project.createdAt) }}
              </span>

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
          </article>
        </div>

        <!-- Compact Table View -->
        <div v-else class="overflow-hidden rounded-lg border border-border">
          <table class="w-full border-collapse text-left text-xs">
            <thead>
              <tr class="border-b border-border bg-toolbar text-[11px] text-fg-muted">
                <th class="px-3.5 py-2.5 font-medium">工程名称</th>
                <th class="px-3.5 py-2.5 font-medium">描述</th>
                <th class="px-3.5 py-2.5 font-medium w-24">版本</th>
                <th class="px-3.5 py-2.5 font-medium w-44">最近修改</th>
                <th class="px-3.5 py-2.5 font-medium w-28 text-right">操作</th>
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
                    <span>{{ project.name }}</span>
                    <span
                      v-if="workspace.currentProject?.id === project.id"
                      class="rounded border border-action/30 bg-action-soft px-1.5 py-0.25 text-[10px] font-medium text-action-soft-fg"
                    >
                      当前
                    </span>
                  </div>
                </td>
                <td class="px-3.5 py-2.5 text-fg-muted max-w-md truncate">{{ project.description || '—' }}</td>
                <td class="px-3.5 py-2.5 font-mono tabular-nums text-fg-subtle">
                  <span class="rounded border border-border bg-toolbar px-1.5 py-0.5 text-[10px]">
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
                  <UiButton
                    variant="primary"
                    size="xs"
                    :data-testid="`open-project-${project.id}`"
                    @click="handleOpen(project.id)"
                  >
                    <FolderOpen class="size-3" />
                    <span>打开</span>
                  </UiButton>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
    </div>
  </div>
</template>
