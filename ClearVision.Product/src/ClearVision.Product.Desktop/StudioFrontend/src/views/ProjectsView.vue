<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useRouter } from 'vue-router';
import { Search, RefreshCw, FolderOpen, Clock } from 'lucide-vue-next';
import { useWorkspaceStore } from '@/stores/workspace';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';

const router = useRouter();
const workspace = useWorkspaceStore();
const keyword = ref('');
const loadError = ref('');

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

onMounted(() => {
  void refresh();
});
</script>

<template>
  <div class="flex h-full flex-col overflow-hidden bg-bg">
    <div class="flex items-center justify-between border-b border-border bg-surface px-4 py-2.5">
      <div>
        <h1 class="text-sm font-semibold text-fg">已有工程</h1>
        <p class="text-[11px] text-fg-subtle">
          选择一个已有工程进入新版流程工作台（垂直切片验证：打开 → 改参 → 预览 → 保存 → 切回旧入口核对）
        </p>
      </div>
      <div class="flex items-center gap-2">
        <div class="relative w-60">
          <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
          <input
            v-model="keyword"
            type="text"
            placeholder="搜索工程名称 / 描述..."
            class="h-7 w-full rounded border border-border bg-bg pl-8 pr-2 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none"
          />
        </div>
        <UiButton variant="secondary" size="sm" :disabled="workspace.loadingProjects" @click="refresh">
          <RefreshCw class="size-3.5" :class="workspace.loadingProjects && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>
      </div>
    </div>

    <div class="flex-1 overflow-y-auto p-4">
      <div v-if="loadError" class="mb-3 rounded border border-ng/40 bg-ng-soft px-3 py-2 text-xs text-ng">
        {{ loadError }}
      </div>

      <div v-if="workspace.loadingProjects && workspace.projects.length === 0" class="py-12 text-center text-xs text-fg-subtle">
        正在读取工程列表...
      </div>

      <div v-else-if="filteredProjects.length === 0" class="py-12 text-center text-xs text-fg-subtle">
        当前没有可打开的工程。你可以先在旧入口创建或导入一个示例工程。
      </div>

      <div v-else class="overflow-hidden rounded-md border border-border bg-surface">
        <table class="w-full border-collapse text-left text-xs">
          <thead>
            <tr class="border-b border-border bg-surface-2/70 text-[11px] text-fg-muted">
              <th class="px-3 py-2 font-medium">工程名称</th>
              <th class="px-3 py-2 font-medium">描述</th>
              <th class="px-3 py-2 font-medium w-24">版本</th>
              <th class="px-3 py-2 font-medium w-44">最近修改</th>
              <th class="px-3 py-2 font-medium w-28 text-right">操作</th>
            </tr>
          </thead>
          <tbody class="divide-y divide-border/70">
            <tr
              v-for="project in filteredProjects"
              :key="project.id"
              class="hover:bg-surface-2/50 transition-colors"
              :data-project-id="project.id"
            >
              <td class="px-3 py-2 font-medium text-fg">{{ project.name }}</td>
              <td class="px-3 py-2 text-fg-muted max-w-md truncate">{{ project.description || '—' }}</td>
              <td class="px-3 py-2 font-mono tabular-nums text-fg-subtle">
                {{ project.persistenceRevision !== undefined ? `rev #${project.persistenceRevision}` : project.version || '1.0' }}
              </td>
              <td class="px-3 py-2 font-mono tabular-nums text-fg-subtle">
                <span class="inline-flex items-center gap-1">
                  <Clock class="size-3" />
                  {{ formatDate(project.modifiedAt || project.createdAt) }}
                </span>
              </td>
              <td class="px-3 py-2 text-right">
                <UiButton
                  variant="primary"
                  size="xs"
                  :data-testid="`open-project-${project.id}`"
                  @click="handleOpen(project.id)"
                >
                  <FolderOpen class="size-3" />
                  打开
                </UiButton>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
  </div>
</template>
