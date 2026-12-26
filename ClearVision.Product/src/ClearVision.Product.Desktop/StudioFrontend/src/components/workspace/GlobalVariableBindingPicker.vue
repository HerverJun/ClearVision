<script lang="ts">
import type { InjectionKey, Ref } from 'vue';

export const GVAR_DIALOG_PORTAL_TARGET_KEY: InjectionKey<Ref<HTMLElement | null>> = Symbol('cv-gvar-dialog-portal');
</script>

<script setup lang="ts">
import { computed, inject, ref, watch } from 'vue';
import { PopoverContent, PopoverPortal, PopoverRoot, PopoverTrigger } from 'reka-ui';
import { Check, ChevronDown, Plus, Search, X } from 'lucide-vue-next';

export interface GroupedBindingOption {
  key: string;
  groupId: string;
  groupLabel: string;
  label: string;
  subLabel?: string;
  typeColor: string;
  typeLabel: string;
  badge?: string;
  badgeTone?: 'action' | 'warn';
  disabled?: boolean;
}

const props = withDefaults(
  defineProps<{
    options: GroupedBindingOption[];
    selectedKey?: string;
    triggerLabel: string;
    triggerSubLabel?: string;
    triggerTypeColor?: string;
    triggerTone?: 'default' | 'bound' | 'invalid';
    buttonMode?: 'select' | 'add';
    searchPlaceholder?: string;
    emptyText?: string;
    clearLabel?: string;
    disabled?: boolean;
    testId?: string;
    optionTestIdPrefix?: string;
  }>(),
  {
    selectedKey: '',
    triggerSubLabel: '',
    triggerTypeColor: '',
    triggerTone: 'default',
    buttonMode: 'select',
    searchPlaceholder: '搜索算子名称或端口...',
    emptyText: '当前流程暂无兼容可选项',
    clearLabel: '',
    disabled: false,
    testId: '',
    optionTestIdPrefix: 'picker-opt-',
  }
);

const emit = defineEmits<{
  select: [key: string | null];
}>();

const open = ref(false);
const query = ref('');
const dialogPortalTarget = inject(GVAR_DIALOG_PORTAL_TARGET_KEY, ref<HTMLElement | null>(null));
const portalTarget = computed(() => dialogPortalTarget.value ?? 'body');

watch(open, (next) => {
  if (next) query.value = '';
});

const groupedOptions = computed(() => {
  const q = query.value.trim().toLowerCase();
  const filtered = q
    ? props.options.filter((opt) =>
        [opt.groupLabel, opt.label, opt.subLabel, opt.typeLabel].some((t) =>
          String(t ?? '').toLowerCase().includes(q)
        )
      )
    : props.options;

  const map = new Map<string, { groupId: string; groupLabel: string; items: GroupedBindingOption[] }>();
  for (const item of filtered) {
    const bucket = map.get(item.groupId);
    if (bucket) bucket.items.push(item);
    else map.set(item.groupId, { groupId: item.groupId, groupLabel: item.groupLabel, items: [item] });
  }
  return Array.from(map.values());
});

function handleChoose(key: string | null): void {
  if (props.disabled) return;
  emit('select', key);
  open.value = false;
}
</script>

<template>
  <PopoverRoot v-model:open="open">
    <PopoverTrigger as-child>
      <button
        v-if="buttonMode === 'add'"
        type="button"
        :disabled="disabled"
        :data-testid="testId || undefined"
        class="inline-flex h-7 items-center gap-1 rounded-md border border-dashed border-action/45 bg-action-soft/45 px-2.5 text-xs font-medium text-action hover:bg-action-soft disabled:opacity-45 disabled:cursor-not-allowed cursor-pointer transition-colors"
      >
        <Plus class="size-3.5 shrink-0" />
        <span>{{ triggerLabel }}</span>
      </button>

      <button
        v-else
        type="button"
        :disabled="disabled"
        :data-testid="testId || undefined"
        class="flex h-8.5 w-full min-w-0 items-center justify-between gap-2 rounded-md border px-2.5 text-left text-xs transition-colors cursor-pointer disabled:opacity-55 disabled:cursor-not-allowed focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/20"
        :class="
          triggerTone === 'invalid'
            ? 'border-ng/45 bg-ng-soft/60 text-ng-soft-fg hover:border-ng/70'
            : triggerTone === 'bound'
              ? 'border-action/40 bg-surface text-fg hover:border-action/65'
              : 'border-border bg-toolbar text-fg-muted hover:border-border-strong hover:text-fg'
        "
      >
        <span class="flex min-w-0 flex-1 items-center gap-2">
          <span
            v-if="triggerTypeColor"
            class="size-2 shrink-0 rounded-full"
            :style="{ backgroundColor: triggerTypeColor }"
          />
          <span class="truncate font-medium">{{ triggerLabel }}</span>
          <span v-if="triggerSubLabel" class="truncate font-mono text-[11px] opacity-75">
            {{ triggerSubLabel }}
          </span>
        </span>
        <ChevronDown class="size-3.5 shrink-0 opacity-65" />
      </button>
    </PopoverTrigger>

    <PopoverPortal :to="portalTarget">
      <PopoverContent
        :align="buttonMode === 'add' ? 'end' : 'start'"
        :side-offset="5"
        class="cv-popover-anim cv-glass-popover z-[var(--cv-z-modal-popover)] w-[320px] max-w-[calc(100vw-32px)] overflow-hidden rounded-xl border border-border-strong/75 focus:outline-none"
      >
        <!-- Search -->
        <div class="border-b border-border bg-toolbar/50 p-2">
          <div class="relative">
            <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
            <input
              v-model="query"
              type="text"
              :placeholder="searchPlaceholder"
              data-testid="gvar-picker-search"
              class="h-7.5 w-full rounded-md border border-border bg-surface pl-8 pr-7 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            />
            <button
              v-if="query"
              type="button"
              aria-label="清空搜索"
              class="absolute top-1/2 right-1.5 -translate-y-1/2 grid size-4.5 place-items-center rounded text-fg-subtle hover:bg-surface-2 hover:text-fg cursor-pointer"
              @click="query = ''"
            >
              <X class="size-3" />
            </button>
          </div>
        </div>

        <div class="max-h-64 overflow-y-auto p-1.5 space-y-2">
          <!-- Optional Clear Entry (Fixed Initial Value) -->
          <button
            v-if="clearLabel"
            type="button"
            :data-testid="`${optionTestIdPrefix}clear`"
            class="flex w-full items-center justify-between gap-2 rounded-md px-2.5 py-1.5 text-left text-xs transition-colors cursor-pointer"
            :class="!selectedKey ? 'bg-action-soft text-action-soft-fg font-medium' : 'text-fg-muted hover:bg-surface-2 hover:text-fg'"
            @click="handleChoose(null)"
          >
            <span>{{ clearLabel }}</span>
            <Check v-if="!selectedKey" class="size-3.5 shrink-0 text-action" />
          </button>

          <div v-if="groupedOptions.length === 0" class="px-3 py-5 text-center text-xs text-fg-subtle">
            {{ options.length === 0 ? emptyText : '没有匹配的算子或字段' }}
          </div>

          <div v-for="group in groupedOptions" :key="group.groupId" class="space-y-0.5">
            <div class="px-2 pt-1 pb-0.5 text-[11px] font-semibold tracking-wide text-fg-subtle">
              {{ group.groupLabel }}
            </div>
            <button
              v-for="opt in group.items"
              :key="opt.key"
              type="button"
              :disabled="opt.disabled"
              :data-testid="`${optionTestIdPrefix}${opt.key}`"
              class="flex w-full items-center justify-between gap-2 rounded-md px-2.5 py-1.5 text-left text-xs transition-colors cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed"
              :class="
                selectedKey === opt.key
                  ? 'bg-action-soft text-action-soft-fg'
                  : 'text-fg hover:bg-surface-2'
              "
              @click="handleChoose(opt.key)"
            >
              <div class="flex min-w-0 items-center gap-2">
                <span
                  class="size-2 shrink-0 rounded-full"
                  :style="{ backgroundColor: opt.typeColor }"
                />
                <div class="min-w-0">
                  <div class="truncate font-medium">{{ opt.label }}</div>
                  <div v-if="opt.subLabel" class="truncate font-mono text-[11px] text-fg-subtle">
                    {{ opt.subLabel }}
                  </div>
                </div>
              </div>
              <div class="flex shrink-0 items-center gap-1.5">
                <span
                  v-if="opt.badge"
                  class="rounded px-1.5 py-0.25 text-[10px] font-medium"
                  :class="opt.badgeTone === 'warn' ? 'bg-warn-soft text-warn-soft-fg' : 'bg-action-soft text-action-soft-fg'"
                >
                  {{ opt.badge }}
                </span>
                <span class="rounded bg-toolbar px-1.5 py-0.25 text-[10px] text-fg-muted">
                  {{ opt.typeLabel }}
                </span>
                <Check v-if="selectedKey === opt.key" class="size-3.5 text-action" />
              </div>
            </button>
          </div>
        </div>
      </PopoverContent>
    </PopoverPortal>
  </PopoverRoot>
</template>
