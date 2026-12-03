<script setup lang="ts">
import { ref, computed } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { Sun, Moon, ArrowLeftRight, FolderKanban, Workflow, LogOut, User } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import UiButton from '@/components/ui/UiButton.vue';

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const workspace = useWorkspaceStore();

const theme = ref<'dark' | 'light'>(
  document.documentElement.dataset.theme === 'light' ? 'light' : 'dark'
);

const isWorkspaceActive = computed(() => route.name === 'workspace');
const isProjectsActive = computed(() => route.name === 'projects');

function toggleTheme(): void {
  const next = theme.value === 'dark' ? 'light' : 'dark';
  theme.value = next;
  document.documentElement.dataset.theme = next;
  document.documentElement.style.colorScheme = next;
  document.documentElement.classList.toggle('dark', next === 'dark');
  try {
    window.localStorage.setItem('cv_theme', next);
  } catch {
    // ignore
  }
  window.dispatchEvent(new CustomEvent('cv:theme-changed', { detail: { theme: next } }));
}

function switchToLegacyFrontend(): void {
  window.location.assign('/index.html');
}

async function handleLogout(): Promise<void> {
  await auth.logout();
  await router.replace({ name: 'login' });
}
</script>

<template>
  <div class="flex h-full w-full flex-col bg-bg text-fg">
    <header class="flex h-10 shrink-0 items-center justify-between border-b border-border bg-surface px-3">
      <div class="flex items-center gap-3 min-w-0">
        <div class="flex items-center gap-2 select-none">
          <span class="size-2.5 rounded-sm bg-brand inline-block" />
          <span class="text-sm font-semibold tracking-tight text-fg">ClearVision</span>
          <span class="rounded bg-action-soft px-1.5 py-0.5 text-[10px] font-medium text-action">
            Studio 试用
          </span>
        </div>

        <nav class="flex items-center gap-1" aria-label="主导航">
          <button
            type="button"
            class="inline-flex h-7 items-center gap-1.5 rounded px-2.5 text-xs font-medium transition-colors cursor-pointer"
            :class="isProjectsActive ? 'bg-action-soft text-action' : 'text-fg-muted hover:text-fg hover:bg-surface-2'"
            @click="router.push({ name: 'projects' })"
          >
            <FolderKanban class="size-3.5" />
            <span>工程</span>
          </button>
          <button
            type="button"
            class="inline-flex h-7 items-center gap-1.5 rounded px-2.5 text-xs font-medium transition-colors cursor-pointer disabled:opacity-40"
            :disabled="!workspace.currentProject"
            :class="isWorkspaceActive ? 'bg-action-soft text-action' : 'text-fg-muted hover:text-fg hover:bg-surface-2'"
            @click="workspace.currentProject && router.push({ name: 'workspace', params: { id: workspace.currentProject.id } })"
          >
            <Workflow class="size-3.5" />
            <span>流程工作台</span>
          </button>
        </nav>
      </div>

      <div class="flex items-center gap-2">
        <UiButton
          variant="secondary"
          size="xs"
          title="切回旧版正式前端 (/index.html)"
          data-testid="btn-switch-legacy"
          @click="switchToLegacyFrontend"
        >
          <ArrowLeftRight class="size-3" />
          <span>切回旧入口</span>
        </UiButton>

        <UiButton
          variant="ghost"
          size="xs"
          :title="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
          data-testid="btn-toggle-theme"
          @click="toggleTheme"
        >
          <Sun v-if="theme === 'dark'" class="size-3.5" />
          <Moon v-else class="size-3.5" />
        </UiButton>

        <div class="flex items-center gap-1.5 border-l border-border pl-2 text-xs text-fg-muted">
          <User class="size-3.5" />
          <span class="max-w-28 truncate">{{ auth.user?.displayName || auth.user?.username || '--' }}</span>
          <UiButton variant="ghost" size="xs" title="退出登录" @click="handleLogout">
            <LogOut class="size-3" />
          </UiButton>
        </div>
      </div>
    </header>

    <main class="flex-1 min-h-0 overflow-hidden">
      <slot />
    </main>

    <footer class="flex h-6 shrink-0 items-center justify-between border-t border-border bg-surface px-3 text-[11px] text-fg-subtle">
      <div class="flex items-center gap-3">
        <span>入口: <code class="font-mono text-fg-muted">/app/index.html</code></span>
        <span v-if="workspace.currentProject" class="tabular-nums">
          工程: <strong class="font-medium text-fg-muted">{{ workspace.currentProject.name }}</strong>
          <span v-if="workspace.persistenceRevision !== null" class="ml-1.5 text-action">
            rev #{{ workspace.persistenceRevision }}
          </span>
        </span>
      </div>
      <div class="flex items-center gap-2">
        <span v-if="workspace.dirty" class="text-warn">● 有未保存修改</span>
        <span v-else-if="workspace.currentProject" class="text-ok">● 已同步</span>
      </div>
    </footer>
  </div>
</template>
