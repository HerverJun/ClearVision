<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch, type Component } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import {
  DialogContent,
  DialogDescription,
  DialogOverlay,
  DialogPortal,
  DialogRoot,
  DialogTitle,
} from 'reka-ui';
import {
  Bot,
  CornerDownLeft,
  FolderKanban,
  History,
  Layers,
  Maximize2,
  Moon,
  Play,
  RefreshCw,
  Save,
  Search,
  Server,
  Sparkles,
  Sun,
  Terminal,
  Trash2,
  Workflow,
} from 'lucide-vue-next';
import { searchOperators } from '@/engine/shared/operatorSearch.js';
import { getOperatorTypeDisplayName } from '@/engine/shared/operatorDisplayNames.js';
import OperatorIcon from '@/components/ui/OperatorIcon.vue';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import {
  SETTINGS_COMMAND_ENTRIES,
  canAccessSettingsTab,
} from '@/lib/settingsCatalog';
import { getCurrentTheme } from '@/lib/theme';
import { getCurrentUiStyle, toggleUiStyle, type StudioUiStyle } from '@/lib/uiStyle';
import { useDesktopWindow } from '@/lib/desktopWindow';
import { pushToast } from '@/lib/toast';

interface CommandEntry {
  id: string;
  group: string;
  label: string;
  subtitle?: string;
  keywords?: string;
  icon?: Component;
  operatorType?: string;
  operatorCategory?: string | null;
  shortcut?: string;
  run: () => void;
}

const props = defineProps<{
  open: boolean;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  'toggle-theme': [];
}>();

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const projectsStore = useProjectsStore();
const workspace = useWorkspaceStore();
const { state: desktop, invokeAppAction } = useDesktopWindow();

const query = ref('');
const activeIndex = ref(0);
const inputRef = ref<HTMLInputElement | null>(null);
const listRef = ref<HTMLElement | null>(null);
const currentTheme = ref<'dark' | 'light'>(getCurrentTheme());
const currentUiStyle = ref<StudioUiStyle>(getCurrentUiStyle());

function syncTheme(): void {
  currentTheme.value = getCurrentTheme();
  currentUiStyle.value = getCurrentUiStyle();
}

onMounted(() => {
  syncTheme();
  window.addEventListener('cv:theme-changed', syncTheme);
  window.addEventListener('cv:ui-style-changed', syncTheme);
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:theme-changed', syncTheme);
  window.removeEventListener('cv:ui-style-changed', syncTheme);
});

const isWorkspaceRoute = computed(() => route.name === 'workspace');
const canAddOperators = computed(
  () => isWorkspaceRoute.value && Boolean(workspace.currentProject) && (!auth.isAuthenticated || auth.canEditProject)
);

function close(): void {
  emit('update:open', false);
}

const baseEntries = computed<CommandEntry[]>(() => {
  const list: CommandEntry[] = [];

  if (isWorkspaceRoute.value && workspace.currentProject) {
    if (!auth.isAuthenticated || auth.canEditProject) {
      list.push({
        id: 'action-save',
        group: '当前工作台',
        label: '保存当前工程',
        subtitle: workspace.currentProject.name,
        keywords: 'save baocun 保存',
        icon: Save,
        shortcut: 'Ctrl+S',
        run: () => window.dispatchEvent(new CustomEvent('cv:workspace-save')),
      });
    }
    list.push({
      id: 'action-fit',
      group: '当前工作台',
      label: '适应画布视口',
      subtitle: '自动缩放并居中当前流程图',
      keywords: 'fit zoom 适应 居中',
      icon: Maximize2,
      run: () => window.dispatchEvent(new CustomEvent('cv:workspace-fit-canvas')),
    });
  }

  list.push(
    {
      id: 'nav-projects',
      group: '页面导航',
      label: '工程管理',
      subtitle: '浏览、创建、导入和导出视觉工程',
      keywords: 'projects gongcheng 工程',
      icon: FolderKanban,
      run: () => void router.push({ name: 'projects' }),
    },
    ...(workspace.currentProject
      ? [
          {
            id: 'nav-workspace',
            group: '页面导航',
            label: `流程工作台 · ${workspace.currentProject.name}`,
            subtitle: '返回当前打开工程的流程图与参数编辑',
            keywords: 'workspace flow liucheng 流程',
            icon: Workflow,
            run: () => {
              const targetId = workspace.currentProject?.id;
              if (targetId) void router.push({ name: 'workspace', params: { id: targetId } });
            },
          },
        ]
      : []),
    {
      id: 'nav-inspection',
      group: '页面导航',
      label: '实时检测',
      subtitle: '执行单次/连续检测并查看 OK/NG 判定结果',
      keywords: 'inspection run jiance 检测',
      icon: Play,
      run: () => void router.push({ name: 'inspection' }),
    },
    {
      id: 'nav-results',
      group: '页面导航',
      label: '历史追溯',
      subtitle: '查询检测记录、良率趋势、缺陷分布与证据包',
      keywords: 'results history zhuisu 追溯',
      icon: History,
      run: () => void router.push({ name: 'results' }),
    },
    {
      id: 'nav-stations',
      group: '页面导航',
      label: '工位监控',
      subtitle: '查看产线工站在线状态、部署包与指令回执',
      keywords: 'stations monitor jiankong 监控',
      icon: Server,
      run: () => void router.push({ name: 'stations' }),
    },
    {
      id: 'nav-unsupervised',
      group: '页面导航',
      label: '全局无监督模型库',
      subtitle: '免标注 OK 样本建库（黄金模板 / PatchCore / 颜色分布）与一键上画布',
      keywords: 'unsupervised model variation patchcore color 模型 无监督 建库 模板',
      icon: Layers,
      run: () => void router.push({ name: 'unsupervised' }),
    },
    {
      id: 'nav-ai',
      group: '页面导航',
      label: 'AI 视觉流程助手',
      subtitle: '上传样本图自动搭建与调试视觉流程',
      keywords: 'ai agent assistant 助手',
      icon: Bot,
      run: () => void router.push({ name: 'ai' }),
    }
  );

  for (const item of SETTINGS_COMMAND_ENTRIES) {
    if (auth.isAuthenticated && !canAccessSettingsTab(item.tab, auth.hasCapability)) {
      continue;
    }
    list.push({
      id: item.id,
      group: '系统设置',
      label: item.label,
      subtitle: item.subtitle,
      keywords: item.keywords,
      icon: item.icon,
      run: () =>
        void router.push({
          name: 'settings',
          query: item.section ? { tab: item.tab, section: item.section } : { tab: item.tab },
        }),
    });
  }

  for (const proj of projectsStore.projects.slice(0, 12)) {
    list.push({
      id: `proj-${proj.id}`,
      group: '打开工程',
      label: proj.name,
      subtitle: proj.description || proj.id,
      keywords: `project open ${proj.id}`,
      icon: FolderKanban,
      run: () => void router.push({ name: 'workspace', params: { id: proj.id } }),
    });
  }

  list.push(
    {
      id: 'action-theme',
      group: '外观与偏好',
      label: currentTheme.value === 'dark' ? '切换为浅色主题' : '切换为深色主题',
      subtitle: '实时切换 ClearVision 明暗主题',
      keywords: 'theme dark light zhuti 主题 深色 浅色',
      icon: currentTheme.value === 'dark' ? Sun : Moon,
      run: () => emit('toggle-theme'),
    },
    {
      id: 'action-ui-style',
      group: '外观与偏好',
      label: currentUiStyle.value === 'macos' ? '切换为经典工作台风格（回归稳定 UI）' : '切换为 Apple macOS 原生风格',
      subtitle: '即时在 macOS 侧栏玻璃美学与经典稳定顶栏之间切换',
      keywords: 'style macos apple classic fengge 风格 经典 回归',
      icon: Sparkles,
      run: () => {
        const next = toggleUiStyle();
        pushToast(next === 'macos' ? '已切换至 Apple macOS 原生风格' : '已切换至经典稳定工作台风格', 'info', 2200);
      },
    }
  );

  if (desktop.isDesktopHost) {
    list.push(
      {
        id: 'desktop-force-reload',
        group: '桌面窗口工具',
        label: '强制刷新（清除缓存）',
        subtitle: '清除 WebView2 磁盘缓存并重新加载工作台',
        keywords: 'reload refresh cache shuaxin 强制刷新 清缓存',
        icon: RefreshCw,
        shortcut: 'Ctrl+F5',
        run: () => {
          if (invokeAppAction('forceReload')) {
            pushToast('正在清除缓存并刷新界面...', 'info', 2000);
          }
        },
      },
      {
        id: 'desktop-clear-cache',
        group: '桌面窗口工具',
        label: '清除 WebView2 缓存',
        subtitle: '清理本地磁盘资源缓存（不重新加载页面）',
        keywords: 'cache clear huancun 清除缓存',
        icon: Trash2,
        run: () => {
          if (invokeAppAction('clearCache')) {
            pushToast('已请求清除 WebView2 磁盘缓存', 'success', 2200);
          }
        },
      }
    );

    if (desktop.isDebug) {
      list.push({
        id: 'desktop-open-devtools',
        group: '桌面窗口工具',
        label: '打开开发者工具',
        subtitle: '仅调试版可用：启动 WebView2 DevTools',
        keywords: 'devtools inspect debug kaifazhe 开发者工具 调试',
        icon: Terminal,
        shortcut: 'F12',
        run: () => {
          invokeAppAction('openDevTools');
        },
      });
    }
  }

  return list;
});

const filteredEntries = computed<CommandEntry[]>(() => {
  const q = query.value.trim();
  const qLower = q.toLowerCase();

  const matchedBase = !qLower
    ? baseEntries.value.slice(0, 16)
    : baseEntries.value.filter(
        (item) =>
          item.label.toLowerCase().includes(qLower) ||
          (item.subtitle ?? '').toLowerCase().includes(qLower) ||
          (item.keywords ?? '').toLowerCase().includes(qLower)
      );

  if (!canAddOperators.value || workspace.operators.length === 0) {
    return matchedBase.slice(0, 24);
  }

  const matchedOps = q
    ? searchOperators(workspace.operators, q).slice(0, 12)
    : workspace.operators.slice(0, 6);

  const opEntries: CommandEntry[] = matchedOps.map((op) => ({
    id: `add-op-${op.type}`,
    group: '添加算子到画布',
    label: op.displayName || getOperatorTypeDisplayName(op.type, op.type),
    subtitle: `${op.type}${op.category ? ` · ${op.category}` : ''}`,
    operatorType: op.type,
    operatorCategory: op.category ?? null,
    run: () => window.dispatchEvent(new CustomEvent('cv:workspace-add-operator', { detail: op })),
  }));

  return q ? [...opEntries, ...matchedBase].slice(0, 24) : [...matchedBase.slice(0, 12), ...opEntries];
});

const groupedEntries = computed(() => {
  const groups: Array<{ group: string; items: Array<{ entry: CommandEntry; flatIndex: number }> }> = [];
  const map = new Map<string, Array<{ entry: CommandEntry; flatIndex: number }>>();
  filteredEntries.value.forEach((entry, flatIndex) => {
    let bucket = map.get(entry.group);
    if (!bucket) {
      bucket = [];
      map.set(entry.group, bucket);
      groups.push({ group: entry.group, items: bucket });
    }
    bucket.push({ entry, flatIndex });
  });
  return groups;
});

watch(
  () => props.open,
  async (opened) => {
    if (!opened) return;
    syncTheme();
    query.value = '';
    activeIndex.value = 0;
    if (projectsStore.projects.length === 0) {
      void projectsStore.fetchProjects().catch(() => {});
    }
    await nextTick();
    inputRef.value?.focus();
  }
);

watch(query, () => {
  activeIndex.value = 0;
});

watch(activeIndex, async (idx) => {
  if (!props.open) return;
  await nextTick();
  const target = listRef.value?.querySelector<HTMLElement>(`[data-cmd-index="${idx}"]`);
  target?.scrollIntoView?.({ block: 'nearest' });
});

function executeEntry(entry: CommandEntry): void {
  close();
  void nextTick(() => entry.run());
}

function splitHighlightedLabel(text: string): Array<{ text: string; hit: boolean }> {
  const q = query.value.trim();
  if (!q) return [{ text, hit: false }];
  const lower = text.toLowerCase();
  const qLower = q.toLowerCase();
  const idx = lower.indexOf(qLower);
  if (idx < 0) return [{ text, hit: false }];
  const parts: Array<{ text: string; hit: boolean }> = [];
  if (idx > 0) parts.push({ text: text.slice(0, idx), hit: false });
  parts.push({ text: text.slice(idx, idx + q.length), hit: true });
  if (idx + q.length < text.length) parts.push({ text: text.slice(idx + q.length), hit: false });
  return parts;
}

function handleInputKeydown(event: KeyboardEvent): void {
  const total = filteredEntries.value.length;
  if (total === 0) return;
  if (event.key === 'ArrowDown') {
    event.preventDefault();
    activeIndex.value = (activeIndex.value + 1) % total;
  } else if (event.key === 'ArrowUp') {
    event.preventDefault();
    activeIndex.value = (activeIndex.value - 1 + total) % total;
  } else if (event.key === 'Enter') {
    event.preventDefault();
    const target = filteredEntries.value[activeIndex.value];
    if (target) executeEntry(target);
  }
}
</script>

<template>
  <DialogRoot :open="open" @update:open="(v) => emit('update:open', v)">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
      <!-- Compact Command Palette inspired by Emirhan Albayrak "Command Palette" (MIT, https://21st.dev/@emiralbayrak038/components/command-palette) -->
      <DialogContent
        class="cv-dialog-anim cv-glass-popover fixed top-[14%] left-1/2 z-[var(--cv-z-modal)] flex w-[min(640px,calc(100vw-24px))] max-h-[68vh] -translate-x-1/2 flex-col overflow-hidden rounded-2xl border border-border-strong/80 focus:outline-none"
        data-testid="command-palette-dialog"
      >
        <DialogTitle class="sr-only">全局命令面板</DialogTitle>
        <DialogDescription class="sr-only">搜索页面、设置、工程或算子并通过键盘快速执行</DialogDescription>

        <!-- Spotlight Search Header -->
        <div class="flex items-center gap-2.5 border-b border-[var(--cv-hairline)] px-4 py-3">
          <Search class="size-[17px] shrink-0 text-fg-subtle" />
          <input
            ref="inputRef"
            v-model="query"
            type="text"
            :placeholder="canAddOperators ? '搜索算子添加到画布、切换工程、直达页面或设置...' : '搜索页面、系统设置、工程或快捷操作...'"
            data-testid="command-palette-input"
            class="flex-1 bg-transparent text-[14.5px] text-fg placeholder:text-fg-subtle focus:outline-none"
            @keydown="handleInputKeydown"
          />
          <kbd class="rounded-md border border-border bg-surface px-1.5 py-0.5 font-mono text-[10.5px] text-fg-muted dark:border-white/12 dark:bg-white/8">Esc</kbd>
        </div>

        <!-- Results List -->
        <div ref="listRef" class="flex-1 min-h-0 overflow-y-auto p-1.5" data-testid="command-palette-list">
          <div v-if="filteredEntries.length === 0" class="py-12 text-center text-[13px] text-fg-subtle">
            未找到匹配「{{ query }}」的命令或算子
          </div>

          <div v-else class="space-y-2.5">
            <div v-for="section in groupedEntries" :key="section.group">
              <div class="px-2.5 pt-1 pb-1 text-[11px] font-semibold tracking-wider text-fg-subtle">
                {{ section.group }}
              </div>
              <div class="space-y-0.5">
                <button
                  v-for="{ entry, flatIndex } in section.items"
                  :key="entry.id"
                  type="button"
                  :data-cmd-index="flatIndex"
                  :data-testid="`cmd-item-${entry.id}`"
                  class="relative flex w-full items-center justify-between gap-3 rounded-lg px-2.5 py-2 text-left transition-colors duration-100 cursor-pointer"
                  :class="
                    flatIndex === activeIndex
                      ? 'bg-action-soft text-action-soft-fg ring-1 ring-inset ring-action/20 dark:bg-action/18'
                      : 'text-fg hover:bg-surface-hover/65'
                  "
                  @mouseenter="activeIndex = flatIndex"
                  @click="executeEntry(entry)"
                >
                  <div class="flex min-w-0 items-center gap-2.5">
                    <span class="grid size-6 shrink-0 place-items-center rounded-md bg-toolbar/80">
                      <OperatorIcon
                        v-if="entry.operatorType"
                        :type="entry.operatorType"
                        :category="entry.operatorCategory"
                        size="sm"
                        badged
                      />
                      <component
                        v-else-if="entry.icon"
                        :is="entry.icon"
                        class="size-3.5 shrink-0"
                        :class="flatIndex === activeIndex ? 'text-action' : 'text-fg-muted'"
                      />
                    </span>
                    <div class="min-w-0">
                      <div class="truncate text-[13px] font-medium">
                        <template v-for="(seg, sIdx) in splitHighlightedLabel(entry.label)" :key="sIdx">
                          <mark
                            v-if="seg.hit"
                            class="rounded-xs bg-action/20 px-0.5 font-semibold text-action dark:bg-action/30 dark:text-[#7ac0ff]"
                          >{{ seg.text }}</mark>
                          <span v-else>{{ seg.text }}</span>
                        </template>
                      </div>
                      <div v-if="entry.subtitle" class="truncate text-[11.5px] text-fg-subtle">
                        {{ entry.subtitle }}
                      </div>
                    </div>
                  </div>
                  <div class="flex shrink-0 items-center gap-1.5">
                    <kbd
                      v-if="entry.shortcut"
                      class="rounded-md border border-border bg-surface px-1.5 py-0.5 font-mono text-[10px] text-fg-muted dark:border-white/12 dark:bg-white/8"
                    >
                      {{ entry.shortcut }}
                    </kbd>
                    <CornerDownLeft v-if="flatIndex === activeIndex" class="size-3.5 text-action" />
                  </div>
                </button>
              </div>
            </div>
          </div>
        </div>

        <!-- Keyboard Footer Hint -->
        <footer class="flex shrink-0 items-center justify-between border-t border-[var(--cv-hairline)] bg-toolbar/40 px-4 py-2 text-[11.5px] text-fg-subtle">
          <div class="flex items-center gap-3">
            <span class="inline-flex items-center gap-1.5"><kbd class="rounded border border-border bg-surface px-1 py-0.25 font-mono text-[10px] text-fg-muted dark:border-white/12 dark:bg-white/8">↑↓</kbd> 选择</span>
            <span class="inline-flex items-center gap-1.5"><kbd class="rounded border border-border bg-surface px-1 py-0.25 font-mono text-[10px] text-fg-muted dark:border-white/12 dark:bg-white/8">Enter</kbd> 执行</span>
          </div>
          <span class="font-mono tabular-nums">{{ filteredEntries.length }} 项匹配</span>
        </footer>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
