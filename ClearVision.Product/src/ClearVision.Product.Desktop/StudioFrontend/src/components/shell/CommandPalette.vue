<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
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
  Cable,
  Camera,
  CornerDownLeft,
  Cpu,
  Database,
  FolderKanban,
  HardDrive,
  History,
  Maximize2,
  Moon,
  Network,
  Play,
  PlusCircle,
  Radio,
  Save,
  Search,
  Server,
  Settings,
  ShieldCheck,
  SlidersHorizontal,
  Sun,
  Users,
  Workflow,
  type LucideIcon,
} from 'lucide-vue-next';
import { searchOperators } from '@/engine/shared/operatorSearch.js';
import { getOperatorTypeDisplayName } from '@/engine/shared/operatorDisplayNames.js';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import { getCurrentTheme } from '@/lib/theme';

interface CommandEntry {
  id: string;
  group: string;
  label: string;
  subtitle?: string;
  keywords?: string;
  icon: LucideIcon;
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

const query = ref('');
const activeIndex = ref(0);
const inputRef = ref<HTMLInputElement | null>(null);
const currentTheme = ref<'dark' | 'light'>(getCurrentTheme());

function syncTheme(): void {
  currentTheme.value = getCurrentTheme();
}

onMounted(() => {
  syncTheme();
  window.addEventListener('cv:theme-changed', syncTheme);
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:theme-changed', syncTheme);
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
      id: 'nav-ai',
      group: '页面导航',
      label: 'AI 视觉流程助手',
      subtitle: '上传样本图自动搭建与调试视觉流程',
      keywords: 'ai agent assistant 助手',
      icon: Bot,
      run: () => void router.push({ name: 'ai' }),
    }
  );

  const settingsTabs: Array<{ id: string; label: string; sub: string; icon: LucideIcon; kw: string }> = [
    { id: 'general', label: '设置 · 常规设置', sub: '软件标题、外观主题与重置', icon: SlidersHorizontal, kw: 'general theme zhuti' },
    { id: 'camera', label: '设置 · 相机管理', sub: '设备发现、绑定、参数与标定', icon: Camera, kw: 'camera xiangji 相机' },
    { id: 'plc', label: '设置 · PLC 通讯', sub: 'Modbus/S7/MC/FINS 协议与地址映射', icon: Cpu, kw: 'plc modbus s7 fins' },
    { id: 'tcp', label: '设置 · TCP 通讯', sub: '客户端/服务端配置与收发调试', icon: Network, kw: 'tcp socket' },
    { id: 'resources', label: '设置 · 设备资源 Profile', sub: 'Modbus / 通用 PLC 白名单与串口 Profile', icon: Cable, kw: 'resources profile modbus serial 串口 白名单 资源' },
    { id: 'station', label: '设置 · 工站通讯', sub: '监听入口、本机同步与 Token', icon: Radio, kw: 'station token' },
    { id: 'runtime', label: '设置 · 生产运行保护', sub: '连续 NG 停机与缺料超时保护', icon: ShieldCheck, kw: 'runtime ng baohu' },
    { id: 'storage', label: '设置 · 文件存储', sub: '图像保存目录与磁盘空间检测', icon: HardDrive, kw: 'storage disk cunchu' },
    { id: 'ai', label: '设置 · AI 模型', sub: '服务商、模型发现与路由配置', icon: Settings, kw: 'ai model llm' },
    { id: 'users', label: '设置 · 用户管理', sub: '账号角色与登录安全策略', icon: Users, kw: 'users role yonghu' },
    { id: 'database', label: '设置 · 数据库维护', sub: '健康检查、备份恢复与清理', icon: Database, kw: 'database sqlite backup' },
  ];

  for (const tab of settingsTabs) {
    list.push({
      id: `settings-${tab.id}`,
      group: '系统设置',
      label: tab.label,
      subtitle: tab.sub,
      keywords: `settings shezhi 设置 ${tab.kw}`,
      icon: tab.icon,
      run: () => void router.push({ name: 'settings', query: { tab: tab.id } }),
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

  list.push({
    id: 'action-theme',
    group: '外观与偏好',
    label: currentTheme.value === 'dark' ? '切换为浅色主题' : '切换为深色主题',
    subtitle: '实时切换 ClearVision 明暗主题',
    keywords: 'theme dark light zhuti 主题 深色 浅色',
    icon: currentTheme.value === 'dark' ? Sun : Moon,
    run: () => emit('toggle-theme'),
  });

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
    icon: PlusCircle,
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

function executeEntry(entry: CommandEntry): void {
  close();
  void nextTick(() => entry.run());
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
      <DialogOverlay class="cv-overlay-anim fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
      <DialogContent
        class="cv-dialog-anim fixed top-[18%] left-1/2 z-[160] flex w-[min(640px,calc(100vw-24px))] max-h-[68vh] -translate-x-1/2 flex-col overflow-hidden rounded-xl border border-border-strong bg-surface cv-shadow-float focus:outline-none"
        data-testid="command-palette-dialog"
      >
        <DialogTitle class="sr-only">全局命令面板</DialogTitle>
        <DialogDescription class="sr-only">搜索页面、设置、工程或算子并通过键盘快速执行</DialogDescription>

        <!-- Search Header -->
        <div class="flex items-center gap-2.5 border-b border-border px-4 py-3">
          <Search class="size-4.5 shrink-0 text-action" />
          <input
            ref="inputRef"
            v-model="query"
            type="text"
            :placeholder="canAddOperators ? '搜索算子添加到画布、切换工程、直达页面或设置...' : '搜索页面、系统设置、工程或快捷操作...'"
            data-testid="command-palette-input"
            class="flex-1 bg-transparent text-sm text-fg placeholder:text-fg-subtle focus:outline-none"
            @keydown="handleInputKeydown"
          />
          <kbd class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-xs text-fg-subtle">Esc</kbd>
        </div>

        <!-- Results List -->
        <div class="flex-1 min-h-0 overflow-y-auto p-2" data-testid="command-palette-list">
          <div v-if="filteredEntries.length === 0" class="py-12 text-center text-[13px] text-fg-subtle">
            未找到匹配「{{ query }}」的命令或算子
          </div>

          <div v-else class="space-y-2.5">
            <div v-for="section in groupedEntries" :key="section.group">
              <div class="px-2.5 py-1 text-xs font-semibold text-fg-subtle">
                {{ section.group }}
              </div>
              <div class="space-y-0.5">
                <button
                  v-for="{ entry, flatIndex } in section.items"
                  :key="entry.id"
                  type="button"
                  :data-testid="`cmd-item-${entry.id}`"
                  class="flex w-full items-center justify-between gap-3 rounded-lg px-3 py-2 text-left transition-colors cursor-pointer"
                  :class="
                    flatIndex === activeIndex
                      ? 'bg-action-soft text-action-soft-fg'
                      : 'text-fg hover:bg-surface-2'
                  "
                  @mouseenter="activeIndex = flatIndex"
                  @click="executeEntry(entry)"
                >
                  <div class="flex min-w-0 items-center gap-2.5">
                    <component
                      :is="entry.icon"
                      class="size-4 shrink-0"
                      :class="flatIndex === activeIndex ? 'text-action' : 'text-fg-muted'"
                    />
                    <div class="min-w-0">
                      <div class="truncate text-[13px] font-medium">{{ entry.label }}</div>
                      <div v-if="entry.subtitle" class="truncate text-xs text-fg-subtle">
                        {{ entry.subtitle }}
                      </div>
                    </div>
                  </div>
                  <div class="flex shrink-0 items-center gap-1.5">
                    <kbd
                      v-if="entry.shortcut"
                      class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-xs text-fg-muted"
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
        <footer class="flex shrink-0 items-center justify-between border-t border-border bg-toolbar/60 px-4 py-2 text-xs text-fg-subtle">
          <div class="flex items-center gap-3">
            <span><kbd class="rounded border border-border bg-surface px-1 py-0.25 font-mono">↑↓</kbd> 选择</span>
            <span><kbd class="rounded border border-border bg-surface px-1 py-0.25 font-mono">Enter</kbd> 执行</span>
          </div>
          <span>{{ filteredEntries.length }} 项匹配</span>
        </footer>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
