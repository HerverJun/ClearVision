<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue';
import { Search, Clock, Star, X, GripVertical, Plus, ChevronUp, ChevronDown } from 'lucide-vue-next';
import { searchOperators } from '@/engine/shared/operatorSearch.js';
import { getOperatorTypeDisplayName } from '@/engine/shared/operatorDisplayNames.js';
import OperatorIcon from '@/components/ui/OperatorIcon.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';
import { OPERATOR_DRAG_MIME } from '@/lib/canvasCoords';
import type { OperatorMetadata } from '@/types/studio';

const RECENT_STORAGE_KEY = 'cv_studio_recent_operators';
const FAVORITE_STORAGE_KEY = 'cv_studio_favorite_operators';

const props = withDefaults(
  defineProps<{
    operators: OperatorMetadata[];
    loading: boolean;
    readOnly?: boolean;
  }>(),
  {
    readOnly: false,
  }
);

const emit = defineEmits<{
  'add-operator': [operator: OperatorMetadata];
}>();

type RailSelection =
  | { kind: 'search' }
  | { kind: 'recent' }
  | { kind: 'favorites' }
  | { kind: 'category'; category: string };

const rootRef = ref<HTMLElement | null>(null);
const railScrollRef = ref<HTMLElement | null>(null);
const searchInputRef = ref<HTMLInputElement | null>(null);
const activeRail = ref<RailSelection | null>(null);
const query = ref('');
const canScrollTop = ref(false);
const canScrollBottom = ref(false);
let railResizeObserver: ResizeObserver | null = null;

function updateRailScrollHints(): void {
  const el = railScrollRef.value;
  if (!el) {
    canScrollTop.value = false;
    canScrollBottom.value = false;
    return;
  }
  const threshold = 4;
  canScrollTop.value = el.scrollTop > threshold;
  canScrollBottom.value = el.scrollTop + el.clientHeight < el.scrollHeight - threshold;
}

function loadStoredTypes(key: string): string[] {
  try {
    const raw = window.localStorage.getItem(key);
    if (!raw) return [];
    const parsed = JSON.parse(raw);
    return Array.isArray(parsed) ? parsed.filter((item): item is string => typeof item === 'string') : [];
  } catch {
    return [];
  }
}

function saveStoredTypes(key: string, values: string[]): void {
  try {
    window.localStorage.setItem(key, JSON.stringify(values));
  } catch {
    // ignore storage errors
  }
}

const recentTypes = ref<string[]>(loadStoredTypes(RECENT_STORAGE_KEY));
const favoriteTypes = ref<string[]>(loadStoredTypes(FAVORITE_STORAGE_KEY));

const favoriteSet = computed(() => new Set(favoriteTypes.value));

const operatorByType = computed(() => {
  const map = new Map<string, OperatorMetadata>();
  for (const op of props.operators) {
    map.set(op.type, op);
  }
  return map;
});

const categories = computed(() => {
  const map = new Map<string, OperatorMetadata[]>();
  for (const op of props.operators) {
    const cat = op.category || '未分类';
    const list = map.get(cat) ?? [];
    list.push(op);
    map.set(cat, list);
  }
  return Array.from(map.entries()).map(([category, items]) => ({
    category,
    shortLabel: shortenCategoryLabel(category),
    items,
  }));
});

function shortenCategoryLabel(category: string): string {
  const map: Record<string, string> = {
    图像预处理: '预处理',
    分割与区域: '分割',
    特征提取: '特征',
    匹配与定位: '定位',
    缺陷检测: '检测',
    标定与坐标: '标定',
    流程控制: '控制',
    逻辑工具: '逻辑',
    输出与辅助: '输出',
    '3D点云': '3D',
    AI推理: 'AI',
  };
  return map[category] || (category.length > 4 ? category.slice(0, 4) : category);
}

const flyoutTitle = computed(() => {
  if (!activeRail.value) return '';
  if (activeRail.value.kind === 'search') return '搜索全部算子';
  if (activeRail.value.kind === 'recent') return '最近使用';
  if (activeRail.value.kind === 'favorites') return '收藏算子';
  return activeRail.value.category;
});

const flyoutItems = computed<OperatorMetadata[]>(() => {
  const sel = activeRail.value;
  if (!sel) return [];

  let base: OperatorMetadata[];
  if (sel.kind === 'search') {
    base = props.operators;
  } else if (sel.kind === 'recent') {
    base = recentTypes.value
      .map((t) => operatorByType.value.get(t))
      .filter((op): op is OperatorMetadata => Boolean(op));
  } else if (sel.kind === 'favorites') {
    base = favoriteTypes.value
      .map((t) => operatorByType.value.get(t))
      .filter((op): op is OperatorMetadata => Boolean(op));
  } else {
    base = props.operators.filter((op) => (op.category || '未分类') === sel.category);
  }

  const q = query.value.trim();
  if (!q) return base;
  return searchOperators(base, q);
});

function isRailSelected(target: RailSelection): boolean {
  const current = activeRail.value;
  if (!current || current.kind !== target.kind) return false;
  if (current.kind === 'category' && target.kind === 'category') {
    return current.category === target.category;
  }
  return true;
}

async function toggleRail(target: RailSelection): Promise<void> {
  if (isRailSelected(target)) {
    activeRail.value = null;
    return;
  }
  activeRail.value = target;
  if (target.kind !== 'search') {
    query.value = '';
  }
  await nextTick();
  if (target.kind === 'search') {
    searchInputRef.value?.focus();
  }
}

function closeFlyout(): void {
  activeRail.value = null;
}

function recordRecent(type: string): void {
  const next = [type, ...recentTypes.value.filter((t) => t !== type)].slice(0, 12);
  recentTypes.value = next;
  saveStoredTypes(RECENT_STORAGE_KEY, next);
}

function toggleFavorite(type: string): void {
  const exists = favoriteSet.value.has(type);
  const next = exists
    ? favoriteTypes.value.filter((t) => t !== type)
    : [type, ...favoriteTypes.value];
  favoriteTypes.value = next;
  saveStoredTypes(FAVORITE_STORAGE_KEY, next);
}

function labelOf(op: OperatorMetadata): string {
  return op.displayName || getOperatorTypeDisplayName(op.type, op.type);
}

function handleClickAdd(op: OperatorMetadata): void {
  if (props.readOnly) return;
  recordRecent(op.type);
  emit('add-operator', op);
}

function handleDragStart(event: DragEvent, op: OperatorMetadata): void {
  if (props.readOnly || !event.dataTransfer) {
    event.preventDefault();
    return;
  }
  recordRecent(op.type);
  const payload = JSON.stringify(op);
  event.dataTransfer.effectAllowed = 'copy';
  event.dataTransfer.setData(OPERATOR_DRAG_MIME, payload);
  event.dataTransfer.setData('text/plain', op.type);
}

function handleDocumentPointerDown(event: MouseEvent): void {
  if (!activeRail.value) return;
  const target = event.target as Node | null;
  if (target && rootRef.value?.contains(target)) return;
  closeFlyout();
}

function handleDocumentKeyDown(event: KeyboardEvent): void {
  if (event.key === 'Escape' && activeRail.value) {
    closeFlyout();
  }
}

watch(
  () => categories.value.length,
  () => {
    void nextTick(updateRailScrollHints);
  }
);

onMounted(() => {
  document.addEventListener('mousedown', handleDocumentPointerDown);
  window.addEventListener('keydown', handleDocumentKeyDown);
  if (typeof ResizeObserver !== 'undefined' && railScrollRef.value) {
    railResizeObserver = new ResizeObserver(updateRailScrollHints);
    railResizeObserver.observe(railScrollRef.value);
  }
  void nextTick(updateRailScrollHints);
});

onUnmounted(() => {
  railResizeObserver?.disconnect();
  railResizeObserver = null;
  document.removeEventListener('mousedown', handleDocumentPointerDown);
  window.removeEventListener('keydown', handleDocumentKeyDown);
});
</script>

<template>
  <div ref="rootRef" class="relative flex h-full shrink-0">
    <!-- 78px Operator Category Icon Rail (Floating Island, 1080P comfortable scale) -->
    <aside
      class="cv-operator-rail cv-panel-surface relative flex h-full w-[78px] shrink-0 flex-col overflow-hidden rounded-xl border border-border bg-surface"
      aria-label="算子分类轨"
      data-testid="operator-rail"
    >
      <!-- Top Scroll Edge Effect -->
      <Transition name="cv-fade-edge">
        <div
          v-if="canScrollTop"
          aria-hidden="true"
          data-testid="operator-rail-scroll-top-hint"
          class="pointer-events-none absolute inset-x-0 top-0 z-10 flex h-6 items-start justify-center bg-gradient-to-b from-surface via-surface/90 to-transparent pt-0.5 text-fg-subtle"
        >
          <ChevronUp class="size-3" />
        </div>
      </Transition>

      <div
        ref="railScrollRef"
        class="flex-1 min-h-0 overflow-y-auto p-1.5 space-y-1 [scrollbar-width:none]"
        @scroll="updateRailScrollHints"
      >
        <!-- Quick Utilities: Search / Recent / Favorites -->
        <button
          type="button"
          class="flex w-full min-h-[50px] flex-col items-center justify-center gap-1 rounded-md border px-1 py-1 text-center transition-colors duration-100 cursor-pointer"
          :class="
            isRailSelected({ kind: 'search' })
              ? 'border-action/45 bg-action-soft text-action-soft-fg'
              : 'border-transparent text-fg-muted hover:border-border hover:bg-surface-2 hover:text-fg'
          "
          :aria-pressed="isRailSelected({ kind: 'search' })"
          data-testid="rail-btn-search"
          @click="toggleRail({ kind: 'search' })"
        >
          <Search class="size-4.5" />
          <span class="max-w-[66px] truncate text-xs font-semibold leading-tight">搜索</span>
        </button>

        <button
          type="button"
          class="flex w-full min-h-[50px] flex-col items-center justify-center gap-1 rounded-md border px-1 py-1 text-center transition-colors duration-100 cursor-pointer"
          :class="
            isRailSelected({ kind: 'recent' })
              ? 'border-action/45 bg-action-soft text-action-soft-fg'
              : 'border-transparent text-fg-muted hover:border-border hover:bg-surface-2 hover:text-fg'
          "
          :aria-pressed="isRailSelected({ kind: 'recent' })"
          data-testid="rail-btn-recent"
          @click="toggleRail({ kind: 'recent' })"
        >
          <Clock class="size-4.5" />
          <span class="max-w-[66px] truncate text-xs font-semibold leading-tight">最近</span>
        </button>

        <button
          type="button"
          class="flex w-full min-h-[50px] flex-col items-center justify-center gap-1 rounded-md border px-1 py-1 text-center transition-colors duration-100 cursor-pointer"
          :class="
            isRailSelected({ kind: 'favorites' })
              ? 'border-action/45 bg-action-soft text-action-soft-fg'
              : 'border-transparent text-fg-muted hover:border-border hover:bg-surface-2 hover:text-fg'
          "
          :aria-pressed="isRailSelected({ kind: 'favorites' })"
          data-testid="rail-btn-favorites"
          @click="toggleRail({ kind: 'favorites' })"
        >
          <Star class="size-4.5" />
          <span class="max-w-[66px] truncate text-xs font-semibold leading-tight">收藏</span>
        </button>

        <div class="my-1.5 h-px bg-border" aria-hidden="true" />

        <div v-if="loading" class="py-4 text-center text-xs text-fg-subtle">加载中</div>

        <!-- Built-in Category SVG Icons -->
        <UiTooltip
          v-for="cat in categories"
          :key="cat.category"
          :content="`${cat.category} (${cat.items.length})`"
          side="right"
        >
          <button
            type="button"
            class="flex w-full min-h-[50px] flex-col items-center justify-center gap-1 rounded-md border px-1 py-1 text-center transition-colors duration-100 cursor-pointer"
            :class="
              isRailSelected({ kind: 'category', category: cat.category })
                ? 'border-action/45 bg-action-soft text-action-soft-fg'
                : 'border-transparent text-fg-muted hover:border-border hover:bg-surface-2 hover:text-fg'
            "
            :aria-pressed="isRailSelected({ kind: 'category', category: cat.category })"
            :data-testid="`rail-category-${cat.category}`"
            @click="toggleRail({ kind: 'category', category: cat.category })"
          >
            <OperatorIcon
              kind="category"
              :category="cat.category"
              size="md"
              :monochrome="!isRailSelected({ kind: 'category', category: cat.category })"
            />
            <span class="max-w-[66px] truncate text-xs font-semibold leading-tight">
              {{ cat.shortLabel }}
            </span>
          </button>
        </UiTooltip>
      </div>

      <!-- Bottom Scroll Edge Effect -->
      <Transition name="cv-fade-edge">
        <div
          v-if="canScrollBottom"
          aria-hidden="true"
          data-testid="operator-rail-scroll-bottom-hint"
          class="pointer-events-none absolute inset-x-0 bottom-0 z-10 flex h-7 items-end justify-center bg-gradient-to-t from-surface via-surface/85 to-transparent pb-1.5 text-fg-subtle"
        >
          <ChevronDown class="size-3" />
        </div>
      </Transition>
    </aside>

    <!-- Floating Flyout Drawer (Overlays Without Compressing Canvas) -->
    <Transition name="cv-flyout">
      <section
        v-if="activeRail"
        class="cv-glass-popover absolute top-0 bottom-0 left-[86px] z-[var(--cv-z-flyout)] flex w-[min(420px,calc(100vw-110px))] flex-col overflow-hidden rounded-xl border border-border-strong/75"
        data-testid="operator-flyout"
        aria-label="算子选择抽屉"
      >
        <header class="flex shrink-0 items-start justify-between gap-2 border-b border-border bg-toolbar/40 px-4 py-3">
          <div class="min-w-0">
            <div class="text-xs font-medium text-fg-subtle">算子库 · 点击添加或拖拽至画布</div>
            <div class="mt-0.5 flex items-center gap-2">
              <h3 class="truncate text-[15px] font-semibold text-fg">{{ flyoutTitle }}</h3>
              <span class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-xs tabular-nums text-fg-muted">
                {{ flyoutItems.length }}
              </span>
            </div>
          </div>
          <button
            type="button"
            title="关闭 (Esc)"
            class="inline-flex size-8 shrink-0 items-center justify-center rounded-md border border-border bg-surface text-fg-muted hover:border-border-strong hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
            @click="closeFlyout"
          >
            <X class="size-4" />
          </button>
        </header>

        <div class="shrink-0 border-b border-border px-4 py-2.5">
          <div class="relative">
            <Search class="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-fg-subtle" />
            <input
              ref="searchInputRef"
              v-model="query"
              type="text"
              placeholder="搜索中文名称或算子类型..."
              data-testid="operator-search-input"
              class="h-9 w-full rounded-md border border-border bg-toolbar pl-9 pr-8 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
            />
            <button
              v-if="query"
              type="button"
              title="清空"
              class="absolute top-1/2 right-2 -translate-y-1/2 inline-flex size-5 items-center justify-center rounded text-fg-subtle hover:bg-surface-2 hover:text-fg cursor-pointer"
              @click="query = ''"
            >
              <X class="size-3.5" />
            </button>
          </div>
        </div>

        <div v-if="readOnly" class="shrink-0 border-b border-border bg-info-soft px-4 py-2 text-xs text-info-soft-fg" data-testid="operator-sidebar-readonly-hint">
          只读浏览模式：可查看算子列表，添加或拖入需工程师/管理员权限
        </div>

        <div class="flex-1 min-h-0 overflow-y-auto px-2.5 py-1.5">
          <div v-if="flyoutItems.length === 0" class="py-12 text-center text-[13px] text-fg-subtle">
            {{
              activeRail.kind === 'recent'
                ? '暂无最近使用的算子'
                : activeRail.kind === 'favorites'
                  ? '暂无收藏算子，可点击任意算子右侧星标收藏'
                  : '未找到匹配的算子'
            }}
          </div>

          <div v-else class="divide-y divide-border/70">
            <div
              v-for="op in flyoutItems"
              :key="op.type"
              :draggable="!readOnly"
              class="group flex items-center gap-2.5 px-2 py-2.5 transition-colors duration-100"
              :class="readOnly ? 'opacity-80 cursor-default' : 'hover:bg-surface-2 cursor-grab active:cursor-grabbing'"
              :data-operator-type="op.type"
              :data-testid="`flyout-operator-${op.type}`"
              @dragstart="(e) => handleDragStart(e, op)"
              @click="handleClickAdd(op)"
            >
              <GripVertical class="size-4 shrink-0 text-fg-subtle/60 group-hover:text-fg-muted" />
              <OperatorIcon
                :type="op.type"
                :category="op.category"
                size="md"
                badged
              />
              <div class="min-w-0 flex-1">
                <div class="flex items-center gap-1.5">
                  <strong class="truncate text-[13px] font-semibold text-fg">{{ labelOf(op) }}</strong>
                </div>
                <div class="mt-0.5 flex items-center gap-1.5 text-xs text-fg-subtle">
                  <span class="truncate font-mono">{{ op.type }}</span>
                  <span v-if="op.description" class="truncate">· {{ op.description }}</span>
                </div>
              </div>
              <div class="flex items-center gap-1 shrink-0">
                <button
                  type="button"
                  :title="favoriteSet.has(op.type) ? '取消收藏' : '收藏算子'"
                  class="inline-flex size-7 items-center justify-center rounded text-fg-subtle hover:bg-surface hover:text-warn transition-colors cursor-pointer"
                  :class="favoriteSet.has(op.type) && 'text-warn'"
                  @click.stop="toggleFavorite(op.type)"
                >
                  <Star class="size-4" :class="favoriteSet.has(op.type) && 'fill-current'" />
                </button>
                <span
                  v-if="!readOnly"
                  title="点击添加到画布"
                  class="inline-flex size-7 items-center justify-center rounded border border-transparent text-fg-subtle group-hover:border-action/25 group-hover:bg-action-soft group-hover:text-action transition-colors"
                >
                  <Plus class="size-4" />
                </span>
              </div>
            </div>
          </div>
        </div>
      </section>
    </Transition>
  </div>
</template>
