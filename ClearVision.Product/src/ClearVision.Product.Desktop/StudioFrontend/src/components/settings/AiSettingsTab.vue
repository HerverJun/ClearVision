<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import {
  AlertTriangle,
  Bot,
  ChevronDown,
  ChevronRight,
  Lock,
  Plus,
  RefreshCw,
} from 'lucide-vue-next';
import AiProviderCatalogPicker from '@/components/settings/AiProviderCatalogPicker.vue';
import AiProviderWorkspace from '@/components/settings/AiProviderWorkspace.vue';
import UiButton from '@/components/ui/UiButton.vue';
import { isStaleSessionError } from '@/lib/apiClient';
import { formatAiSettingsError, getAiModelDisplayLabel } from '@/lib/aiSettingsModel';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import { useAiModelsStore } from '@/stores/aiModels';
import { useAuthStore } from '@/stores/auth';
import type {
  AiBatchAddModelItem,
  AiDiscoverModelsRequest,
  AiDiscoverModelsResponse,
  AiModelUpdateRequest,
  AiProviderWriteRequest,
} from '@/types/aiModels';

const SELECT_CLS =
  'cv-native-select h-8.5 rounded-md border border-border bg-surface px-2.5 text-[13px] text-fg focus:border-action focus:outline-none disabled:opacity-60';

const auth = useAuthStore();
const store = useAiModelsStore();

const addingProvider = ref(false);
const routingExpanded = ref(false);
const errorBanner = ref('');

const isAdmin = computed(() => auth.isAdmin);
const canCreate = computed(() => auth.hasCapability(Capabilities.AI_MODELS_CREATE));
const canUpdate = computed(() => auth.hasCapability(Capabilities.AI_MODELS_UPDATE));
const canDelete = computed(() => auth.hasCapability(Capabilities.AI_MODELS_DELETE));
const canSetDefault = computed(() => auth.hasCapability(Capabilities.AI_MODELS_SET_DEFAULT));
const canTest = computed(() => auth.hasCapability(Capabilities.AI_MODELS_TEST));

const selectedPreset = computed(() => {
  const pid = store.selectedProvider?.presetId;
  return pid ? (store.catalog.presets.find((p) => p.id === pid) ?? null) : null;
});

const showCatalogPicker = computed(
  () => addingProvider.value || (isAdmin.value && !store.loading && store.providers.length === 0)
);

async function runAction<T>(task: () => Promise<T>, successMsg: string | null, fallbackErr: string): Promise<T | undefined> {
  errorBanner.value = '';
  try {
    const res = await task();
    if (successMsg) pushToast(successMsg, 'success');
    return res;
  } catch (err) {
    if (isStaleSessionError(err)) return undefined;
    const msg = formatAiSettingsError(err, fallbackErr);
    errorBanner.value = msg;
    pushToast(msg, 'error');
    return undefined;
  }
}

const handleReload = () => runAction(() => store.loadAll(isAdmin.value), null, '加载 AI 配置失败');

async function handleCreateProvider(payload: { provider: AiProviderWriteRequest; initialModels: AiBatchAddModelItem[] }): Promise<void> {
  const beforeCount = store.providers.length;
  const created = await runAction(
    () => store.createProviderWithModels(payload.provider, payload.initialModels),
    `已添加服务商：${payload.provider.name || payload.provider.presetId}`,
    '添加服务商失败'
  );
  if (created || store.providers.length > beforeCount) addingProvider.value = false;
}

const handleSaveProvider = (payload: AiProviderWriteRequest) => {
  const id = store.selectedProvider?.id;
  if (!id) return;
  void runAction(() => store.updateProvider(id, payload), '服务商连接已保存', '保存服务商失败');
};

const handleClearProviderKey = () => {
  const id = store.selectedProvider?.id;
  if (!id) return;
  void runAction(() => store.updateProvider(id, { apiKeyOperation: 'clear' }), '已清空 API Key', '清空密钥失败');
};

const handleDeleteProvider = () => {
  const target = store.selectedProvider;
  if (!target) return;
  void runAction(() => store.deleteProvider(target.id), `已删除服务商：${target.name}`, '删除服务商失败');
};

const handleAddModels = async (items: AiBatchAddModelItem[]) => {
  const id = store.selectedProvider?.id;
  if (!id || items.length === 0) return;
  const res = await runAction(() => store.addModels(id, items), null, '添加模型失败');
  if (res) {
    const count = res.added?.length ?? 0;
    pushToast(count > 0 ? `已添加 ${count} 个模型` : '所选模型已存在', count > 0 ? 'success' : 'info');
  }
};

const handleUpdateModel = (payload: { id: string; data: AiModelUpdateRequest }) =>
  void runAction(() => store.updateModel(payload.id, payload.data), '模型设置已更新', '更新模型失败');

const handleDeleteModel = (id: string) =>
  void runAction(() => store.deleteModel(id), '模型已删除', '删除模型失败');

const handleSetDefault = (modelId: string) =>
  void runAction(() => store.updateRouting({ activeModelId: modelId }), '默认模型已切换', '切换默认模型失败');

const handleSetPlanner = (modelId: string) =>
  void runAction(
    () => store.updateRouting({ updatePlanner: true, plannerModelId: modelId || null }),
    '规划模型路由已更新',
    '更新规划模型失败'
  );

const handleSetFallback = (modelId: string) =>
  void runAction(
    () => store.updateRouting({ updateFallback: true, fallbackModelId: modelId || null }),
    '备用模型路由已更新',
    '更新备用模型失败'
  );

async function handleTestModel(id: string): Promise<void> {
  const res = await runAction(() => store.testModel(id), null, '测试连接失败');
  if (res) {
    pushToast(
      res.connectionOk
        ? `连接测试成功 (${res.latencyMs} ms)`
        : `连接测试失败：${res.sanitizedMessage || res.message || res.errorCode}`,
      res.connectionOk ? 'success' : 'error'
    );
  }
}

async function handleDiscover(
  request: AiDiscoverModelsRequest,
  onResult: (res: AiDiscoverModelsResponse) => void
): Promise<void> {
  errorBanner.value = '';
  try {
    const res = await store.discoverModels(request);
    onResult(res);
  } catch (err) {
    if (isStaleSessionError(err)) return;
    const msg = formatAiSettingsError(err, '获取上游模型失败');
    errorBanner.value = msg;
    pushToast(msg, 'error');
    onResult({ ok: false, errorCode: 'request_failed', message: msg, latencyMs: 0, models: [] });
  }
}

function selectProvider(id: string): void {
  addingProvider.value = false;
  store.selectedProviderId = id;
}

onMounted(() => {
  void handleReload();
});
</script>

<template>
  <div class="flex h-full flex-col gap-4 overflow-y-auto bg-bg p-4" data-testid="ai-settings-tab">
    <!-- 顶部栏：默认模型与折叠高级路由 -->
    <section class="rounded-lg border border-border bg-surface p-4 cv-shadow-card space-y-3">
      <div class="flex flex-wrap items-center justify-between gap-3">
        <div class="flex items-center gap-2">
          <Bot class="size-4 text-action" />
          <h2 class="text-sm font-semibold text-fg">AI 模型服务</h2>
        </div>

        <div class="flex flex-wrap items-center gap-2">
          <label class="flex items-center gap-2 text-xs text-fg-muted">
            <span>默认模型</span>
            <select
              :value="store.routing.activeModelId ?? ''"
              :disabled="!isAdmin || !canSetDefault || store.mutating || store.enabledModels.length === 0"
              data-testid="ai-default-model-select"
              :class="SELECT_CLS"
              @change="handleSetDefault(($event.target as HTMLSelectElement).value)"
            >
              <option v-if="store.enabledModels.length === 0" value="">暂无可用模型</option>
              <option v-for="m in store.enabledModels" :key="m.id" :value="m.id">
                {{ getAiModelDisplayLabel(m) }} ({{ m.model }})
              </option>
            </select>
          </label>
          <UiButton variant="secondary" size="xs" :disabled="store.loading" data-testid="btn-ai-reload" @click="handleReload">
            <RefreshCw class="size-3.5" :class="{ 'animate-spin': store.loading }" /><span>刷新</span>
          </UiButton>
        </div>
      </div>

      <!-- 折叠的高级路由（Planner / Fallback） -->
      <div v-if="isAdmin" class="border-t border-border pt-2.5">
        <button
          type="button"
          class="inline-flex items-center gap-1 text-xs text-fg-muted hover:text-fg cursor-pointer"
          data-testid="btn-toggle-advanced-routing"
          @click="routingExpanded = !routingExpanded"
        >
          <ChevronDown v-if="routingExpanded" class="size-3.5" /><ChevronRight v-else class="size-3.5" />
          <span>高级角色路由（规划 / 备用模型，默认全部跟随默认模型）</span>
        </button>

        <div v-if="routingExpanded" class="mt-2.5 grid grid-cols-1 gap-3 sm:grid-cols-2" data-testid="ai-advanced-routing-panel">
          <label class="grid gap-1 text-xs">
            <span class="text-fg-muted">规划模型 (Planner)</span>
            <select
              :value="store.routing.plannerModelId ?? ''"
              :disabled="!canSetDefault || store.mutating"
              data-testid="ai-planner-model-select"
              :class="SELECT_CLS"
              @change="handleSetPlanner(($event.target as HTMLSelectElement).value)"
            >
              <option value="">跟随默认模型</option>
              <option v-for="m in store.enabledModels" :key="m.id" :value="m.id">
                {{ getAiModelDisplayLabel(m) }} ({{ m.model }})
              </option>
            </select>
          </label>
          <label class="grid gap-1 text-xs">
            <span class="text-fg-muted">故障备用模型 (Fallback)</span>
            <select
              :value="store.routing.fallbackModelId ?? ''"
              :disabled="!canSetDefault || store.mutating"
              data-testid="ai-fallback-model-select"
              :class="SELECT_CLS"
              @change="handleSetFallback(($event.target as HTMLSelectElement).value)"
            >
              <option value="">不单独指定</option>
              <option v-for="m in store.enabledModels" :key="m.id" :value="m.id">
                {{ getAiModelDisplayLabel(m) }} ({{ m.model }})
              </option>
            </select>
          </label>
        </div>
      </div>
    </section>

    <div v-if="errorBanner" class="flex items-start gap-2 rounded-md border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg" role="alert" data-testid="ai-error-banner">
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" /><span>{{ errorBanner }}</span>
    </div>

    <!-- 非管理员只读视图 -->
    <template v-if="!isAdmin">
      <div class="flex items-center gap-2 rounded-md border border-border bg-toolbar/60 px-3 py-2 text-xs text-fg-muted" data-testid="ai-readonly-banner">
        <Lock class="size-3.5 shrink-0 text-fg-subtle" />
        <span>当前为只读安全视图，服务商连接、密钥与路由编辑仅管理员可用。</span>
      </div>
      <section class="grid grid-cols-1 gap-3 sm:grid-cols-2" data-testid="ai-readonly-model-list">
        <article
          v-for="m in store.models"
          :key="m.id"
          class="rounded-lg border border-border bg-surface p-3.5 cv-shadow-card space-y-1.5"
        >
          <div class="flex items-center justify-between gap-2">
            <span class="truncate text-sm font-medium text-fg">{{ getAiModelDisplayLabel(m) }}</span>
            <span
              class="rounded-full border px-2 py-0.5 text-[11px]"
              :class="m.isEnabled ? 'border-ok/30 bg-ok-soft text-ok-soft-fg' : 'border-border bg-toolbar text-fg-muted'"
            >
              {{ m.isActive ? '默认 · 已启用' : m.isEnabled ? '已启用' : '已停用' }}
            </span>
          </div>
          <div class="font-mono text-xs text-fg-muted">{{ m.model || '--' }}</div>
          <div class="text-xs text-fg-subtle">{{ m.provider || '--' }}</div>
        </article>
        <p v-if="!store.loading && store.models.length === 0" class="col-span-full py-6 text-center text-xs text-fg-subtle">
          暂无已配置的 AI 模型
        </p>
      </section>
    </template>

    <!-- 管理员 Provider-First 两栏工作区 -->
    <div v-else class="grid grid-cols-1 gap-4 lg:grid-cols-[240px_minmax(0,1fr)]">
      <aside class="flex flex-col gap-2 rounded-lg border border-border bg-surface p-3 cv-shadow-card">
        <div class="flex items-center justify-between px-1">
          <span class="text-xs font-semibold text-fg-muted">已配置服务商</span>
          <UiButton
            variant="secondary"
            size="xs"
            :disabled="!canCreate"
            data-testid="btn-add-provider"
            @click="addingProvider = true"
          >
            <Plus class="size-3.5" /><span>添加</span>
          </UiButton>
        </div>

        <nav class="flex flex-col gap-1" data-testid="ai-provider-list">
          <button
            v-for="p in store.providers"
            :key="p.id"
            type="button"
            class="flex flex-col items-start gap-0.5 rounded-md border px-2.5 py-2 text-left transition-colors cursor-pointer"
            :class="!showCatalogPicker && store.selectedProviderId === p.id
              ? 'border-action bg-action-soft/60 text-fg'
              : 'border-transparent hover:bg-toolbar/60 text-fg'"
            :data-testid="`ai-provider-item-${p.id}`"
            @click="selectProvider(p.id)"
          >
            <div class="flex w-full items-center justify-between gap-1.5">
              <span class="truncate text-[13px] font-medium">{{ p.name }}</span>
              <span
                class="size-2 shrink-0 rounded-full"
                :class="p.authMode === 'none' || p.hasApiKey ? 'bg-ok' : 'bg-warn'"
                :title="p.authMode === 'none' ? '无需密钥' : p.hasApiKey ? '已配置密钥' : '未配置密钥'"
              />
            </div>
            <span class="text-[11px] text-fg-subtle">{{ p.modelCount }} 个模型</span>
          </button>

          <p v-if="!store.loading && store.providers.length === 0" class="px-2 py-4 text-center text-xs text-fg-subtle">
            尚未配置服务商
          </p>
        </nav>
      </aside>

      <div class="min-w-0">
        <AiProviderCatalogPicker
          v-if="showCatalogPicker"
          :presets="store.catalog.presets"
          :custom-protocols="store.catalog.customProtocols"
          :saving="store.mutating"
          :can-create="canCreate"
          :can-cancel="store.providers.length > 0"
          @submit="handleCreateProvider"
          @cancel="addingProvider = false"
        />
        <AiProviderWorkspace
          v-else-if="store.selectedProvider"
          :provider="store.selectedProvider"
          :preset="selectedPreset"
          :custom-protocols="store.catalog.customProtocols"
          :models="store.modelsForSelectedProvider"
          :active-model-id="store.routing.activeModelId"
          :can-update="canUpdate"
          :can-delete="canDelete"
          :can-test="canTest"
          :mutating="store.mutating"
          :discovering="store.discovering"
          :testing-model-id="store.testingModelId"
          :last-test-result-by-id="store.lastTestResultById"
          @save-provider="handleSaveProvider"
          @clear-key="handleClearProviderKey"
          @delete-provider="handleDeleteProvider"
          @add-models="handleAddModels"
          @update-model="handleUpdateModel"
          @delete-model="handleDeleteModel"
          @set-default="handleSetDefault"
          @test-model="handleTestModel"
          @discover="handleDiscover"
        />
      </div>
    </div>
  </div>
</template>
