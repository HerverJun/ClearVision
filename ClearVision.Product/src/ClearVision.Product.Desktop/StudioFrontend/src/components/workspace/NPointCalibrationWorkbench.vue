<script setup lang="ts">
import { computed, onBeforeUnmount, reactive, ref, watch } from 'vue';
import { DialogContent, DialogDescription, DialogOverlay, DialogPortal, DialogRoot, DialogTitle } from 'reka-ui';
import { AlertTriangle, CheckCircle2, Crosshair, Download, Loader2, Play, Save, X } from 'lucide-vue-next';
import type { RoiImageBounds } from '@/engine/features/flow-editor/roiGeometry.mjs';
import UiButton from '@/components/ui/UiButton.vue';
import NPointCanvasStage from '@/components/workspace/NPointCanvasStage.vue';
import NPointSampleTable from '@/components/workspace/NPointSampleTable.vue';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import {
  EMPTY_GUID, NPOINT_SOLVER_FIELDS, clearSampleSolveFields, createDefaultSolverOptions,
  createNPointSessionId, describeNPointSaveError, downloadCandidateBundleJson,
  extractUpstreamPointCandidates, findSolveArtifactId, formatNPointNumber,
  generateNinePointTemplate, isNPointCalibrationNode, isNPointWorkbenchEnabled,
  normalizeNPointSample, parsePastedPointSamples, readFiniteNumber, readNPointInitialConfig,
  reindexNPointSamples, saveNPointCalibrationAsset, solveNPointDraft, toSolveRequestSamples,
} from '@/lib/npointCalibrationModel';
import { normalizeBase64ImageSrc } from '@/lib/roiEditorModel';
import { useWorkspaceStore } from '@/stores/workspace';
import type {
  NPointCalibrationMode, NPointSample, NPointSaveAssetResponse, NPointSolveResult, NPointSolverOptions,
} from '@/types/npointCalibration';
import type { FlowOperatorNode, NodePreviewResult, OperatorMetadata } from '@/types/studio';

const props = withDefaults(
  defineProps<{
    node: FlowOperatorNode | null; metadata?: OperatorMetadata | null; projectId?: string;
    sourceImageBase64?: string | null; previewResult?: NodePreviewResult | null; readOnly?: boolean;
  }>(),
  { metadata: null, projectId: '', sourceImageBase64: null, previewResult: null, readOnly: false }
);
const emit = defineEmits<{ saved: [response: NPointSaveAssetResponse] }>();
const workspace = useWorkspaceStore();
const modalOpen = ref(false);
const draft = reactive({
  sessionId: createNPointSessionId(), mode: 'Affine' as NPointCalibrationMode, unit: 'mm',
  solverOptions: createDefaultSolverOptions(), samples: [] as NPointSample[],
  selectedSampleId: null as string | null, imageBounds: null as RoiImageBounds | null, imageIdentity: '',
  solving: false, solveError: '', lastSolveResult: null as NPointSolveResult | null,
  candidateBundleJson: null as string | null, solveArtifactId: null as string | null,
  diagnostics: [] as string[], actionNotice: '', assetIdInput: '', savingAsset: false,
  saveError: '', savedAssetInfo: null as { assetId: string; revision: number } | null,
});
let solveSequence = 0;
let solveAbort: AbortController | null = null;

const visible = computed(() => isNPointCalibrationNode(props.node) && isNPointWorkbenchEnabled());
const nodeDisplayName = computed(() => (props.node ? props.node.title || props.node.name || props.node.type : ''));
const effectiveProjectId = computed(() => props.projectId || workspace.currentProject?.id || '');
const effectiveRevision = computed(() => workspace.persistenceRevision);
const effectiveImageSrc = computed(() =>
  normalizeBase64ImageSrc(
    props.sourceImageBase64 ?? props.previewResult?.inputImageBase64 ?? workspace.previewResult?.inputImageBase64 ?? workspace.previewInputImageBase64 ?? null
  )
);
const upstreamCandidates = computed(() =>
  extractUpstreamPointCandidates(props.previewResult?.outputData ?? workspace.previewResult?.outputData ?? null, draft.imageBounds)
);
const enabledSampleCount = computed(() => draft.samples.filter((s) => s.enabled).length);
const canFormalSave = computed(() =>
  Boolean(draft.lastSolveResult?.accepted && draft.solveArtifactId && effectiveProjectId.value && effectiveRevision.value !== null)
);
const statusBadge = computed(() => {
  if (draft.savedAssetInfo) return { text: '已保存资产', cls: 'border-ok/35 bg-ok-soft text-ok-soft-fg' };
  if (draft.lastSolveResult?.accepted) return { text: '草稿已达标', cls: 'border-ok/35 bg-ok-soft text-ok-soft-fg' };
  if (draft.lastSolveResult) return { text: '未达标', cls: 'border-warn/35 bg-warn-soft text-warn-soft-fg' };
  return { text: '草稿候选', cls: 'border-action/30 bg-action-soft text-action-soft-fg' };
});
const metricCards = computed(() => {
  const r = draft.lastSolveResult;
  return [
    { label: '达标状态', value: r ? (r.accepted ? 'Accepted' : 'Rejected') : '-', ok: Boolean(r?.accepted) },
    { label: '变换模型', value: r?.transformModel || draft.mode, ok: false },
    { label: '平均误差(px)', value: formatNPointNumber(r?.meanError, 3), ok: false },
    { label: '最大误差(px)', value: formatNPointNumber(r?.maxError, 3), ok: false },
    { label: '内点数', value: r ? `${r.inlierCount}/${r.totalSampleCount}` : '-', ok: false },
    { label: '内点率', value: r ? `${formatNPointNumber(r.inlierRatio * 100, 1)}%` : '-', ok: false },
  ];
});

function invalidateSolve(clearRows = true): void {
  Object.assign(draft, {
    solveError: '', saveError: '', actionNotice: '', lastSolveResult: null,
    candidateBundleJson: null, solveArtifactId: null, diagnostics: [], savedAssetInfo: null,
  });
  if (clearRows) draft.samples = clearSampleSolveFields(draft.samples);
}

function resetFromNode(): void {
  solveAbort?.abort();
  solveAbort = null;
  solveSequence += 1;
  const init = readNPointInitialConfig(props.node, props.metadata);
  Object.assign(draft, {
    solving: false, savingAsset: false, sessionId: createNPointSessionId(), mode: init.mode, unit: init.unit,
    solverOptions: init.solverOptions, samples: init.samples,
    selectedSampleId: init.samples[0]?.sampleId ?? null, assetIdInput: '',
  });
  invalidateSolve(false);
}

function mutateSamples(next: NPointSample[], notice = '', selectedId?: string | null): void {
  if (props.readOnly) return;
  draft.samples = reindexNPointSamples(clearSampleSolveFields(next));
  if (selectedId !== undefined) draft.selectedSampleId = selectedId;
  invalidateSolve(false);
  if (notice) draft.actionNotice = notice;
}

function handleMoveSample({ index, direction }: { index: number; direction: -1 | 1 }): void {
  const target = index + direction;
  if (target < 0 || target >= draft.samples.length) return;
  const copy = [...draft.samples];
  const [moved] = copy.splice(index, 1);
  copy.splice(target, 0, moved!);
  mutateSamples(copy);
}

function handleDeleteSample(index: number): void {
  const copy = draft.samples.filter((_, i) => i !== index);
  const nextSel = draft.selectedSampleId && copy.some((s) => s.sampleId === draft.selectedSampleId)
    ? draft.selectedSampleId : (copy[0]?.sampleId ?? null);
  mutateSamples(copy, '', nextSel);
}

function handleImportUpstream(): void {
  if (upstreamCandidates.value.length === 0) { draft.actionNotice = '当前节点预览输出中未检测到上游点或圆心候选'; return; }
  const appended = upstreamCandidates.value.map((c, i) =>
    normalizeNPointSample({ pixelX: c.pixelX, pixelY: c.pixelY }, draft.samples.length + i, c.source)
  );
  mutateSamples([...draft.samples, ...appended], `已从上游输出提取 ${appended.length} 个像素点候选`, appended[0]?.sampleId ?? null);
}

function handleApplyPaste(text: string): void {
  const parsed = parsePastedPointSamples(text);
  if (parsed.length === 0) { draft.actionNotice = '未解析到有效点对，请检查 CSV (x,y,wx,wy) 或 JSON 格式'; return; }
  mutateSamples([...draft.samples, ...parsed], `已导入 ${parsed.length} 条点对样本`, parsed[0]?.sampleId ?? null);
}

function handleSolverOptionChange(key: keyof NPointSolverOptions, event: Event): void {
  const num = readFiniteNumber((event.target as HTMLInputElement).value);
  if (num === null) return;
  draft.solverOptions = { ...draft.solverOptions, [key]: num };
  invalidateSolve();
}

async function handleSolve(): Promise<void> {
  if (!props.node) return;
  const seq = ++solveSequence;
  solveAbort?.abort();
  const controller = new AbortController();
  solveAbort = controller;
  Object.assign(draft, { solving: true, solveError: '', saveError: '', actionNotice: '' });
  try {
    const res = await solveNPointDraft({
      sessionId: draft.sessionId, projectId: effectiveProjectId.value || EMPTY_GUID,
      targetNodeId: props.node.id || EMPTY_GUID, debugSessionId: workspace.debugSessionId || EMPTY_GUID,
      clientRequestSequence: seq, flowRevision: workspace.flowRevision, imageIdentity: draft.imageIdentity,
      mode: draft.mode, unit: draft.unit.trim() || 'mm', solverOptions: draft.solverOptions,
      samples: toSolveRequestSamples(draft.samples),
    }, { signal: controller.signal });
    if (seq !== solveSequence) return;
    draft.samples = (res.samples ?? []).map((item, idx) =>
      normalizeNPointSample(item as unknown as Record<string, unknown>, idx, item.source || 'Imported')
    );
    Object.assign(draft, {
      lastSolveResult: res.lastSolveResult ?? null, candidateBundleJson: res.candidateBundleJson ?? null,
      solveArtifactId: findSolveArtifactId(res), savedAssetInfo: null,
      diagnostics: [...(res.diagnostics ?? []), ...(res.lastSolveResult?.diagnostics ?? [])],
      solveError: res.success ? '' : (res.errorMessage || '草稿求解失败'),
    });
  } catch (err) {
    if (seq !== solveSequence || isStaleSessionError(err) || (err instanceof DOMException && err.name === 'AbortError')) return;
    draft.solveError = describeApiError(err, '草稿求解失败');
  } finally {
    if (seq === solveSequence) draft.solving = false;
  }
}

function handleExportCandidate(): void {
  if (!draft.candidateBundleJson || !props.node) return;
  const filename = downloadCandidateBundleJson({
    projectId: effectiveProjectId.value || 'no-project', targetNodeId: props.node.id,
    sessionId: draft.sessionId, candidateBundleJson: draft.candidateBundleJson,
  });
  draft.actionNotice = `已导出候选 JSON：${filename}`;
}

async function handleFormalSave(): Promise<void> {
  if (draft.savingAsset || !props.node || !canFormalSave.value) return;
  const targetProjectId = effectiveProjectId.value;
  const targetNodeId = props.node.id;
  const requestSessionId = draft.sessionId;
  const requestAssetId = draft.assetIdInput.trim();
  Object.assign(draft, { savingAsset: true, saveError: '', actionNotice: '' });
  try {
    const res = await saveNPointCalibrationAsset(targetProjectId, {
      expectedPersistenceRevision: effectiveRevision.value!,
      ...(requestAssetId ? { assetId: requestAssetId } : {}),
      sessionId: requestSessionId,
      targetNodeId,
      imageIdentity: draft.imageIdentity,
      solveArtifactId: draft.solveArtifactId!,
    });
    const savedProjectId = res.projectId || targetProjectId;
    workspace.syncCalibrationAssetSaved(savedProjectId, res.persistenceRevision, res.assets ?? null);
    if (effectiveProjectId.value === savedProjectId && draft.sessionId === requestSessionId) {
      draft.savedAssetInfo = { assetId: res.asset?.assetId || requestAssetId || 'calibration-asset', revision: res.persistenceRevision };
      emit('saved', res);
    }
  } catch (err) {
    if (!isStaleSessionError(err) && effectiveProjectId.value === targetProjectId && draft.sessionId === requestSessionId) {
      draft.saveError = describeNPointSaveError(err);
    }
  } finally {
    if (effectiveProjectId.value === targetProjectId && draft.sessionId === requestSessionId) {
      draft.savingAsset = false;
    }
  }
}

function computeImageIdentity(src: string | null | undefined): string {
  if (!src) return '';
  let hash = 0x811c9dc5;
  for (let i = 0; i < src.length; i += 1) {
    hash ^= src.charCodeAt(i);
    hash = Math.imul(hash, 0x01000193);
  }
  return `${src.length}:${(hash >>> 0).toString(16)}`;
}

watch(effectiveImageSrc, (src) => {
  const nextId = computeImageIdentity(src);
  if (nextId !== draft.imageIdentity) { draft.imageIdentity = nextId; if (draft.solveArtifactId) invalidateSolve(); }
}, { immediate: true });
watch(() => [effectiveProjectId.value, props.node?.id ?? ''] as const, () => { modalOpen.value = false; resetFromNode(); }, { immediate: true });
onBeforeUnmount(() => { solveAbort?.abort(); solveAbort = null; });
</script>

<template>
  <section v-if="visible" class="rounded-md border border-border bg-toolbar/60 p-2.5 space-y-2" data-testid="npoint-workbench-card">
    <div class="flex items-center justify-between gap-2">
      <div class="flex items-center gap-1.5 min-w-0">
        <Crosshair class="size-3.5 shrink-0 text-action" />
        <span class="text-xs font-semibold text-fg truncate">N 点标定工作台</span>
      </div>
      <span class="shrink-0 rounded border px-1.5 py-0.25 text-xs font-medium" :class="statusBadge.cls" data-testid="npoint-status-badge">{{ statusBadge.text }}</span>
    </div>

    <div class="rounded border border-border bg-surface px-2 py-1.5 font-mono text-xs tabular-nums text-fg space-y-0.5" data-testid="npoint-card-summary">
      <div>模式: {{ draft.mode }} · 样本 {{ enabledSampleCount }}/{{ draft.samples.length }} ({{ draft.unit }})</div>
      <div v-if="draft.lastSolveResult" class="text-xs text-fg-muted">
        Mean {{ formatNPointNumber(draft.lastSolveResult.meanError, 3) }}px · Max {{ formatNPointNumber(draft.lastSolveResult.maxError, 3) }}px · 内点 {{ draft.lastSolveResult.inlierCount }}/{{ draft.lastSolveResult.totalSampleCount }}
      </div>
      <div v-if="draft.savedAssetInfo" class="text-xs text-ok-soft-fg">资产 {{ draft.savedAssetInfo.assetId }} (rev #{{ draft.savedAssetInfo.revision }})</div>
    </div>

    <p class="text-xs leading-snug text-fg-subtle">草稿求解验证后可正式保存为工程资产，不会自动覆盖算子参数。</p>

    <UiButton variant="primary" size="xs" class="w-full" data-testid="btn-open-npoint-workbench" @click="modalOpen = true">
      <Crosshair class="size-3.5" /><span>打开 N 点标定工作台</span>
    </UiButton>

    <DialogRoot v-model:open="modalOpen" :unmount-on-hide="false">
      <DialogPortal>
        <DialogOverlay class="cv-overlay-anim fixed inset-0 z-[150] bg-black/50 backdrop-blur-[1px]" />
        <DialogContent
          class="cv-dialog-anim fixed top-1/2 left-1/2 z-[160] flex h-[min(820px,calc(100vh-28px))] w-[min(1180px,calc(100vw-28px))] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-[10px] border border-border bg-surface cv-shadow-float focus:outline-none"
          data-testid="npoint-workbench-modal"
        >
          <div class="flex shrink-0 items-center justify-between gap-3 border-b border-border px-4 py-2.5">
            <div class="min-w-0">
              <div class="flex items-center gap-2">
                <DialogTitle class="truncate text-sm font-semibold text-fg">N 点标定工作台 · {{ nodeDisplayName }}</DialogTitle>
                <span class="rounded border px-1.5 py-0.25 text-xs font-medium" :class="statusBadge.cls">{{ statusBadge.text }}</span>
              </div>
              <DialogDescription class="mt-0.5 truncate text-xs text-fg-subtle">
                仅草稿求解，未正式保存前不写入工程资产；保存后也不会自动修改 NPointCalibration 算子参数
              </DialogDescription>
            </div>
            <div class="flex shrink-0 items-center gap-1.5">
              <UiButton variant="primary" size="xs" :disabled="draft.solving" data-testid="btn-npoint-solve" @click="handleSolve">
                <Loader2 v-if="draft.solving" class="size-3.5 animate-spin" /><Play v-else class="size-3.5" />
                <span>{{ draft.solving ? '求解中...' : '重新求解' }}</span>
              </UiButton>
              <UiButton variant="secondary" size="xs" :disabled="!draft.candidateBundleJson" data-testid="btn-npoint-export" @click="handleExportCandidate">
                <Download class="size-3.5" /><span>导出候选 JSON</span>
              </UiButton>
              <button type="button" aria-label="关闭" class="ml-1 grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg cursor-pointer" @click="modalOpen = false">
                <X class="size-4" />
              </button>
            </div>
          </div>

          <div v-if="modalOpen" class="grid flex-1 min-h-0 grid-cols-1 gap-3 overflow-hidden p-3 lg:grid-cols-[minmax(0,1.1fr)_minmax(0,1fr)]">
            <div class="flex min-h-0 flex-col gap-2.5 overflow-hidden">
              <NPointCanvasStage
                class="flex-1 min-h-0" :image-src="effectiveImageSrc" :samples="draft.samples" :selected-sample-id="draft.selectedSampleId"
                :active="modalOpen" :read-only="readOnly"
                @pick-point="(pt) => { const s = normalizeNPointSample(pt, draft.samples.length, 'ManualClick'); mutateSamples([...draft.samples, s], '', s.sampleId); }"
                @sync-samples="({ samples, selectedSampleId }) => mutateSamples(samples, '', selectedSampleId)"
                @select-sample="(id) => (draft.selectedSampleId = id)" @bounds-change="(b) => (draft.imageBounds = b)"
              />
              <div class="shrink-0 rounded-lg border border-border bg-toolbar/50 p-2.5 space-y-2" data-testid="npoint-solve-metrics">
                <div class="grid grid-cols-3 gap-1.5 sm:grid-cols-6 text-xs">
                  <div v-for="c in metricCards" :key="c.label" class="rounded border border-border bg-surface px-2 py-1">
                    <div class="text-xs text-fg-subtle">{{ c.label }}</div>
                    <strong class="font-mono tabular-nums" :class="c.ok ? 'text-ok-soft-fg' : 'text-fg'">{{ c.value }}</strong>
                  </div>
                </div>
                <div v-if="draft.solveError" class="flex items-start gap-1.5 rounded border border-ng/35 bg-ng-soft px-2 py-1 text-xs text-ng-soft-fg" data-testid="npoint-solve-error">
                  <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" /><span>{{ draft.solveError }}</span>
                </div>
                <ul v-if="draft.diagnostics.length > 0" class="max-h-16 overflow-y-auto space-y-0.5 text-xs text-fg-muted" data-testid="npoint-diagnostics">
                  <li v-for="(item, idx) in draft.diagnostics" :key="idx">• {{ item }}</li>
                </ul>
              </div>
            </div>

            <div class="flex min-h-0 flex-col gap-2.5 overflow-y-auto pr-0.5">
              <div class="rounded-lg border border-border bg-toolbar/40 p-2.5">
                <div class="grid grid-cols-2 gap-2 sm:grid-cols-4 text-xs">
                  <label class="space-y-0.5">
                    <span class="text-xs text-fg-subtle">变换模式</span>
                    <select :value="draft.mode" :disabled="readOnly" class="cv-native-select appearance-none w-full rounded border border-border bg-surface pl-2 pr-7 py-1 text-xs text-fg focus:border-action focus:outline-none" data-testid="npoint-mode-select" @change="(e) => { draft.mode = (e.target as HTMLSelectElement).value as NPointCalibrationMode; invalidateSolve(); }">
                      <option value="Affine">Affine (≥3 点)</option>
                      <option value="Perspective">Perspective (≥4 点)</option>
                    </select>
                  </label>
                  <label class="space-y-0.5">
                    <span class="text-xs text-fg-subtle">物理单位</span>
                    <input :value="draft.unit" :disabled="readOnly" class="w-full rounded border border-border bg-surface px-2 py-1 text-xs text-fg focus:border-action focus:outline-none" data-testid="npoint-unit-input" @change="(e) => { draft.unit = (e.target as HTMLInputElement).value.trim() || 'mm'; invalidateSolve(); }" />
                  </label>
                  <label v-for="f in NPOINT_SOLVER_FIELDS" :key="f.key" class="space-y-0.5">
                    <span class="text-xs text-fg-subtle">{{ f.label }}</span>
                    <input type="number" :step="f.step" :value="draft.solverOptions[f.key]" :disabled="readOnly" class="w-full rounded border border-border bg-surface px-2 py-1 font-mono text-xs tabular-nums text-fg focus:border-action focus:outline-none" :data-testid="`npoint-opt-${f.key}`" @change="handleSolverOptionChange(f.key, $event)" />
                  </label>
                </div>
              </div>

              <NPointSampleTable
                :samples="draft.samples" :selected-sample-id="draft.selectedSampleId" :upstream-count="upstreamCandidates.length" :read-only="readOnly"
                @select-sample="(id) => (draft.selectedSampleId = id)"
                @update-sample="({ index, patch }) => mutateSamples(draft.samples.map((s, i) => (i === index ? { ...s, ...patch } : s)))"
                @move-sample="handleMoveSample" @delete-sample="handleDeleteSample"
                @apply-template9="() => { const g = generateNinePointTemplate(draft.imageBounds); mutateSamples(g, '已生成 9 点网格模板（请补充对应世界坐标）', g[0]?.sampleId ?? null); }"
                @import-upstream="handleImportUpstream" @apply-paste="handleApplyPaste" @clear-samples="mutateSamples([], '', null)"
              />

              <div class="rounded-lg border border-border bg-toolbar/50 p-2.5 space-y-2" data-testid="npoint-formal-save-card">
                <div class="flex items-center justify-between gap-2">
                  <span class="text-xs font-semibold text-fg">正式保存工程标定资产</span>
                  <span class="font-mono text-xs tabular-nums text-fg-muted">rev #{{ effectiveRevision ?? '-' }}</span>
                </div>
                <div class="flex flex-wrap items-center gap-2">
                  <input v-model="draft.assetIdInput" type="text" :disabled="readOnly || draft.savingAsset" placeholder="资产 ID（可选，如 calib-station-1）" class="min-w-[180px] flex-1 rounded border border-border bg-surface px-2.5 py-1.5 font-mono text-xs text-fg focus:border-action focus:outline-none disabled:opacity-60" data-testid="npoint-asset-id-input" />
                  <UiButton variant="primary" size="sm" :disabled="readOnly || draft.savingAsset || !canFormalSave" data-testid="btn-npoint-formal-save" @click="handleFormalSave">
                    <Loader2 v-if="draft.savingAsset" class="size-3.5 animate-spin" /><Save v-else class="size-3.5" />
                    <span>{{ draft.savingAsset ? '保存中...' : '正式保存工程资产' }}</span>
                  </UiButton>
                </div>
                <p v-if="!readOnly && draft.lastSolveResult && !draft.lastSolveResult.accepted" class="text-xs text-warn-soft-fg">当前求解结果未达标（Accepted = false），请调整样本或验收阈值并重新求解后再保存。</p>
                <div v-if="draft.actionNotice" class="text-xs text-fg-muted" data-testid="npoint-action-notice">{{ draft.actionNotice }}</div>
                <div v-if="draft.saveError" class="flex items-start gap-1.5 rounded border border-ng/35 bg-ng-soft px-2.5 py-1.5 text-xs text-ng-soft-fg" data-testid="npoint-save-error">
                  <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" /><span>{{ draft.saveError }}</span>
                </div>
                <div v-if="draft.savedAssetInfo" class="flex items-start gap-1.5 rounded border border-ok/35 bg-ok-soft px-2.5 py-1.5 text-xs text-ok-soft-fg" data-testid="npoint-save-success">
                  <CheckCircle2 class="mt-0.5 size-3.5 shrink-0 text-ok" />
                  <span>已保存资产 {{ draft.savedAssetInfo.assetId }}（工程修订 rev #{{ draft.savedAssetInfo.revision }}），未改动算子参数。</span>
                </div>
              </div>
            </div>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>
  </section>
</template>
