<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import {
  Activity,
  Wand2,
  Copy,
  Check,
  AlertTriangle,
  AlertCircle,
  Loader2,
  Wrench,
} from 'lucide-vue-next';
import {
  buildWireSequenceFollowupHint,
  createWireSequenceParameterPatch,
  type WireSequenceMissingResource,
  type WireSequenceParameterPatch,
  type WireSequenceSuggestionItem,
} from '@legacy/features/flow-editor/wireSequenceAssist.js';
import UiButton from '@/components/ui/UiButton.vue';
import { apiClient, ApiError, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import { createClientUuid, formatDurationMs, toUpdateFlowRequest } from '@/lib/utils';
import type { FlowOperatorNode, ProjectFlowData } from '@/types/studio';

const WIRE_SEQUENCE_SCENARIO_KEY = 'wire-sequence-terminal';
const WIRE_SEQUENCE_MAX_ITERATIONS = 5;

interface AutoTuneDraftAuthority {
  projectId: string;
  expectedProjectRevision: number;
  declaredCapabilities: 0;
  confirmationId: string;
  auditId: string;
}

interface FlowNodePreviewAnalysisResponse {
  success?: boolean;
  metrics?: { overallScore?: number } | null;
  diagnosticCodes?: string[];
  suggestions?: WireSequenceSuggestionItem[];
  missingResources?: WireSequenceMissingResource[];
  errorMessage?: string | null;
}

interface ScenarioAutoTuneResponse {
  success?: boolean;
  scenarioKey?: string;
  finalParameters?: Record<string, unknown>;
  totalIterations?: number;
  totalExecutionTimeMs?: number;
  errorMessage?: string | null;
  diagnosticCodes?: string[];
  missingResources?: WireSequenceMissingResource[];
  finalPreview?: { suggestions?: WireSequenceSuggestionItem[] } | null;
}

interface AssistResultSummary {
  success: boolean;
  headline: string;
  detailLine: string;
  diagnosticCodes: string[];
  missingResources: WireSequenceMissingResource[];
  suggestions: WireSequenceSuggestionItem[];
  followupHint: string;
  upstreamPatchSummary: string;
}

const props = withDefaults(
  defineProps<{
    node: FlowOperatorNode | null;
    projectId?: string;
    expectedProjectRevision?: number | null;
    flow?: ProjectFlowData | null;
    imageBase64?: string | null;
    readOnly?: boolean;
  }>(),
  {
    projectId: '',
    expectedProjectRevision: null,
    flow: null,
    imageBase64: null,
    readOnly: false,
  }
);

const emit = defineEmits<{
  'apply-upstream-patch': [payload: { operatorId: string; parameters: Record<string, unknown>; summary: string }];
}>();

const analyzing = ref(false);
const autoTuning = ref(false);
const copied = ref(false);
const errorMessage = ref('');
const resultSummary = ref<AssistResultSummary | null>(null);

const isWireSequenceNode = computed(() => props.node?.type === 'DetectionSequenceJudge');
const busy = computed(() => analyzing.value || autoTuning.value);
const cleanImageBase64 = computed(() => props.imageBase64?.trim() ?? '');

watch(
  () => props.node?.id,
  () => {
    errorMessage.value = '';
    resultSummary.value = null;
    copied.value = false;
  }
);

function buildAutoTuneAuthority(): AutoTuneDraftAuthority | null {
  const projectId = props.projectId?.trim() ?? '';
  const rev = props.expectedProjectRevision;
  if (!projectId || rev === null || rev === undefined || !Number.isInteger(rev) || rev < 0) {
    const msg = '自动调参需要已保存工程及其当前版本，请先保存工程';
    errorMessage.value = msg;
    pushToast(msg, 'warning');
    return null;
  }

  const confirmationId = createClientUuid();
  let auditId = createClientUuid();
  while (auditId === confirmationId) {
    auditId = createClientUuid();
  }

  return {
    projectId,
    expectedProjectRevision: rev,
    declaredCapabilities: 0,
    confirmationId,
    auditId,
  };
}

function serializeFlowPayload(): Record<string, unknown> | null {
  if (!props.flow) {
    const msg = '无法获取当前画布流程数据';
    errorMessage.value = msg;
    pushToast(msg, 'warning');
    return null;
  }

  const normalized = toUpdateFlowRequest(props.flow);
  const flowId = typeof props.flow.id === 'string' && props.flow.id.trim() ? props.flow.id.trim() : undefined;
  return flowId ? { id: flowId, ...normalized } : normalized;
}

function formatPatchSummary(patch: WireSequenceParameterPatch, flow: ProjectFlowData | null): string {
  const operators = Array.isArray(flow?.operators) ? flow.operators : [];
  const matched = operators.find(
    (item) => String((item as Record<string, unknown>).id ?? '') === patch.operatorId
  ) as Record<string, unknown> | undefined;
  const opLabel = String(matched?.type ?? matched?.name ?? patch.operatorId);
  return Object.entries(patch.parameters)
    .map(([k, v]) => `${opLabel}.${k} = ${v}`)
    .join(', ');
}

function normalizeMissingResourceLabel(item: WireSequenceMissingResource): string {
  const key = String(item.resourceKey ?? item.ResourceKey ?? '').trim() || '缺失资源';
  const desc = String(item.description ?? item.Description ?? '').trim();
  return desc ? `${key}：${desc}` : key;
}

function formatSuggestionLabel(item: WireSequenceSuggestionItem): string {
  const name = String(item.parameterName ?? '').trim();
  const reason = String(item.reason ?? item.expectedImprovement ?? '').trim();
  return reason ? `${name}：${reason}` : name;
}

function extractScenarioAutoTunePayload(error: unknown): ScenarioAutoTuneResponse | null {
  if (!(error instanceof ApiError) || error.status !== 400 || !error.payload) {
    return null;
  }
  const p = error.payload;
  const isScenarioPayload =
    typeof p.scenarioKey === 'string' ||
    typeof p.errorMessage === 'string' ||
    Array.isArray(p.diagnosticCodes);
  return isScenarioPayload ? (p as unknown as ScenarioAutoTuneResponse) : null;
}

function applyAutoTuneResponse(response: ScenarioAutoTuneResponse, targetNodeId: string): void {
  const finalParameters = response.finalParameters ?? {};
  const diagnosticCodes = Array.isArray(response.diagnosticCodes) ? response.diagnosticCodes : [];
  const missingResources = Array.isArray(response.missingResources) ? response.missingResources : [];
  const suggestions = Array.isArray(response.finalPreview?.suggestions)
    ? response.finalPreview.suggestions.filter((item) => Boolean(item?.parameterName))
    : [];
  const success = Boolean(response.success);

  let upstreamPatchSummary = '';
  if (success) {
    const rawPatch = createWireSequenceParameterPatch(
      props.flow as Record<string, unknown>,
      targetNodeId,
      finalParameters
    );
    if (rawPatch) {
      upstreamPatchSummary = formatPatchSummary(rawPatch, props.flow);
      emit('apply-upstream-patch', {
        operatorId: rawPatch.operatorId,
        parameters: rawPatch.parameters,
        summary: upstreamPatchSummary,
      });
    }
  }

  const followupHint = buildWireSequenceFollowupHint({
    scenarioKey: response.scenarioKey || WIRE_SEQUENCE_SCENARIO_KEY,
    diagnosticCodes,
    finalParameters,
    suggestions,
    missingResources,
  });
  const headline =
    missingResources.length > 0
      ? '自动调参已停止：缺少模型或标签资源'
      : success
        ? upstreamPatchSummary
          ? '线序自动调参完成，已回写上游检测参数'
          : '线序自动调参已完成'
        : response.errorMessage || '线序自动调参未收敛，请查看诊断';

  const iterText = typeof response.totalIterations === 'number' ? `迭代 ${response.totalIterations} 次` : '';
  const timeText =
    typeof response.totalExecutionTimeMs === 'number' ? formatDurationMs(response.totalExecutionTimeMs) : '';

  resultSummary.value = {
    success,
    headline,
    detailLine: [iterText, timeText].filter(Boolean).join(' · '),
    diagnosticCodes,
    missingResources,
    suggestions,
    followupHint,
    upstreamPatchSummary,
  };

  pushToast(headline, missingResources.length > 0 || !success ? 'warning' : 'success', 3000);
}

async function handleAnalyze(): Promise<void> {
  if (!props.node || !isWireSequenceNode.value || busy.value) return;

  errorMessage.value = '';
  copied.value = false;
  const authority = buildAutoTuneAuthority();
  if (!authority) return;
  const flowData = serializeFlowPayload();
  if (!flowData) return;

  const targetNodeId = props.node.id;
  const flowId = typeof props.flow?.id === 'string' && props.flow.id.trim() ? props.flow.id.trim() : authority.projectId;
  analyzing.value = true;
  try {
    const response = await apiClient.post<FlowNodePreviewAnalysisResponse>('/autotune/flow-node/preview', {
      ...authority,
      flowId,
      targetNodeId,
      flowData,
      inputImageBase64: cleanImageBase64.value || null,
      goal: null,
    });
    if (props.node?.id !== targetNodeId) return;

    const diagnosticCodes = Array.isArray(response?.diagnosticCodes) ? response.diagnosticCodes : [];
    const suggestions = Array.isArray(response?.suggestions)
      ? response.suggestions.filter((item) => Boolean(item?.parameterName))
      : [];
    const missingResources = Array.isArray(response?.missingResources) ? response.missingResources : [];
    const followupHint = buildWireSequenceFollowupHint({
      scenarioKey: WIRE_SEQUENCE_SCENARIO_KEY,
      diagnosticCodes,
      suggestions,
      missingResources,
    });
    const success = Boolean(response?.success);
    const score = response?.metrics?.overallScore;
    const headline =
      missingResources.length > 0
        ? '线序分析发现缺失资源，请先补齐模型与标签'
        : success
          ? '线序分析已完成'
          : response?.errorMessage || '线序分析未完成，请查看诊断';

    resultSummary.value = {
      success,
      headline,
      detailLine: typeof score === 'number' && Number.isFinite(score) ? `综合评分 ${score.toFixed(2)}` : '',
      diagnosticCodes,
      missingResources,
      suggestions,
      followupHint,
      upstreamPatchSummary: '',
    };

    pushToast(headline, missingResources.length > 0 || !success ? 'warning' : 'success', 2800);
  } catch (error) {
    if (isStaleSessionError(error) || props.node?.id !== targetNodeId) return;
    const message = describeApiError(error, '线序预览分析失败');
    errorMessage.value = message;
    pushToast(message, 'error');
  } finally {
    analyzing.value = false;
  }
}

async function handleAutoTune(): Promise<void> {
  if (!props.node || !isWireSequenceNode.value || busy.value) return;

  errorMessage.value = '';
  copied.value = false;
  if (!cleanImageBase64.value) {
    const msg = '请先导入测试图或运行预览后再执行线序自动调参';
    errorMessage.value = msg;
    pushToast(msg, 'warning');
    return;
  }

  const authority = buildAutoTuneAuthority();
  if (!authority) return;
  const flowData = serializeFlowPayload();
  if (!flowData) return;

  const targetNodeId = props.node.id;
  autoTuning.value = true;
  try {
    const response = await apiClient.post<ScenarioAutoTuneResponse>('/autotune/scenario', {
      ...authority,
      scenarioKey: WIRE_SEQUENCE_SCENARIO_KEY,
      flowData,
      inputImageBase64: cleanImageBase64.value,
      goal: null,
      maxIterations: WIRE_SEQUENCE_MAX_ITERATIONS,
    });
    if (props.node?.id !== targetNodeId) return;
    applyAutoTuneResponse(response ?? {}, targetNodeId);
  } catch (error) {
    if (isStaleSessionError(error) || props.node?.id !== targetNodeId) return;
    const scenarioPayload = extractScenarioAutoTunePayload(error);
    if (scenarioPayload) {
      applyAutoTuneResponse(scenarioPayload, targetNodeId);
      return;
    }
    const message = describeApiError(error, '线序场景自动调参失败');
    errorMessage.value = message;
    pushToast(message, 'error');
  } finally {
    autoTuning.value = false;
  }
}

async function handleCopyHint(): Promise<void> {
  const hint = resultSummary.value?.followupHint;
  if (!hint) return;
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(hint);
      copied.value = true;
      pushToast('已复制调参建议文本', 'success', 2000);
      return;
    }
    pushToast('当前环境不支持自动剪贴板复制，请手动选择文本复制', 'warning');
  } catch {
    pushToast('复制建议文本失败，请手动选择复制', 'warning');
  }
}
</script>

<template>
  <div
    v-if="isWireSequenceNode && node"
    class="rounded-md border border-border bg-surface p-2.5 space-y-2"
    data-testid="wire-sequence-assist-bar"
  >
    <div class="flex flex-wrap items-center justify-between gap-2">
      <div class="flex items-center gap-1.5 min-w-0">
        <Wrench class="size-3.5 shrink-0 text-action" />
        <span class="text-xs font-semibold text-fg">线序辅助调参</span>
      </div>
      <div class="flex items-center gap-1.5 shrink-0">
        <UiButton
          variant="secondary"
          size="xs"
          :disabled="readOnly || busy"
          :title="readOnly ? '只读模式不可执行线序分析' : '执行线序节点诊断分析'"
          data-testid="btn-wire-analyze"
          @click="handleAnalyze"
        >
          <Loader2 v-if="analyzing" class="size-3 animate-spin" />
          <Activity v-else class="size-3 text-action" />
          <span>{{ analyzing ? '分析中...' : '预览并分析' }}</span>
        </UiButton>
        <UiButton
          variant="primary"
          size="xs"
          :disabled="readOnly || busy"
          :title="readOnly ? '只读模式不可执行自动调参' : '对 wire-sequence-terminal 场景执行白名单自动调参'"
          data-testid="btn-wire-autotune"
          @click="handleAutoTune"
        >
          <Loader2 v-if="autoTuning" class="size-3 animate-spin" />
          <Wand2 v-else class="size-3" />
          <span>{{ autoTuning ? '调参中...' : '一键自动调参' }}</span>
        </UiButton>
      </div>
    </div>

    <div
      v-if="errorMessage"
      class="flex items-start gap-1.5 rounded border border-ng/30 bg-ng-soft px-2.5 py-1.5 text-[11px] text-ng-soft-fg"
      data-testid="wire-assist-error"
    >
      <AlertCircle class="mt-0.5 size-3.5 shrink-0 text-ng" />
      <span>{{ errorMessage }}</span>
    </div>

    <div v-if="resultSummary" class="space-y-2 border-t border-border pt-2" data-testid="wire-assist-summary">
      <div class="flex items-center justify-between gap-2 text-[11px]">
        <span
          class="font-medium"
          :class="resultSummary.success && resultSummary.missingResources.length === 0 ? 'text-ok-soft-fg' : 'text-warn-soft-fg'"
        >
          {{ resultSummary.headline }}
        </span>
        <span v-if="resultSummary.detailLine" class="font-mono text-[10px] text-fg-subtle shrink-0">
          {{ resultSummary.detailLine }}
        </span>
      </div>

      <div v-if="resultSummary.diagnosticCodes.length > 0" class="flex flex-wrap gap-1" data-testid="wire-diagnostic-codes">
        <span
          v-for="code in resultSummary.diagnosticCodes"
          :key="code"
          class="rounded border border-warn/30 bg-warn-soft px-1.5 py-0.5 font-mono text-[10px] text-warn-soft-fg"
        >
          {{ code }}
        </span>
      </div>

      <div
        v-if="resultSummary.missingResources.length > 0"
        class="rounded border border-warn/30 bg-warn-soft px-2 py-1.5 text-[11px] text-warn-soft-fg space-y-0.5"
        data-testid="wire-missing-resources"
      >
        <div class="flex items-center gap-1 font-medium">
          <AlertTriangle class="size-3 shrink-0" />
          <span>缺失资源</span>
        </div>
        <div v-for="(item, idx) in resultSummary.missingResources" :key="idx" class="pl-4 text-[10.5px]">
          {{ normalizeMissingResourceLabel(item) }}
        </div>
      </div>

      <div
        v-if="resultSummary.suggestions.length > 0"
        class="rounded border border-border bg-toolbar/70 px-2 py-1.5 text-[11px] text-fg space-y-0.5"
        data-testid="wire-suggestions-list"
      >
        <div class="font-medium text-fg-muted">参数建议</div>
        <div v-for="(item, idx) in resultSummary.suggestions.slice(0, 4)" :key="idx" class="font-mono text-[10.5px]">
          {{ formatSuggestionLabel(item) }}
        </div>
      </div>

      <div
        v-if="resultSummary.upstreamPatchSummary"
        class="rounded border border-ok/30 bg-ok-soft px-2 py-1.5 text-[11px] text-ok-soft-fg"
        data-testid="wire-upstream-patch-card"
      >
        <div class="font-medium">已回写上游参数补丁</div>
        <div class="font-mono text-[10.5px] break-all">{{ resultSummary.upstreamPatchSummary }}</div>
      </div>

      <div v-if="resultSummary.followupHint" class="space-y-1">
        <div class="flex items-center justify-between gap-2">
          <span class="text-[11px] font-medium text-fg-muted">调参建议</span>
          <UiButton
            variant="ghost"
            size="xs"
            data-testid="btn-copy-wire-hint"
            @click="handleCopyHint"
          >
            <Check v-if="copied" class="size-3 text-ok" />
            <Copy v-else class="size-3" />
            <span>{{ copied ? '已复制' : '复制建议' }}</span>
          </UiButton>
        </div>
        <pre
          class="max-h-36 overflow-y-auto whitespace-pre-wrap rounded border border-border bg-toolbar px-2 py-1.5 font-mono text-[10.5px] leading-relaxed text-fg"
          data-testid="wire-followup-hint"
        >{{ resultSummary.followupHint }}</pre>
      </div>
    </div>
  </div>
</template>
