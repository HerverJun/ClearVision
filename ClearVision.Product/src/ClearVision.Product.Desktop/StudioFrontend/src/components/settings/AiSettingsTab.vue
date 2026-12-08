<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref } from 'vue';
import { DialogContent, DialogDescription, DialogOverlay, DialogPortal, DialogRoot, DialogTitle } from 'reka-ui';
import {
  AlertTriangle, Bot, CheckCircle2, KeyRound, Link2, Loader2, Lock, Plus, RefreshCw,
  Search, Sparkles, Trash2, X,
} from 'lucide-vue-next';
import { isStaleSessionError } from '@/lib/apiClient';
import { createAiModelFormDraft, formatAiSettingsError, getAiModelDisplayLabel, hasAiModelRole, type AiModelFormDraft } from '@/lib/aiSettingsModel';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import { useAiModelsStore } from '@/stores/aiModels';
import { useAuthStore } from '@/stores/auth';
import AiDiscoverPanel, { type DiscoverDraftContext } from '@/components/settings/AiDiscoverPanel.vue';
import AiModelDetailForm from '@/components/settings/AiModelDetailForm.vue';
import UiButton from '@/components/ui/UiButton.vue';
import type {
  AiBatchAddModelItem, AiDiscoverModelsRequest, AiEndpointPreviewRequest, AiModelItem,
  AiModelUpdateRequest, AiProviderSummary, AiReasoningSupportRequest,
} from '@/types/aiModels';

const auth = useAuthStore();
const store = useAiModelsStore();

const errorBanner = ref('');
const discoverOpen = ref(false);
const discoverTargetProviderId = ref<string | null>(null);
const discoverDraftOverride = ref<DiscoverDraftContext | null>(null);
const hasUnsavedConnection = ref(false);
const deleteCandidate = ref<AiModelItem | null>(null);
const reloadConfirmOpen = ref(false);
const formHydrateVersion = ref(0);
const detailFormRef = ref<InstanceType<typeof AiModelDetailForm> | null>(null);
const discoverAnchorRef = ref<HTMLElement | null>(null);
let endpointAbort: AbortController | null = null;
let reasoningAbort: AbortController | null = null;

const isAdmin = computed(() => auth.isAdmin);
const canCreate = computed(() => auth.hasCapability(Capabilities.AI_MODELS_CREATE));
const canUpdate = computed(() => auth.hasCapability(Capabilities.AI_MODELS_UPDATE));
const canDelete = computed(() => auth.hasCapability(Capabilities.AI_MODELS_DELETE));
const canActivate = computed(() => auth.hasCapability(Capabilities.AI_MODELS_ACTIVATE));
const canSetDefault = computed(() => auth.hasCapability(Capabilities.AI_MODELS_SET_DEFAULT));
const canTest = computed(() => auth.hasCapability(Capabilities.AI_MODELS_TEST));

const selectedProvider = computed<AiProviderSummary | null>(() => {
  const pid = store.selectedModel?.providerId;
  return pid ? (store.providers.find((p) => p.id === pid) ?? null) : null;
});
const selectedSharedCount = computed(() => {
  const pid = store.selectedModel?.providerId;
  return pid ? store.models.filter((m) => m.providerId === pid).length : 0;
});
const discoverProvider = computed<AiProviderSummary | null>(() => {
  const pid = discoverTargetProviderId.value ?? store.selectedModel?.providerId ?? null;
  if (!pid) return null;
  const fromList = store.providers.find((p) => p.id === pid);
  if (fromList) return fromList;
  const m = store.selectedModel;
  if (m && m.providerId === pid) {
    return {
      id: pid, name: m.provider || pid, provider: m.provider, protocol: m.protocol,
      baseUrl: m.baseUrl ?? '', authMode: m.authMode, authHeaderName: m.authHeaderName,
      hasApiKey: Boolean(m.hasApiKey), apiKeyMasked: m.apiKeyMasked ?? '',
      extraHeaders: m.extraHeaders, extraQuery: m.extraQuery, extraBody: m.extraBody, modelCount: 1,
    };
  }
  return null;
});
const discoverBatchTargetProviderId = computed<string | null>(
  () => discoverTargetProviderId.value ?? store.selectedModel?.providerId ?? null
);

const discoverDraftContext = computed<DiscoverDraftContext>(() => {
  if (discoverDraftOverride.value) return discoverDraftOverride.value;
  if (discoverProvider.value) {
    return {
      provider: discoverProvider.value.provider, protocol: String(discoverProvider.value.protocol ?? 'openai_compatible'),
      baseUrl: discoverProvider.value.baseUrl, authMode: String(discoverProvider.value.authMode ?? 'bearer'),
      authHeaderName: String(discoverProvider.value.authHeaderName ?? ''),
      wireApi: String(store.selectedModel?.wireApi ?? 'chat_completions'),
    };
  }
  if (store.selectedModel) {
    const d = createAiModelFormDraft(store.selectedModel);
    return {
      provider: d.provider, protocol: d.protocol, baseUrl: d.baseUrl, authMode: d.authMode,
      authHeaderName: d.authHeaderName, wireApi: d.wireApi,
    };
  }
  return { provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: '', authMode: 'bearer', authHeaderName: '', wireApi: 'chat_completions' };
});

const discoverExistingModelIds = computed(() => {
  const pid = discoverProvider.value?.id ?? store.selectedModel?.providerId ?? null;
  return pid ? store.models.filter((m) => m.providerId === pid).map((m) => m.model) : [];
});

const discoverBatchAddBlockReason = computed(() => {
  const pid = discoverProvider.value?.id ?? store.selectedModel?.providerId ?? null;
  if (!pid) return '请先保存当前模型以绑定服务商后再批量添加。';
  const sameAsSelected = store.selectedModel?.providerId === pid;
  if (sameAsSelected && hasUnsavedConnection.value) {
    return '当前模型存在未保存的连接修改，请先保存当前模型连接配置后再批量添加。';
  }
  const savedBaseUrl = (discoverProvider.value?.baseUrl || (sameAsSelected ? store.selectedModel?.baseUrl : '') || '').trim();
  if (!savedBaseUrl) {
    return '当前服务商尚未保存有效连接地址，请先保存当前模型连接配置后再批量添加。';
  }
  return '';
});

const persistenceDegradedSummary = computed(() => {
  if (store.persistenceHealth?.degraded) {
    const failures = store.persistenceHealth.activeFailures ?? [];
    return failures.length > 0
      ? failures.map((f) => `${f.authority}/${f.operation} (${f.errorCode})`).join('；')
      : 'AI 辅助持久化当前处于降级状态，主模型配置读写不受阻塞。';
  }
  return store.persistenceHealthError
    ? `持久化健康检查暂不可用（${formatAiSettingsError(store.persistenceHealthError, '服务降级')}），模型列表仍可正常查看。`
    : '';
});

function reportError(err: unknown, fallback: string): void {
  if (isStaleSessionError(err)) return;
  const msg = formatAiSettingsError(err, fallback);
  errorBanner.value = msg;
  pushToast(msg, 'error');
}

async function runAction(task: () => Promise<unknown>, successMsg: string | null, errorFallback: string): Promise<void> {
  errorBanner.value = '';
  try {
    await task();
    if (successMsg) pushToast(successMsg, 'success');
  } catch (err) {
    reportError(err, errorFallback);
  }
}

const executeReload = async (hydrateForm: boolean): Promise<void> => {
  await runAction(async () => {
    await store.loadAll(isAdmin.value);
    if (hydrateForm) {
      endpointAbort?.abort();
      endpointAbort = null;
      reasoningAbort?.abort();
      reasoningAbort = null;
      store.clearPreviews();
      formHydrateVersion.value += 1;
    }
  }, null, '加载 AI 模型列表失败');
};
const handleManualReload = (): void => {
  if (detailFormRef.value?.isDirty()) {
    reloadConfirmOpen.value = true;
    return;
  }
  void executeReload(true);
};
const handleConfirmReload = async (): Promise<void> => {
  reloadConfirmOpen.value = false;
  await executeReload(true);
};
const handleCreateModel = () => runAction(() => store.createModel(), '已创建新模型草稿，请补充连接与模型标识后保存', '创建模型失败');
const handleSaveModel = (payload: AiModelUpdateRequest) => {
  const target = store.selectedModel;
  if (!target) return Promise.resolve();
  return runAction(async () => {
    await store.updateModel(target.id, payload);
    if (!store.listSyncError) formHydrateVersion.value += 1;
  }, '模型配置已保存', '保存模型配置失败');
};
const runRoleAction = (task: () => Promise<unknown>, successMsg: string, errorFallback: string) =>
  runAction(async () => {
    const wasClean = !detailFormRef.value?.isDirty();
    await task();
    if (wasClean && !store.listSyncError) formHydrateVersion.value += 1;
  }, successMsg, errorFallback);
const handleActivate = (model: AiModelItem) => runRoleAction(() => store.activateModel(model.id), `已激活模型：${getAiModelDisplayLabel(model)}`, '切换激活模型失败');
const handleSetPlanner = (model: AiModelItem) => runRoleAction(() => store.setDefaultPlanner(model.id), `已将 ${getAiModelDisplayLabel(model)} 设为默认 Planner`, '设置默认 Planner 失败');
const handleSetShadowEval = (model: AiModelItem) => runRoleAction(() => store.setDefaultShadowEval(model.id), `已将 ${getAiModelDisplayLabel(model)} 设为默认 ShadowEval`, '设置默认 ShadowEval 失败');

async function handleSaveAndTestModel(payload: AiModelUpdateRequest): Promise<void> {
  const target = store.selectedModel;
  if (!target) return;
  await runAction(async () => {
    await store.updateModel(target.id, payload);
    if (!store.listSyncError) formHydrateVersion.value += 1;
    const res = await store.testModel(target.id);
    pushToast(res.connectionOk ? `连接测试成功 (${res.latencyMs} ms)` : `连接测试失败：${res.sanitizedMessage || res.message || res.errorCode}`, res.connectionOk ? 'success' : 'error');
  }, null, '测试模型连接失败');
}

async function handleQuickTest(model: AiModelItem): Promise<void> {
  await runAction(async () => {
    const res = await store.testModel(model.id);
    pushToast(res.connectionOk ? `${getAiModelDisplayLabel(model)} 连通正常 (${res.latencyMs} ms)` : `测试失败：${res.sanitizedMessage || res.message || res.errorCode}`, res.connectionOk ? 'success' : 'error');
  }, null, '测试模型连接失败');
}

async function handleConfirmDelete(): Promise<void> {
  const target = deleteCandidate.value;
  if (!target) return;
  errorBanner.value = '';
  try {
    await store.deleteModel(target.id);
    deleteCandidate.value = null;
    pushToast(`已删除模型：${getAiModelDisplayLabel(target)}`, 'success');
  } catch (err) {
    deleteCandidate.value = null;
    reportError(err, '删除模型失败');
  }
}

function handleSelectModel(id: string): void {
  endpointAbort?.abort();
  endpointAbort = null;
  reasoningAbort?.abort();
  reasoningAbort = null;
  store.selectModel(id);
  store.clearDiscoverResult();
  discoverTargetProviderId.value = null;
  discoverDraftOverride.value = null;
}

function openDiscoverForProvider(providerId: string | null, formDraft?: AiModelFormDraft): void {
  discoverTargetProviderId.value = providerId;
  discoverDraftOverride.value = formDraft
    ? {
        provider: formDraft.provider, protocol: formDraft.protocol, baseUrl: formDraft.baseUrl,
        authMode: formDraft.authMode, authHeaderName: formDraft.authHeaderName,
        wireApi: formDraft.wireApi,
      }
    : null;
  store.clearDiscoverResult();
  discoverOpen.value = true;
  void nextTick(() => {
    discoverAnchorRef.value?.scrollIntoView?.({ behavior: 'smooth', block: 'nearest' });
  });
}

const handleDiscoverModels = (req: AiDiscoverModelsRequest) => runAction(() => store.discoverProviderModels(req), null, '上游模型发现失败');

async function handleBatchAddModels(payload: { providerId: string; wireApi: string; models: AiBatchAddModelItem[] }): Promise<void> {
  await runAction(async () => {
    const res = await store.batchAddProviderModels(payload.providerId, { wireApi: payload.wireApi, models: payload.models });
    pushToast(`已批量添加 ${res.added?.length ?? 0} 个模型${res.skipped ? `（跳过 ${res.skipped} 个已存在）` : ''}`, 'success');
  }, null, '批量添加模型失败');
}

function handleUseDiscoveredModel(
  modelId: string,
  connection?: { provider: string; protocol: string; baseUrl: string; authMode: string; authHeaderName: string; apiKey?: string },
): void {
  detailFormRef.value?.applyModelId(modelId, connection);
  const syncedUrl = connection?.baseUrl?.trim();
  pushToast(
    syncedUrl ? `已填入模型标识与连接地址 (${syncedUrl})，保存后生效` : `已填入模型标识：${modelId}，保存后生效`,
    'info',
  );
}

function handleInvalidateEndpoint(): void {
  endpointAbort?.abort();
  endpointAbort = null;
  store.invalidateEndpointPreview();
}

function handleInvalidateReasoning(): void {
  reasoningAbort?.abort();
  reasoningAbort = null;
  store.invalidateReasoningSupportPreview();
}

async function handlePreviewEndpoint(payload: { modelId: string; request: AiEndpointPreviewRequest }): Promise<void> {
  endpointAbort?.abort();
  endpointAbort = new AbortController();
  try {
    await store.previewEndpoint(payload.request, { signal: endpointAbort.signal, targetModelId: payload.modelId });
  } catch { /* 取消或失败不阻断编辑 */ }
}

async function handleQueryReasoning(payload: { modelId: string; request: AiReasoningSupportRequest }): Promise<void> {
  reasoningAbort?.abort();
  reasoningAbort = new AbortController();
  try {
    await store.queryReasoningSupport(payload.request, { signal: reasoningAbort.signal, targetModelId: payload.modelId });
  } catch { /* 失败回退默认 Auto */ }
}

onMounted(() => { void executeReload(false); });
onBeforeUnmount(() => { endpointAbort?.abort(); reasoningAbort?.abort(); });
</script>

<template>
  <div class="flex h-full flex-col gap-4 overflow-y-auto bg-bg p-4" data-testid="ai-settings-tab">
    <section class="rounded-lg border border-border bg-surface p-4 cv-shadow-card">
      <div class="flex flex-wrap items-start justify-between gap-3">
        <div class="min-w-0 space-y-1.5">
          <div class="flex flex-wrap items-center gap-2">
            <Bot class="size-4 shrink-0 text-action" />
            <h2 class="text-base font-semibold text-fg">AI 模型设置</h2>
            <span class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-xs tabular-nums text-fg-muted">{{ store.models.length }} 个模型</span>
          </div>
          <div class="flex flex-wrap items-center gap-2 text-xs" data-testid="ai-effective-roles">
            <span class="inline-flex items-center gap-1 rounded-full border border-ok/30 bg-ok-soft px-2 py-0.5 font-medium text-ok-soft-fg">
              <CheckCircle2 class="size-3" />当前激活：{{ store.effectiveRoles.active ? getAiModelDisplayLabel(store.effectiveRoles.active) : '未设置' }}
            </span>
            <span class="inline-flex items-center gap-1 rounded-full border border-action/30 bg-action-soft px-2 py-0.5 font-medium text-action-soft-fg">
              Planner：{{ store.effectiveRoles.planner ? getAiModelDisplayLabel(store.effectiveRoles.planner) : '未指定' }}
            </span>
            <span class="inline-flex items-center gap-1 rounded-full border border-info/30 bg-info-soft px-2 py-0.5 font-medium text-info-soft-fg">
              ShadowEval：{{ store.effectiveRoles.shadowEval ? getAiModelDisplayLabel(store.effectiveRoles.shadowEval) : '未指定' }}
            </span>
          </div>
        </div>
        <div class="flex flex-wrap items-center gap-2">
          <UiButton variant="secondary" size="sm" :disabled="store.loading || store.mutating" data-testid="btn-ai-reload" @click="handleManualReload">
            <RefreshCw class="size-3.5" :class="store.loading && 'animate-spin'" /><span>刷新</span>
          </UiButton>
          <UiButton variant="secondary" size="sm" :disabled="!canTest || store.mutating" data-testid="btn-ai-open-discover" @click="openDiscoverForProvider(store.selectedModel?.providerId ?? null)">
            <Search class="size-3.5" /><span>上游发现</span>
          </UiButton>
          <UiButton variant="primary" size="sm" :disabled="!canCreate || store.mutating" data-testid="btn-ai-create" @click="handleCreateModel">
            <Plus class="size-3.5" /><span>新建模型</span>
          </UiButton>
        </div>
      </div>

      <div v-if="store.isPersistenceDegraded" class="mt-3 flex items-start gap-2 rounded-md border border-warn/35 bg-warn-soft px-3 py-2 text-xs text-warn-soft-fg" role="status" data-testid="ai-persistence-health-banner">
        <AlertTriangle class="mt-0.5 size-4 shrink-0 text-warn" />
        <div class="min-w-0"><span class="font-semibold">AI 持久化健康降级告警：</span><span>{{ persistenceDegradedSummary }}</span></div>
      </div>

      <div v-if="!isAdmin" class="mt-3 flex items-start gap-2 rounded-md border border-info/30 bg-info-soft px-3 py-2 text-xs text-info-soft-fg" role="status" data-testid="ai-readonly-banner">
        <Lock class="mt-0.5 size-3.5 shrink-0 text-info" />
        <span>当前账号仅可查看 AI 模型安全子集（非管理员只读视图），敏感连接配置、API Key 及变更操作均已隐藏或禁用。</span>
      </div>
    </section>

    <div v-if="store.listSyncError" class="flex items-start gap-2 rounded-lg border border-warn/35 bg-warn-soft px-3.5 py-2.5 text-xs text-warn-soft-fg" role="status" data-testid="ai-list-sync-banner">
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
      <span>配置已写入，但刷新模型列表失败（{{ store.listSyncError }}），请点击「刷新」同步最新列表。</span>
    </div>

    <div v-if="errorBanner" class="flex items-start gap-2 rounded-lg border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg" role="alert" data-testid="ai-error-banner">
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" /><span>{{ errorBanner }}</span>
    </div>

    <div class="grid min-h-0 flex-1 grid-cols-1 gap-4 xl:grid-cols-[minmax(320px,400px)_1fr]">
      <!-- 左侧：服务商共享连接分组与模型列表 -->
      <section class="flex flex-col gap-3" data-testid="ai-provider-groups">
        <div v-if="store.loading && store.models.length === 0" class="rounded-lg border border-border bg-surface p-6 text-center text-xs text-fg-subtle">
          <span class="inline-flex items-center gap-2"><Loader2 class="size-3.5 animate-spin" />正在加载 AI 模型...</span>
        </div>
        <div v-else-if="store.models.length === 0" class="rounded-lg border border-border bg-surface p-6 text-center text-xs text-fg-subtle">暂无 AI 模型配置</div>

        <div v-for="group in store.providerGroups" :key="group.key" class="overflow-hidden rounded-lg border border-border bg-surface cv-shadow-card" :data-testid="`ai-provider-group-${group.providerId ?? group.key}`">
          <div class="flex items-center justify-between gap-2 border-b border-border bg-toolbar/70 px-3 py-2">
            <div class="min-w-0">
              <div class="flex items-center gap-1.5 text-xs font-semibold text-fg">
                <span class="truncate">{{ group.title }}</span>
                <span class="rounded border border-border bg-surface px-1.5 py-0.5 font-mono text-xs text-fg-muted">{{ group.models.length }}</span>
                <span v-if="isAdmin" class="inline-flex items-center gap-0.5 rounded px-1.5 py-0.5 text-xs" :class="group.hasApiKey ? 'bg-ok-soft text-ok-soft-fg' : 'bg-toolbar text-fg-subtle'">
                  <KeyRound class="size-2.5" />{{ group.hasApiKey ? '已配 Key' : '无 Key' }}
                </span>
              </div>
              <div v-if="group.subtitle" class="mt-0.5 truncate font-mono text-xs text-fg-subtle">{{ group.subtitle }}</div>
            </div>
            <UiButton v-if="group.providerId && canTest" variant="ghost" size="xs" :data-testid="`btn-group-discover-${group.providerId}`" @click="openDiscoverForProvider(group.providerId)">
              <Sparkles class="size-3" /><span>发现</span>
            </UiButton>
          </div>

          <div class="divide-y divide-border/70">
            <div v-for="item in group.models" :key="item.id" class="p-3 transition-colors" :class="store.selectedModelId === item.id ? 'bg-action-soft/45' : 'hover:bg-toolbar/40'" :data-testid="`ai-model-row-${item.id}`">
              <button type="button" class="w-full min-w-0 text-left cursor-pointer" :data-testid="`btn-select-model-${item.id}`" @click="handleSelectModel(item.id)">
                <div class="flex flex-wrap items-center gap-1.5">
                  <span class="truncate text-xs font-semibold text-fg">{{ getAiModelDisplayLabel(item) }}</span>
                  <span v-if="item.isActive" class="rounded-full border border-ok/30 bg-ok-soft px-1.5 py-0.5 text-xs font-medium text-ok-soft-fg" :data-testid="`badge-active-${item.id}`">当前激活</span>
                  <span v-if="hasAiModelRole(item, 'planner')" class="rounded-full border border-action/30 bg-action-soft px-1.5 py-0.5 text-xs font-medium text-action-soft-fg" :data-testid="`badge-planner-${item.id}`">Planner</span>
                  <span v-if="hasAiModelRole(item, 'vision-agent-shadow-eval')" class="rounded-full border border-info/30 bg-info-soft px-1.5 py-0.5 text-xs font-medium text-info-soft-fg" :data-testid="`badge-shadow-${item.id}`">ShadowEval</span>
                  <span v-if="!item.isEnabled" class="rounded border border-border bg-toolbar px-1.5 py-0.5 text-xs text-fg-subtle">停用</span>
                </div>
                <div class="mt-0.5 truncate font-mono text-xs text-fg-muted">{{ item.model || '未填写模型标识' }}</div>
              </button>

              <div class="mt-2 flex flex-wrap items-center gap-1">
                <UiButton v-if="!item.isActive" variant="secondary" size="xs" :disabled="!canActivate || store.mutating" :data-testid="`btn-activate-${item.id}`" @click="handleActivate(item)">设为激活</UiButton>
                <UiButton variant="ghost" size="xs" :disabled="!canSetDefault || store.mutating" :data-testid="`btn-planner-${item.id}`" @click="handleSetPlanner(item)">Planner</UiButton>
                <UiButton variant="ghost" size="xs" :disabled="!canSetDefault || store.mutating" :data-testid="`btn-shadow-${item.id}`" @click="handleSetShadowEval(item)">ShadowEval</UiButton>
                <UiButton variant="ghost" size="xs" :disabled="!canTest || store.testingModelId === item.id" :data-testid="`btn-test-${item.id}`" @click="handleQuickTest(item)">
                  <Loader2 v-if="store.testingModelId === item.id" class="size-3 animate-spin" /><Link2 v-else class="size-3" /><span>测试</span>
                </UiButton>
                <UiButton variant="danger" size="xs" class="ml-auto" :disabled="!canDelete || store.mutating" :data-testid="`btn-delete-${item.id}`" @click="deleteCandidate = item">
                  <Trash2 class="size-3" /><span>删除</span>
                </UiButton>
              </div>
            </div>
          </div>
        </div>
      </section>

      <!-- 右侧：上游发现面板 + 所选模型详情 -->
      <div class="flex min-w-0 flex-col gap-4">
        <div ref="discoverAnchorRef">
          <AiDiscoverPanel
            v-if="discoverOpen"
            :saved-provider="discoverProvider"
            :batch-target-provider-id="discoverBatchTargetProviderId"
            :batch-target-provider-name="discoverProvider?.name ?? ''"
            :draft="discoverDraftContext"
            :existing-model-ids="discoverExistingModelIds"
            :discovering="store.discovering"
            :batch-adding="store.batchAdding"
            :result="store.discoverResult"
            :result-source="store.discoverResultSource"
            :can-discover="canTest"
            :can-batch-add="canCreate"
            :batch-add-block-reason="discoverBatchAddBlockReason"
            @discover="handleDiscoverModels"
            @batch-add="handleBatchAddModels"
            @use-model="handleUseDiscoveredModel"
            @close="discoverOpen = false"
          />
        </div>

        <AiModelDetailForm
          v-if="store.selectedModel"
          ref="detailFormRef"
          :model="store.selectedModel"
          :provider="selectedProvider"
          :shared-model-count="selectedSharedCount"
          :can-update="canUpdate"
          :can-test="canTest"
          :can-discover="canTest"
          :saving="store.mutating"
          :testing="store.testingModelId === store.selectedModel.id"
          :last-test-result="store.lastTestResultById[store.selectedModel.id] ?? null"
          :endpoint-preview="store.endpointPreview"
          :reasoning-support="store.reasoningSupportPreview"
          :hydrate-version="formHydrateVersion"
          @save="handleSaveModel"
          @test="handleSaveAndTestModel"
          @preview-endpoint="handlePreviewEndpoint"
          @invalidate-endpoint="handleInvalidateEndpoint"
          @query-reasoning="handleQueryReasoning"
          @invalidate-reasoning="handleInvalidateReasoning"
          @open-discover="(d) => openDiscoverForProvider(store.selectedModel?.providerId ?? null, d)"
          @connection-dirty="hasUnsavedConnection = $event"
        />
        <div v-else class="rounded-lg border border-border bg-surface p-8 text-center text-xs text-fg-subtle">
          请从左侧选择一个 AI 模型查看或编辑详情。
        </div>
      </div>
    </div>

    <DialogRoot :open="reloadConfirmOpen" @update:open="(open) => { if (!open) reloadConfirmOpen = false; }">
      <DialogPortal>
        <DialogOverlay class="cv-overlay-anim fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
        <DialogContent class="cv-dialog-anim fixed top-1/2 left-1/2 z-[160] w-[min(420px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none" data-testid="ai-reload-confirm-dialog">
          <DialogTitle class="text-sm font-semibold text-fg">确认刷新并重置未保存修改</DialogTitle>
          <DialogDescription class="mt-1 text-xs text-fg-muted">当前模型详情表单存在尚未保存的修改。继续刷新将拉取服务端最新配置并重置当前表单草稿。</DialogDescription>
          <div class="mt-4 flex justify-end gap-2">
            <UiButton variant="secondary" size="sm" data-testid="btn-ai-reload-cancel" @click="reloadConfirmOpen = false">取消</UiButton>
            <UiButton variant="primary" size="sm" data-testid="btn-ai-reload-confirm" @click="handleConfirmReload">放弃修改并刷新</UiButton>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>

    <DialogRoot :open="deleteCandidate !== null" @update:open="(open) => { if (!open && !store.mutating) deleteCandidate = null; }">
      <DialogPortal>
        <DialogOverlay class="cv-overlay-anim fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
        <DialogContent class="cv-dialog-anim fixed top-1/2 left-1/2 z-[160] w-[min(420px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none" data-testid="ai-delete-dialog">
          <div class="flex items-start justify-between gap-3">
            <div>
              <DialogTitle class="text-sm font-semibold text-fg">确认删除 AI 模型</DialogTitle>
              <DialogDescription class="mt-0.5 text-xs text-fg-subtle">删除后该模型的路由绑定将被移除；若为所属服务商的最后一个模型，对应密钥也会一并清理。</DialogDescription>
            </div>
            <button type="button" aria-label="关闭" class="grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg cursor-pointer" @click="deleteCandidate = null"><X class="size-4" /></button>
          </div>
          <div class="mt-3 rounded-md border border-border bg-toolbar px-3 py-2 text-xs text-fg">
            目标模型：<strong>{{ deleteCandidate ? getAiModelDisplayLabel(deleteCandidate) : '' }}</strong>
          </div>
          <div class="mt-4 flex justify-end gap-2">
            <UiButton variant="secondary" size="sm" :disabled="store.mutating" data-testid="btn-ai-delete-cancel" @click="deleteCandidate = null">取消</UiButton>
            <UiButton variant="danger" size="sm" :disabled="store.mutating" data-testid="btn-ai-delete-confirm" @click="handleConfirmDelete">
              <Loader2 v-if="store.mutating" class="size-3.5 animate-spin" /><span>确认删除</span>
            </UiButton>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>
  </div>
</template>
