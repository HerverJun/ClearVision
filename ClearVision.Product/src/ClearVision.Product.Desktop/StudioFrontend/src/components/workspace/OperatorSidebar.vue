<script setup lang="ts">
import { computed, ref } from 'vue';
import { Search, ChevronDown, ChevronRight, Plus } from 'lucide-vue-next';
import { searchOperators } from '@legacy/shared/operatorSearch.js';
import { getOperatorTypeDisplayName } from '@legacy/shared/operatorDisplayNames.js';
import type { OperatorMetadata } from '@/types/studio';

const props = defineProps<{
  operators: OperatorMetadata[];
  loading: boolean;
}>();

const emit = defineEmits<{
  'add-operator': [operator: OperatorMetadata];
}>();

const query = ref('');
const collapsedCategories = ref<Set<string>>(new Set());

const filteredOperators = computed(() => {
  const q = query.value.trim();
  if (!q) return props.operators;
  return searchOperators(props.operators, q);
});

const groupedOperators = computed(() => {
  const groups = new Map<string, OperatorMetadata[]>();
  for (const op of filteredOperators.value) {
    const category = op.category || '未分类';
    const list = groups.get(category) ?? [];
    list.push(op);
    groups.set(category, list);
  }
  return Array.from(groups.entries()).map(([category, items]) => ({ category, items }));
});

function toggleCategory(category: string): void {
  const next = new Set(collapsedCategories.value);
  if (next.has(category)) {
    next.delete(category);
  } else {
    next.add(category);
  }
  collapsedCategories.value = next;
}

function isExpanded(category: string): boolean {
  if (query.value.trim()) return true;
  return !collapsedCategories.value.has(category);
}

function labelOf(op: OperatorMetadata): string {
  return op.displayName || getOperatorTypeDisplayName(op.type, op.type);
}
</script>

<template>
  <aside class="flex h-full flex-col bg-surface">
    <div class="border-b border-border p-2">
      <div class="mb-1.5 flex items-center justify-between">
        <span class="text-[11px] font-semibold uppercase tracking-wider text-fg-subtle">算子库</span>
        <span class="text-[11px] tabular-nums text-fg-subtle">{{ filteredOperators.length }}</span>
      </div>
      <div class="relative">
        <Search class="pointer-events-none absolute top-1/2 left-2 size-3.5 -translate-y-1/2 text-fg-subtle" />
        <input
          v-model="query"
          type="text"
          placeholder="搜索中文名 / 算子类型..."
          data-testid="operator-search-input"
          class="h-7 w-full rounded border border-border bg-bg pl-7 pr-2 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none"
        />
      </div>
    </div>

    <div class="flex-1 overflow-y-auto p-1.5">
      <div v-if="loading" class="p-3 text-center text-xs text-fg-subtle">正在加载算子目录...</div>
      <div v-else-if="groupedOperators.length === 0" class="p-3 text-center text-xs text-fg-subtle">
        无匹配算子
      </div>
      <div v-else class="space-y-1">
        <section v-for="group in groupedOperators" :key="group.category">
          <button
            type="button"
            class="flex h-6 w-full items-center justify-between rounded px-1.5 text-[11px] font-medium text-fg-muted hover:bg-surface-2 hover:text-fg cursor-pointer"
            @click="toggleCategory(group.category)"
          >
            <span class="flex items-center gap-1 truncate">
              <ChevronDown v-if="isExpanded(group.category)" class="size-3 shrink-0" />
              <ChevronRight v-else class="size-3 shrink-0" />
              <span class="truncate">{{ group.category }}</span>
            </span>
            <span class="tabular-nums text-fg-subtle">{{ group.items.length }}</span>
          </button>

          <div v-if="isExpanded(group.category)" class="mt-0.5 space-y-0.5 pl-2">
            <button
              v-for="op in group.items"
              :key="op.type"
              type="button"
              class="group flex h-7 w-full items-center justify-between rounded px-2 text-left text-xs text-fg hover:bg-surface-2 cursor-pointer"
              :title="op.description || op.type"
              @click="emit('add-operator', op)"
            >
              <span class="truncate">{{ labelOf(op) }}</span>
              <Plus class="size-3 shrink-0 text-fg-subtle opacity-0 transition-opacity group-hover:opacity-100 group-hover:text-action" />
            </button>
          </div>
        </section>
      </div>
    </div>
  </aside>
</template>
