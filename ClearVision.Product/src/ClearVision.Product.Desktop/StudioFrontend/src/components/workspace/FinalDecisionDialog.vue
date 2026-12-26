<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { DialogContent, DialogDescription, DialogOverlay, DialogPortal, DialogRoot, DialogTitle } from 'reka-ui';
import { AlertCircle, AlertTriangle, CheckCircle2, Eraser, Loader2, ShieldCheck, X } from 'lucide-vue-next';
import { apiClient, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import UiButton from '@/components/ui/UiButton.vue';
import type { OperatorMetadata, ProjectFlowData } from '@/types/studio';
import {
  buildDecisionConfigurationDto, buildValidateDecisionRequest, createBindingFromCandidate,
  extractDecisionOutputCandidates, getDecisionCandidateKey, getDefaultRuleForValueType,
  normalizeDecisionConfiguration, normalizeValidateDecisionResponse,
  type DecisionComparator, type DecisionConfigurationDto, type DecisionOutputCandidate,
  type DecisionRuleKind, type DecisionValidationIssue, type FinalDecisionBindingDto,
  type MissingDecisionPolicy, type ValidateDecisionConfigurationResponse,
} from '@/types/decision';

const props = withDefaults(
  defineProps<{
    open: boolean;
    projectId: string;
    decisionConfiguration: Record<string, unknown> | null | undefined;
    flow: ProjectFlowData | null;
    operatorMap?: Map<string, OperatorMetadata>;
    readOnly?: boolean;
  }>(),
  { readOnly: false }
);

const emit = defineEmits<{
  'update:open': [value: boolean];
  apply: [configuration: DecisionConfigurationDto | null];
}>();

const RULE_OPTIONS: ReadonlyArray<{ value: DecisionRuleKind; label: string }> = [
  { value: 'Boolean', label: '布尔判定 (Boolean)' },
  { value: 'StringMap', label: '字符串映射 (StringMap)' },
  { value: 'NumericComparison', label: '数值比较 (NumericComparison)' },
];

const COMPARATOR_OPTIONS: ReadonlyArray<{ value: DecisionComparator; symbol: string; label: string }> = [
  { value: 'Equal', symbol: '=', label: '等于 (=)' },
  { value: 'NotEqual', symbol: '≠', label: '不等于 (≠)' },
  { value: 'GreaterThan', symbol: '>', label: '大于 (>)' },
  { value: 'GreaterThanOrEqual', symbol: '≥', label: '大于等于 (≥)' },
  { value: 'LessThan', symbol: '<', label: '小于 (<)' },
  { value: 'LessThanOrEqual', symbol: '≤', label: '小于等于 (≤)' },
];

const POLICY_OPTIONS: ReadonlyArray<{ value: MissingDecisionPolicy; label: string }> = [
  { value: 'Undetermined', label: '未判定 (Undetermined)' },
  { value: 'NotApplicable', label: '不适用 (NotApplicable)' },
  { value: 'Invalid', label: '判定无效 (Invalid)' },
];

const ISSUE_MESSAGES: Readonly<Record<string, string>> = {
  DECISION_FLOW_REQUIRED: '需要有效的流程数据才能校验最终判定配置。',
  DECISION_BINDING_REQUIRED: '尚未配置最终判定。请选择一个可用于 OK/NG 判定的算子输出。',
  DECISION_SOURCE_OPERATOR_NOT_FOUND: '绑定的来源算子已被删除，请重新选择。',
  DECISION_SOURCE_OPERATOR_DISABLED: '绑定的来源算子已禁用，请启用算子或重新选择。',
  DECISION_SOURCE_OUTPUT_NOT_FOUND: '绑定的输出端口已不存在，请重新选择。',
  DECISION_SOURCE_OUTPUT_MISMATCH: '绑定端口标识与名称不一致，请重新选择输出。',
  DECISION_SOURCE_TYPE_MISMATCH: '绑定输出类型已变化，当前规则不再兼容。',
  DECISION_SOURCE_OUTPUT_INELIGIBLE: '该输出未被后端算子契约声明为正式判定事实源，请重新选择。',
  DECISION_RULE_TYPE_MISMATCH: '判定规则与输出类型不兼容。',
  DECISION_RULE_CONTRACT_MISMATCH: '判定规则与后端候选契约不一致，请重新选择来源。',
  DECISION_STRING_MAP_VALUES_REQUIRED: '请同时填写代表 OK 和 NG 的字符串值。',
  DECISION_STRING_MAP_VALUES_CONFLICT: 'OK 与 NG 字符串值不能相同。',
  DECISION_STRING_MAP_CONSTRAINT_MISMATCH: '字符串映射与该输出的已知有限值域不一致。',
  DECISION_NUMERIC_COMPARISON_REQUIRED: '请配置数值比较符和有效阈值。',
};

const INPUT_CLASS =
  'h-8 w-full rounded-[10px] border border-transparent bg-toolbar px-2.5 text-xs text-fg placeholder:text-fg-subtle hover:bg-surface-2/75 focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 disabled:opacity-50 transition-colors';
const SELECT_SM_CLASS =
  'cv-native-select appearance-none h-8 w-full rounded-[10px] border border-transparent bg-toolbar pl-2.5 pr-8 text-xs text-fg hover:bg-surface-2/75 focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 disabled:opacity-50 transition-colors';
const SELECT_LG_CLASS =
  'cv-native-select appearance-none h-9 w-full rounded-[10px] border border-transparent bg-toolbar pl-3 pr-8 text-xs text-fg hover:bg-surface-2/75 focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 disabled:opacity-50 transition-colors';

const bindingDraft = ref<FinalDecisionBindingDto | null>(null);
const missingDecisionPolicy = ref<MissingDecisionPolicy>('Undetermined');
const okValueText = ref('');
const ngValueText = ref('');
const thresholdText = ref<string | number>('');
const serverCandidates = ref<DecisionOutputCandidate[] | null>(null);
const validating = ref(false);
const validationResult = ref<ValidateDecisionConfigurationResponse | null>(null);
const requestError = ref('');
let validationSeq = 0;
let prefetchSeq = 0;

const localCandidates = computed(() => extractDecisionOutputCandidates(props.flow, props.operatorMap));
const candidates = computed(() => (serverCandidates.value !== null ? serverCandidates.value : localCandidates.value));

const matchedCandidate = computed<DecisionOutputCandidate | null>(() => {
  const b = bindingDraft.value;
  if (!b) return null;
  const targetKey = getDecisionCandidateKey(b.sourceOperatorId, b.sourceOutputPortId, b.sourceOutputName);
  const byKey = candidates.value.find((c) => getDecisionCandidateKey(c.operatorId, c.outputPortId, c.outputName) === targetKey);
  if (byKey) return byKey;
  if (b.sourceOutputPortId) return null;
  const opLower = b.sourceOperatorId.toLowerCase();
  const outLower = (b.sourceOutputName ?? '').toLowerCase();
  return candidates.value.find((c) => c.operatorId.toLowerCase() === opLower && c.outputName.toLowerCase() === outLower) ?? null;
});

const allowedRuleOptions = computed<ReadonlyArray<{ value: DecisionRuleKind; label: string }>>(() => {
  const b = bindingDraft.value;
  if (!b) return RULE_OPTIONS;
  const expectedRule = matchedCandidate.value?.rule ?? getDefaultRuleForValueType(b.dataType);
  const allowed = RULE_OPTIONS.filter((opt) => opt.value === expectedRule);
  if (allowed.some((opt) => opt.value === b.rule)) return allowed;
  const current = RULE_OPTIONS.find((opt) => opt.value === b.rule);
  return current ? [...allowed, { value: current.value, label: `${current.label}（不兼容）` }] : allowed;
});

const selectedCandidateKey = computed(() =>
  matchedCandidate.value
    ? getDecisionCandidateKey(matchedCandidate.value.operatorId, matchedCandidate.value.outputPortId, matchedCandidate.value.outputName)
    : ''
);

const isBindingOrphaned = computed(() => bindingDraft.value !== null && matchedCandidate.value === null);

const currentConfiguration = computed<DecisionConfigurationDto>(() => {
  const b = bindingDraft.value;
  if (!b) return buildDecisionConfigurationDto(null, missingDecisionPolicy.value);
  const trimmed = String(thresholdText.value ?? '').trim();
  const parsed = trimmed === '' ? null : Number(trimmed);
  return buildDecisionConfigurationDto(
    { ...b, okValue: okValueText.value, ngValue: ngValueText.value, threshold: parsed !== null && Number.isFinite(parsed) ? parsed : null },
    missingDecisionPolicy.value
  );
});

const ruleSummary = computed(() => {
  const cfg = currentConfiguration.value;
  const b = cfg.finalDecisionBinding;
  const policyLabel = POLICY_OPTIONS.find((item) => item.value === cfg.missingDecisionPolicy)?.label ?? cfg.missingDecisionPolicy;
  if (!b) return { ruleText: '未绑定最终判定来源（应用后将清空绑定）。', policyLabel };
  if (b.rule === 'Boolean') return { ruleText: b.trueMeansOk !== false ? 'OK：true；NG：false' : 'OK：false；NG：true', policyLabel };
  if (b.rule === 'StringMap') return { ruleText: `OK：“${b.okValue || '未设置'}”；NG：“${b.ngValue || '未设置'}”`, policyLabel };
  const sym = COMPARATOR_OPTIONS.find((item) => item.value === b.comparator)?.symbol;
  const ruleText = sym && b.threshold !== null && b.threshold !== undefined ? `OK：值 ${sym} ${b.threshold}；NG：不满足该条件` : '请配置比较符与有效阈值。';
  return { ruleText, policyLabel };
});

function applyBindingFields(binding: FinalDecisionBindingDto | null): void {
  bindingDraft.value = binding ? { ...binding } : null;
  okValueText.value = binding?.okValue ?? '';
  ngValueText.value = binding?.ngValue ?? '';
  thresholdText.value = binding?.threshold !== null && binding?.threshold !== undefined ? String(binding.threshold) : '';
}

function syncFromProps(): void {
  const normalized = normalizeDecisionConfiguration(props.decisionConfiguration);
  applyBindingFields(normalized.finalDecisionBinding);
  missingDecisionPolicy.value = normalized.missingDecisionPolicy;
  serverCandidates.value = null;
  validationResult.value = null;
  requestError.value = '';
  validating.value = false;
  validationSeq += 1;
  prefetchSeq += 1;
}

async function prefetchEligibleOutputs(): Promise<void> {
  if (!props.flow || !Array.isArray(props.flow.operators) || props.flow.operators.length === 0) {
    serverCandidates.value = [];
    return;
  }
  const seq = ++prefetchSeq;
  const activeValidation = validationSeq;
  try {
    const payload = buildValidateDecisionRequest(props.flow, currentConfiguration.value);
    const raw = await apiClient.post<unknown>('/inspection/decision-configuration/validate', payload);
    if (seq !== prefetchSeq || activeValidation !== validationSeq || !props.open) return;
    const normalized = normalizeValidateDecisionResponse(raw);
    if (normalized.eligibleOutputs !== null) serverCandidates.value = normalized.eligibleOutputs;
  } catch (err) {
    if (seq !== prefetchSeq) return;
    if (isStaleSessionError(err)) emit('update:open', false);
  }
}

watch(
  () => props.open,
  (isOpen) => {
    if (isOpen) {
      syncFromProps();
      void prefetchEligibleOutputs();
    } else {
      validationSeq += 1;
      prefetchSeq += 1;
      validating.value = false;
    }
  },
  { immediate: true }
);

function clearValidationFeedback(): void {
  validationResult.value = null;
  requestError.value = '';
}

function describeIssue(issue: DecisionValidationIssue): string {
  return (issue.code && ISSUE_MESSAGES[issue.code]) || issue.message || issue.code || '配置校验未通过';
}

function handleOpenChange(nextOpen: boolean): void {
  if (validating.value && !nextOpen) return;
  emit('update:open', nextOpen);
}

function handleSourceChange(key: string): void {
  if (props.readOnly) return;
  clearValidationFeedback();
  if (!key) {
    applyBindingFields(null);
    return;
  }
  const candidate = candidates.value.find((c) => getDecisionCandidateKey(c.operatorId, c.outputPortId, c.outputName) === key);
  if (candidate) applyBindingFields(createBindingFromCandidate(candidate));
}

function handleClearBinding(): void {
  if (props.readOnly) return;
  clearValidationFeedback();
  applyBindingFields(null);
}

function handleRuleChange(nextRule: DecisionRuleKind): void {
  if (props.readOnly || !bindingDraft.value) return;
  clearValidationFeedback();
  bindingDraft.value = {
    ...bindingDraft.value,
    rule: nextRule,
    trueMeansOk: nextRule === 'Boolean' ? (bindingDraft.value.trueMeansOk ?? true) : undefined,
    comparator: nextRule === 'NumericComparison' ? (bindingDraft.value.comparator ?? null) : undefined,
  };
}

function handleBooleanChange(raw: string): void {
  if (props.readOnly || !bindingDraft.value) return;
  clearValidationFeedback();
  bindingDraft.value = { ...bindingDraft.value, trueMeansOk: raw !== 'false' };
}

function handleComparatorChange(raw: string): void {
  if (props.readOnly || !bindingDraft.value) return;
  clearValidationFeedback();
  bindingDraft.value = { ...bindingDraft.value, comparator: (raw || null) as DecisionComparator | null };
}

async function runValidation(): Promise<ValidateDecisionConfigurationResponse | null> {
  const seq = ++validationSeq;
  validating.value = true;
  requestError.value = '';
  try {
    const payload = buildValidateDecisionRequest(props.flow, currentConfiguration.value);
    const raw = await apiClient.post<unknown>('/inspection/decision-configuration/validate', payload);
    if (seq !== validationSeq || !props.open) return null;
    const normalized = normalizeValidateDecisionResponse(raw);
    validationResult.value = normalized;
    if (normalized.eligibleOutputs !== null) serverCandidates.value = normalized.eligibleOutputs;
    return normalized;
  } catch (err) {
    if (seq !== validationSeq) return null;
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return null;
    }
    validationResult.value = null;
    requestError.value = describeApiError(err, '校验最终判定配置失败');
    return null;
  } finally {
    if (seq === validationSeq) validating.value = false;
  }
}

async function handleValidateOnly(): Promise<void> {
  if (validating.value) return;
  await runValidation();
}

async function handleApply(): Promise<void> {
  if (props.readOnly || validating.value) return;
  const config = currentConfiguration.value;
  if (!config.finalDecisionBinding) {
    emit('apply', config);
    emit('update:open', false);
    return;
  }
  const result = await runValidation();
  if (!result?.isValid) return;
  emit('apply', config);
  emit('update:open', false);
}
</script>

<template>
  <DialogRoot :open="open" @update:open="handleOpenChange">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
      <DialogContent
        class="cv-drawer-right-anim cv-modal-surface fixed top-0 right-0 bottom-0 z-[var(--cv-z-modal)] flex w-[min(560px,100vw)] flex-col border-l focus:outline-none"
        data-testid="final-decision-dialog"
        :data-project-id="projectId"
      >
        <div class="flex shrink-0 items-start justify-between gap-3 border-b border-[var(--cv-hairline)] px-5 py-4">
          <div class="flex items-center gap-3">
            <div class="grid size-9 shrink-0 place-items-center rounded-xl border-0 bg-action-soft text-action">
              <ShieldCheck class="size-4.5" />
            </div>
            <div>
              <div class="flex items-center gap-2">
                <DialogTitle class="text-sm font-semibold text-fg">最终判定配置</DialogTitle>
                <span v-if="readOnly" class="rounded-full border-0 bg-warn-soft px-2 py-0.5 text-xs font-medium text-warn-soft-fg" data-testid="decision-readonly-badge">
                  只读模式
                </span>
              </div>
              <DialogDescription class="text-xs text-fg-subtle">
                绑定正式运行的 OK/NG 判定事实源，应用后写入当前工作台草稿并随工程保存
              </DialogDescription>
            </div>
          </div>
          <button
            type="button" aria-label="关闭" :disabled="validating"
            class="cv-modal-close-btn grid size-7 shrink-0 place-items-center rounded-full text-fg-subtle transition-colors hover:bg-toolbar hover:text-fg disabled:opacity-40 cursor-pointer"
            @click="handleOpenChange(false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <div class="flex min-h-0 flex-1 flex-col gap-5 overflow-y-auto px-5 py-5">
          <div v-if="requestError" class="flex shrink-0 items-start gap-2 rounded-xl border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg" role="alert" data-testid="decision-request-error">
            <AlertCircle class="mt-0.5 size-3.5 shrink-0 text-ng" />
            <span>{{ requestError }}</span>
          </div>

          <div
            v-if="validationResult"
            class="flex shrink-0 flex-col gap-1.5 rounded-xl border px-3.5 py-2.5 text-xs"
            :class="validationResult.isValid ? 'border-ok/35 bg-ok-soft text-ok-soft-fg' : 'border-ng/35 bg-ng-soft text-ng-soft-fg'"
            role="status" data-testid="decision-validation-status"
          >
            <div class="flex items-center gap-1.5 font-medium">
              <CheckCircle2 v-if="validationResult.isValid" class="size-3.5 text-ok" />
              <AlertCircle v-else class="size-3.5 text-ng" />
              <span>{{ validationResult.isValid ? '校验通过，满足正式运行准入要求' : '校验未通过，请按提示修复后再应用' }}</span>
            </div>
            <ul v-if="validationResult.issues.length > 0" class="flex flex-col gap-1 pl-5 list-disc" data-testid="decision-validation-error">
              <li v-for="(issue, idx) in validationResult.issues" :key="`${issue.code}-${idx}`">
                <code v-if="issue.code" class="mr-1.5 font-mono text-xs opacity-85">{{ issue.code }}</code>
                <span>{{ describeIssue(issue) }}</span>
              </li>
            </ul>
            <ul v-if="validationResult.warnings.length > 0" class="flex flex-col gap-1 pl-5 list-disc text-warn-soft-fg" data-testid="decision-validation-warning">
              <li v-for="(warn, idx) in validationResult.warnings" :key="`warn-${warn.code}-${idx}`">{{ describeIssue(warn) }}</li>
            </ul>
          </div>

          <div class="flex min-w-0 shrink-0 flex-col gap-1.5">
            <div class="flex items-center justify-between gap-2">
              <label for="decision-source-select" class="text-xs font-medium text-fg-muted">最终判定来源绑定</label>
              <UiButton type="button" variant="ghost" size="xs" :disabled="readOnly || validating || !bindingDraft" data-testid="decision-clear-btn" @click="handleClearBinding">
                <Eraser class="size-3" /><span>清空绑定</span>
              </UiButton>
            </div>
            <select
              id="decision-source-select" :value="selectedCandidateKey" :disabled="readOnly || validating"
              data-testid="decision-source-select" :class="[SELECT_LG_CLASS, 'w-full min-w-0 max-w-full']"
              @change="handleSourceChange(($event.target as HTMLSelectElement).value)"
            >
              <option value="">不绑定 / 请选择算子输出端口</option>
              <option v-for="c in candidates" :key="getDecisionCandidateKey(c.operatorId, c.outputPortId, c.outputName)" :value="getDecisionCandidateKey(c.operatorId, c.outputPortId, c.outputName)">
                {{ c.operatorName }} · {{ c.outputName }} ({{ c.dataType }})
              </option>
            </select>
            <p v-if="isBindingOrphaned && bindingDraft" class="flex items-center gap-1.5 text-xs text-warn-soft-fg" data-testid="decision-orphaned-notice">
              <AlertTriangle class="size-3.5 shrink-0 text-warn" />
              <span>当前原绑定（{{ bindingDraft.sourceOperatorId }} · {{ bindingDraft.sourceOutputName || '未知端口' }}）不在可用候选中，可重新选择或清空绑定。</span>
            </p>
            <p v-else-if="candidates.length === 0" class="text-xs text-fg-subtle">当前流程暂无可提取的启用算子标量输出端口。</p>
          </div>

          <div v-if="bindingDraft" class="flex shrink-0 flex-col gap-3 rounded-xl border border-[var(--cv-hairline)] bg-toolbar/50 p-3.5">
            <div class="flex flex-col gap-1.5">
              <div class="flex items-center justify-between gap-2">
                <label for="decision-rule-select" class="text-xs font-medium text-fg-muted">判定规则</label>
                <span class="font-mono text-xs text-fg-subtle">输出类型：{{ bindingDraft.dataType }}</span>
              </div>
              <select
                id="decision-rule-select" :value="bindingDraft.rule" :disabled="readOnly || validating || allowedRuleOptions.length <= 1"
                data-testid="decision-rule-select" :class="SELECT_SM_CLASS"
                @change="handleRuleChange(($event.target as HTMLSelectElement).value as DecisionRuleKind)"
              >
                <option v-for="opt in allowedRuleOptions" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
              </select>
            </div>

            <div v-if="bindingDraft.rule === 'Boolean'" class="flex flex-col gap-1.5">
              <label for="decision-boolean-select" class="text-xs font-medium text-fg-muted">布尔极性</label>
              <select
                id="decision-boolean-select" :value="String(bindingDraft.trueMeansOk !== false)" :disabled="readOnly || validating"
                data-testid="decision-boolean-select" :class="SELECT_SM_CLASS"
                @change="handleBooleanChange(($event.target as HTMLSelectElement).value)"
              >
                <option value="true">true = OK，false = NG</option>
                <option value="false">true = NG，false = OK</option>
              </select>
            </div>

            <div v-else-if="bindingDraft.rule === 'StringMap'" class="flex flex-col gap-2">
              <div class="grid grid-cols-2 gap-2.5">
                <div class="flex flex-col gap-1.5">
                  <label for="decision-ok-value" class="text-xs font-medium text-fg-muted">OK 映射值</label>
                  <input id="decision-ok-value" v-model="okValueText" type="text" placeholder="例如：OK 或 1" :disabled="readOnly || validating" data-testid="decision-ok-value-input" :class="INPUT_CLASS" @input="clearValidationFeedback" />
                </div>
                <div class="flex flex-col gap-1.5">
                  <label for="decision-ng-value" class="text-xs font-medium text-fg-muted">NG 映射值</label>
                  <input id="decision-ng-value" v-model="ngValueText" type="text" placeholder="例如：NG 或 0" :disabled="readOnly || validating" data-testid="decision-ng-value-input" :class="INPUT_CLASS" @input="clearValidationFeedback" />
                </div>
              </div>
              <p v-if="matchedCandidate?.requiredOkValue || matchedCandidate?.requiredNgValue" class="text-xs text-fg-subtle">
                契约要求：OK={{ matchedCandidate.requiredOkValue || '--' }}，NG={{ matchedCandidate.requiredNgValue || '--' }}
              </p>
            </div>

            <div v-else class="grid grid-cols-2 gap-2.5">
              <div class="flex flex-col gap-1.5">
                <label for="decision-comparator-select" class="text-xs font-medium text-fg-muted">OK 比较符</label>
                <select
                  id="decision-comparator-select" :value="bindingDraft.comparator ?? ''" :disabled="readOnly || validating"
                  data-testid="decision-comparator-select" :class="SELECT_SM_CLASS"
                  @change="handleComparatorChange(($event.target as HTMLSelectElement).value)"
                >
                  <option value="">请选择比较符</option>
                  <option v-for="opt in COMPARATOR_OPTIONS" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
                </select>
              </div>
              <div class="flex flex-col gap-1.5">
                <label for="decision-threshold-input" class="text-xs font-medium text-fg-muted">阈值</label>
                <input id="decision-threshold-input" v-model="thresholdText" type="number" step="any" placeholder="输入数值阈值" :disabled="readOnly || validating" data-testid="decision-threshold-input" :class="INPUT_CLASS" @input="clearValidationFeedback" />
              </div>
            </div>
          </div>

          <div class="flex shrink-0 flex-col gap-1.5">
            <label for="decision-missing-policy" class="text-xs font-medium text-fg-muted">缺失判定策略</label>
            <select id="decision-missing-policy" v-model="missingDecisionPolicy" :disabled="readOnly || validating" data-testid="decision-missing-policy-select" :class="SELECT_LG_CLASS" @change="clearValidationFeedback">
              <option v-for="opt in POLICY_OPTIONS" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
            </select>
            <p class="text-xs text-fg-subtle">当来源算子未产出绑定输出值时采用的缺失处理策略。</p>
          </div>

          <div class="flex shrink-0 flex-col gap-1 rounded-xl border border-[var(--cv-hairline)] bg-toolbar/60 p-3.5 text-xs text-fg-muted" data-testid="decision-rule-summary">
            <div class="font-semibold text-fg">当前规则摘要</div>
            <div>{{ ruleSummary.ruleText }}</div>
            <div class="text-fg-subtle">缺失信号策略：{{ ruleSummary.policyLabel }}</div>
          </div>
        </div>

        <div class="flex shrink-0 items-center justify-between gap-2 border-t border-[var(--cv-hairline)] bg-toolbar/40 px-5 py-3.5">
          <UiButton type="button" variant="secondary" size="sm" :disabled="validating" data-testid="decision-validate-btn" @click="handleValidateOnly">
            <Loader2 v-if="validating" class="size-3.5 animate-spin" /><span>{{ validating ? '校验中...' : '校验配置' }}</span>
          </UiButton>
          <div class="flex items-center gap-2">
            <UiButton type="button" variant="secondary" size="sm" :disabled="validating" data-testid="decision-cancel-btn" @click="handleOpenChange(false)">取消</UiButton>
            <UiButton type="button" variant="primary" size="sm" :disabled="readOnly || validating" data-testid="decision-apply-btn" @click="handleApply">
              <Loader2 v-if="validating" class="size-3.5 animate-spin" /><span>{{ bindingDraft ? '校验并应用' : '应用配置' }}</span>
            </UiButton>
          </div>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
