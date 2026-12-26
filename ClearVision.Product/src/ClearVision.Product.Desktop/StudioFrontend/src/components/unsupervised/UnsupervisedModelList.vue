<script setup lang="ts">
import { computed, ref } from 'vue';
import { Layers, Plus, RefreshCw, Search, Trash2 } from 'lucide-vue-next';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiButton from '@/components/ui/UiButton.vue';
import { getScenarioMeta, type UnsupervisedModelRecord } from '@/types/unsupervised';

const props = defineProps<{
  models: UnsupervisedModelRecord[];
  selectedModelId: string | null;
  loading: boolean;
  canEdit: boolean;
}>();

const emit = defineEmits<{
  select: [id: string];
  create: [];
  refresh: [];
  delete: [model: UnsupervisedModelRecord];
}>();

const searchKeyword = ref('');
const scenarioFilter = ref<'all' | 'variation_model' | 'patchcore' | 'color_anomaly'>('all');

const filteredModels = computed(() => {
  const kw = searchKeyword.value.trim().toLowerCase();
  return props.models.filter((item) => {
    if (scenarioFilter.value !== 'all' && item.scenario !== scenarioFilter.value) return false;
    if (!kw) return true;
    return (
      item.name.toLowerCase().includes(kw) ||
      (item.description || '').toLowerCase().includes(kw) ||
      item.operatorType.toLowerCase().includes(kw)
    );
  });
});

function formatSize(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes <= 0) return '0 B';
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

function scenarioShortLabel(scenario: string): string {
  if (scenario === 'variation_model') return '黄金模板';
  if (scenario === 'patchcore') return 'PatchCore';
  return '颜色分布';
}
</script>

<template>
  <aside class="cv-mac-settings-rail my-2 ml-2 flex w-80 shrink-0 flex-col rounded-2xl border border-border bg-surface/90 overflow-hidden">
    <div class="flex items-center justify-between gap-2 px-4 pt-4 pb-3">
      <div class="flex items-center gap-2 min-w-0">
        <Layers class="size-4 shrink-0 text-action" />
        <h2 class="truncate text-[16px] font-semibold tracking-[-0.015em] text-fg">无监督模型库</h2>
        <UiBadge tone="neutral" pill>{{ models.length }}</UiBadge>
      </div>
      <div class="flex items-center gap-1">
        <UiButton
          variant="ghost"
          size="xs"
          class="rounded-full"
          :disabled="loading"
          title="刷新模型库"
          data-testid="btn-refresh-unsupervised-models"
          @click="emit('refresh')"
        >
          <RefreshCw class="size-3.5" :class="{ 'animate-spin': loading }" />
        </UiButton>
        <UiButton
          variant="primary"
          size="xs"
          class="rounded-full px-2.5"
          :disabled="!canEdit"
          data-testid="btn-new-unsupervised-model"
          @click="emit('create')"
        >
          <Plus class="size-3.5" />
          <span>新建</span>
        </UiButton>
      </div>
    </div>

    <div class="space-y-2 border-b border-[var(--cv-hairline)] px-3 py-2.5">
      <div class="relative">
        <Search class="pointer-events-none absolute top-1/2 left-3 size-3.5 -translate-y-1/2 text-fg-subtle" />
        <input
          v-model="searchKeyword"
          type="text"
          placeholder="搜索模型名称或算子..."
          class="h-8.5 w-full rounded-full! border border-transparent bg-toolbar pl-8.5 pr-3 text-xs text-fg placeholder:text-fg-subtle transition-colors focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/20"
        />
      </div>

      <div class="flex flex-wrap gap-1">
        <button
          v-for="tab in [
            { id: 'all', label: '全部' },
            { id: 'variation_model', label: '黄金模板' },
            { id: 'patchcore', label: 'PatchCore' },
            { id: 'color_anomaly', label: '颜色分布' },
          ]"
          :key="tab.id"
          type="button"
          class="cursor-pointer rounded-full border border-transparent px-2.5 py-1 text-[11px] font-medium transition-colors"
          :class="
            scenarioFilter === tab.id
              ? 'bg-action-soft text-action-soft-fg'
              : 'bg-toolbar/75 text-fg-muted hover:bg-surface-2 hover:text-fg'
          "
          @click="scenarioFilter = tab.id as typeof scenarioFilter"
        >
          {{ tab.label }}
        </button>
      </div>
    </div>

    <div class="flex-1 overflow-y-auto p-2.5 space-y-2">
      <div
        v-if="filteredModels.length === 0"
        class="rounded-2xl border border-dashed border-border bg-toolbar/40 px-4 py-8 text-center text-xs text-fg-muted"
      >
        <p class="font-medium text-fg">{{ models.length === 0 ? '暂无无监督模型' : '没有匹配的模型' }}</p>
        <p class="mt-1 text-fg-subtle">
          {{ models.length === 0 ? '点击右上角「新建」导入 OK 样本即可秒级建库。' : '尝试清空筛选条件或搜索关键词。' }}
        </p>
      </div>

      <div
        v-for="item in filteredModels"
        :key="item.id"
        role="button"
        tabindex="0"
        :data-testid="`unsupervised-model-card-${item.id}`"
        class="group relative cursor-pointer rounded-2xl border p-3 transition-all"
        :class="
          selectedModelId === item.id
            ? 'border-action/70 bg-surface ring-[1.5px] ring-action/25 cv-shadow-card'
            : 'border-transparent bg-toolbar/45 hover:bg-surface/85'
        "
        @click="emit('select', item.id)"
        @keydown.enter="emit('select', item.id)"
      >
        <div class="flex items-start justify-between gap-2">
          <div class="min-w-0 flex-1">
            <p class="truncate text-[13px] font-semibold text-fg" :title="item.name">{{ item.name }}</p>
            <p class="mt-0.5 truncate text-[11px] text-fg-subtle" :title="getScenarioMeta(item.scenario).title">
              {{ scenarioShortLabel(item.scenario) }} · {{ item.operatorType }}
            </p>
          </div>
          <button
            v-if="canEdit"
            type="button"
            title="删除模型"
            :aria-label="`删除模型 ${item.name}`"
            class="opacity-0 group-hover:opacity-100 group-focus-within:opacity-100 focus-visible:opacity-100 [@media(hover:none)]:opacity-100 rounded-full p-1 text-fg-subtle hover:bg-ng-soft hover:text-ng focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ng/40 transition-opacity cursor-pointer"
            @click.stop="emit('delete', item)"
          >
            <Trash2 class="size-3.5" />
          </button>
        </div>

        <div class="mt-2 flex flex-wrap items-center gap-1.5 text-[11px] text-fg-muted tabular-nums">
          <span class="rounded-full bg-toolbar/85 px-2 py-0.5">OK {{ item.trainingSampleCount }} 张</span>
          <span class="rounded-full bg-toolbar/85 px-2 py-0.5">阈值 {{ item.activeThreshold.toFixed(2) }}</span>
          <span class="rounded-full bg-toolbar/85 px-2 py-0.5">{{ formatSize(item.artifactSizeBytes) }}</span>
        </div>

        <div v-if="item.validationSummary" class="mt-2 flex items-center gap-1.5 text-[11px] tabular-nums">
          <span class="font-medium text-ok-soft-fg">OK通过 {{ Math.round(item.validationSummary.okPassRate * 100) }}%</span>
          <span v-if="item.validationSummary.ngDetectionRate !== null" class="text-fg-subtle/60" aria-hidden="true">·</span>
          <span v-if="item.validationSummary.ngDetectionRate !== null" class="font-medium text-action-soft-fg">
            NG检出 {{ Math.round(item.validationSummary.ngDetectionRate * 100) }}%
          </span>
        </div>
      </div>
    </div>
  </aside>
</template>
