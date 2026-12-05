<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { Sparkles, Check, Undo2, Loader2, Info, AlertCircle } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import {
  computeRecommendationDiff,
  fetchRecommendedParameters,
  isRecommendableOperator,
} from '@/lib/parameterRecommendation';
import { pushToast } from '@/lib/toast';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

interface PendingRecommendationState {
  nodeId: string;
  previousValues: Record<string, unknown>;
  changedKeys: string[];
}

const props = withDefaults(
  defineProps<{
    node: FlowOperatorNode | null;
    metadata?: OperatorMetadata | null;
    imageBase64?: string | null;
    readOnly?: boolean;
  }>(),
  {
    metadata: null,
    imageBase64: null,
    readOnly: false,
  }
);

const emit = defineEmits<{
  'update-parameters': [payload: { nodeId: string; patch: Record<string, unknown> }];
}>();

const loading = ref(false);
const pending = ref<PendingRecommendationState | null>(null);
const statusMessage = ref('');
const errorMessage = ref('');

const isSupported = computed(() => isRecommendableOperator(props.node?.type));
const cleanImageBase64 = computed(() => props.imageBase64?.trim() ?? '');
const hasImage = computed(() => cleanImageBase64.value.length > 0);

watch(
  () => props.node?.id,
  () => {
    pending.value = null;
    statusMessage.value = '';
    errorMessage.value = '';
  }
);

async function handleRecommend(): Promise<void> {
  if (!props.node || !isSupported.value || loading.value) {
    return;
  }

  errorMessage.value = '';
  statusMessage.value = '';

  if (!hasImage.value) {
    const hint = '请先导入测试图或运行预览后再使用智能推荐';
    statusMessage.value = hint;
    pushToast(hint, 'warning', 2800);
    return;
  }

  const targetNodeId = props.node.id;
  loading.value = true;
  try {
    const recommended = await fetchRecommendedParameters(props.node.type, cleanImageBase64.value);
    if (props.node?.id !== targetNodeId) {
      return;
    }

    const diff = computeRecommendationDiff(props.node, recommended, props.metadata);
    if (diff.changedKeys.length === 0) {
      pending.value = null;
      statusMessage.value = '当前参数已最优，无需调整';
      pushToast('当前参数已最优，无需调整', 'info', 2500);
      return;
    }

    pending.value = {
      nodeId: targetNodeId,
      previousValues: diff.previousValues,
      changedKeys: diff.changedKeys,
    };
    emit('update-parameters', { nodeId: targetNodeId, patch: diff.patch });
    pushToast(`已应用 ${diff.changedKeys.length} 项智能推荐参数`, 'success', 2500);
  } catch (error) {
    if (isStaleSessionError(error) || props.node?.id !== targetNodeId) {
      return;
    }
    const message = describeApiError(error, '参数智能推荐失败');
    errorMessage.value = message;
    pushToast(message, 'error');
  } finally {
    loading.value = false;
  }
}

function handleAccept(): void {
  if (!pending.value) return;
  pending.value = null;
  statusMessage.value = '已接受推荐参数';
  pushToast('已接受推荐参数', 'success', 2000);
}

function handleRevert(): void {
  if (!pending.value) return;
  const { nodeId, previousValues } = pending.value;
  pending.value = null;
  errorMessage.value = '';
  statusMessage.value = '已撤销推荐参数';
  emit('update-parameters', { nodeId, patch: previousValues });
  pushToast('已撤销推荐参数', 'info', 2000);
}
</script>

<template>
  <div
    v-if="isSupported && node"
    class="rounded-md border border-border bg-toolbar/70 p-2 space-y-2"
    data-testid="parameter-recommend-bar"
  >
    <div class="flex items-center justify-between gap-2">
      <div class="flex items-center gap-1.5 min-w-0">
        <Sparkles class="size-3.5 shrink-0 text-action" />
        <span class="text-[11px] font-medium text-fg truncate">参数智能推荐</span>
      </div>
      <UiButton
        variant="secondary"
        size="xs"
        :disabled="readOnly || loading"
        :title="readOnly ? '只读模式不可修改参数' : '基于当前输入图像智能推荐参数'"
        data-testid="btn-recommend-parameters"
        @click="handleRecommend"
      >
        <Loader2 v-if="loading" class="size-3 animate-spin" />
        <Sparkles v-else class="size-3 text-action" />
        <span>{{ loading ? '推荐中...' : '智能推荐' }}</span>
      </UiButton>
    </div>

    <div
      v-if="!hasImage"
      class="flex items-start gap-1.5 text-[11px] leading-snug text-fg-muted"
      data-testid="recommend-no-image-hint"
    >
      <Info class="mt-0.5 size-3 shrink-0 text-fg-subtle" />
      <span>请先导入测试图或运行预览，即可基于图像统计智能推荐参数。</span>
    </div>

    <div
      v-if="pending"
      class="flex flex-wrap items-center justify-between gap-2 rounded border border-ok/30 bg-ok-soft px-2 py-1.5"
      data-testid="recommendation-undo-bar"
    >
      <div class="min-w-0 text-[11px] text-ok-soft-fg">
        <span class="font-medium">已应用 {{ pending.changedKeys.length }} 项推荐</span>
        <span class="ml-1 font-mono text-[10px] opacity-80">({{ pending.changedKeys.join(', ') }})</span>
      </div>
      <div class="flex items-center gap-1 shrink-0">
        <UiButton
          variant="primary"
          size="xs"
          data-testid="btn-accept-recommendation"
          @click="handleAccept"
        >
          <Check class="size-3" />
          <span>接受</span>
        </UiButton>
        <UiButton
          variant="secondary"
          size="xs"
          :disabled="readOnly"
          data-testid="btn-revert-recommendation"
          @click="handleRevert"
        >
          <Undo2 class="size-3" />
          <span>撤销</span>
        </UiButton>
      </div>
    </div>

    <div
      v-if="statusMessage && !pending"
      class="text-[11px] text-fg-muted"
      data-testid="recommend-status-message"
    >
      {{ statusMessage }}
    </div>

    <div
      v-if="errorMessage"
      class="flex items-start gap-1.5 rounded border border-ng/30 bg-ng-soft px-2 py-1.5 text-[11px] text-ng-soft-fg"
      data-testid="recommend-error-message"
    >
      <AlertCircle class="mt-0.5 size-3 shrink-0 text-ng" />
      <span>{{ errorMessage }}</span>
    </div>
  </div>
</template>
