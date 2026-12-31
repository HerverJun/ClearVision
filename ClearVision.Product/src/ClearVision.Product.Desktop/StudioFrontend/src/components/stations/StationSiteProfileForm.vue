<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { Plus, Send, Sparkles, Trash2 } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import { useWorkspaceStore } from '@/stores/workspace';
import type { StationStatus } from '@/types/stations';

interface OverrideEntry {
  key: number;
  parameterId: string;
  label: string;
  valueType: 'number' | 'boolean' | 'string';
  value: string;
}

const props = defineProps<{
  station: StationStatus;
  disabled?: boolean;
}>();

const emit = defineEmits<{
  apply: [payloadJson: string];
}>();

const workspaceStore = useWorkspaceStore();
let nextRowKey = 1;
const entries = ref<OverrideEntry[]>([]);
const advancedJson = ref('{\n  "profileVersion": "1.0",\n  "overrides": []\n}');
const jsonDirty = ref(false);
const validationError = ref('');

const workspaceCandidates = computed(() => {
  const list: Array<{ parameterId: string; label: string; valueType: 'number' | 'boolean' | 'string'; value: string }> = [];
  const rawGvs: unknown = workspaceStore.currentProject?.globalVariables;
  let gvItems: Array<Record<string, unknown>> = [];
  if (Array.isArray(rawGvs)) {
    gvItems = rawGvs as Array<Record<string, unknown>>;
  } else if (rawGvs && typeof rawGvs === 'object' && Array.isArray((rawGvs as Record<string, unknown>).variables)) {
    gvItems = (rawGvs as Record<string, unknown>).variables as Array<Record<string, unknown>>;
  } else if (typeof rawGvs === 'string' && rawGvs.trim()) {
    try {
      const parsed = JSON.parse(rawGvs);
      if (Array.isArray(parsed)) gvItems = parsed as Array<Record<string, unknown>>;
      else if (parsed && typeof parsed === 'object' && Array.isArray((parsed as Record<string, unknown>).variables)) {
        gvItems = (parsed as Record<string, unknown>).variables as Array<Record<string, unknown>>;
      }
    } catch {
      gvItems = [];
    }
  }
  for (const gv of gvItems) {
    const name = String(gv.name ?? gv.Name ?? '').trim();
    if (!name) continue;
    const typeLower = String(gv.valueType ?? gv.ValueType ?? gv.dataType ?? gv.DataType ?? '').toLowerCase();
    const valueType: 'number' | 'boolean' | 'string' =
      typeLower === 'bool' || typeLower === 'boolean'
        ? 'boolean'
        : typeLower === 'int' || typeLower === 'int32' || typeLower === 'int64' || typeLower === 'double' || typeLower === 'float' || typeLower === 'decimal' || typeLower === 'number'
          ? 'number'
          : 'string';
    const rawInitial = gv.initialValue ?? gv.InitialValue ?? gv.value ?? gv.Value ?? '';
    list.push({
      parameterId: name,
      label: `全局变量 · ${name}`,
      valueType,
      value: rawInitial === null || rawInitial === undefined ? '' : String(rawInitial),
    });
  }

  const operators = workspaceStore.currentProject?.flow?.operators ?? [];
  for (const rawOp of operators) {
    const op = rawOp as Record<string, unknown>;
    const opId = String(op.id ?? op.Id ?? '').trim();
    if (!opId) continue;
    const opLabel = String(op.title ?? op.name ?? op.Name ?? op.type ?? opId);
    const params = Array.isArray(op.parameters) ? op.parameters : [];
    for (const rawParam of params) {
      if (!rawParam || typeof rawParam !== 'object') continue;
      const p = rawParam as Record<string, unknown>;
      const paramName = String(p.name ?? p.Name ?? '').trim();
      const rawVal = p.value ?? p.Value ?? p.defaultValue ?? p.DefaultValue;
      if (!paramName || rawVal === null || rawVal === undefined || typeof rawVal === 'object') continue;
      const typeLower = String(p.dataType ?? p.DataType ?? '').toLowerCase();
      const valueType: 'number' | 'boolean' | 'string' =
        typeof rawVal === 'boolean' || typeLower === 'bool' || typeLower === 'boolean'
          ? 'boolean'
          : typeof rawVal === 'number' || typeLower === 'int' || typeLower === 'double' || typeLower === 'float'
            ? 'number'
            : 'string';
      list.push({
        parameterId: `${opId}:${paramName}`,
        label: `${opLabel} · ${String(p.displayName ?? paramName)}`,
        valueType,
        value: String(rawVal),
      });
    }
  }
  return list;
});

function buildPayloadObject() {
  const overrides = entries.value
    .map((row) => {
      const id = row.parameterId.trim();
      if (!id) return null;
      let parsedValue: unknown = row.value;
      if (row.valueType === 'number') {
        const num = Number(row.value);
        parsedValue = Number.isFinite(num) ? num : 0;
      } else if (row.valueType === 'boolean') {
        parsedValue = row.value === 'true';
      }
      return { parameterId: id, value: parsedValue };
    })
    .filter((item): item is { parameterId: string; value: unknown } => item !== null);
  return {
    profileVersion: '1.0',
    packageId: props.station.packageId || '',
    overrides,
  };
}

function syncJsonFromForm(): void {
  advancedJson.value = JSON.stringify(buildPayloadObject(), null, 2);
  jsonDirty.value = false;
  validationError.value = '';
}

watch(
  () => props.station.stationId,
  () => {
    entries.value = [];
    syncJsonFromForm();
  },
  { immediate: true }
);

function addEmptyRow(): void {
  entries.value.push({
    key: nextRowKey++,
    parameterId: '',
    label: '',
    valueType: 'number',
    value: '0',
  });
  syncJsonFromForm();
}

function importFromWorkspace(): void {
  const existingIds = new Set(entries.value.map((e) => e.parameterId.trim()));
  for (const item of workspaceCandidates.value) {
    if (!existingIds.has(item.parameterId)) {
      entries.value.push({
        key: nextRowKey++,
        parameterId: item.parameterId,
        label: item.label,
        valueType: item.valueType,
        value: item.value,
      });
      existingIds.add(item.parameterId);
    }
  }
  syncJsonFromForm();
}

function removeRow(key: number): void {
  entries.value = entries.value.filter((item) => item.key !== key);
  syncJsonFromForm();
}

function handleJsonInput(raw: string): void {
  advancedJson.value = raw;
  jsonDirty.value = true;
  validationError.value = '';
}

function handleSubmit(): void {
  validationError.value = '';
  let payloadText = advancedJson.value;
  if (!jsonDirty.value) {
    const emptyRow = entries.value.find((row) => !row.parameterId.trim());
    if (emptyRow) {
      validationError.value = '请填写所有参数项的参数标识，或删除空行后再下发。';
      return;
    }
    payloadText = JSON.stringify(buildPayloadObject(), null, 2);
  } else {
    try {
      const parsed = JSON.parse(payloadText);
      if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
        validationError.value = '高级参数配置必须是 JSON 对象格式';
        return;
      }
    } catch {
      validationError.value = '高级参数配置必须是合法 JSON 格式';
      return;
    }
  }
  emit('apply', payloadText);
}
</script>

<template>
  <div class="mt-3 grid gap-2.5 rounded-lg border border-border bg-toolbar/65 p-3" data-testid="station-site-profile-form">
    <div class="flex flex-wrap items-center justify-between gap-2">
      <div>
        <div class="text-xs font-semibold text-fg">现场参数下发</div>
        <p class="text-[11px] text-fg-subtle">按参数表单覆盖工站运行包参数，无需手写协议报文。</p>
      </div>
      <div class="flex items-center gap-1.5">
        <UiButton
          v-if="workspaceCandidates.length > 0"
          size="xs"
          variant="ghost"
          :disabled="disabled"
          data-testid="btn-import-workspace-params"
          @click="importFromWorkspace"
        >
          <Sparkles class="size-3" /> 导入当前工程参数 ({{ workspaceCandidates.length }})
        </UiButton>
        <UiButton
          size="xs"
          variant="secondary"
          :disabled="disabled"
          data-testid="btn-add-site-param"
          @click="addEmptyRow"
        >
          <Plus class="size-3" /> 添加参数项
        </UiButton>
      </div>
    </div>

    <div v-if="entries.length > 0" class="grid gap-2">
      <div
        v-for="row in entries"
        :key="row.key"
        class="grid grid-cols-1 gap-1.5 rounded-md border border-border bg-surface p-2 sm:grid-cols-[minmax(0,1.2fr)_92px_minmax(0,1fr)_auto]"
      >
        <div class="min-w-0">
          <input
            v-model="row.parameterId"
            type="text"
            :disabled="disabled"
            placeholder="参数标识（如全局变量名）"
            class="h-7 w-full rounded border border-border bg-bg px-2 text-xs text-fg focus:border-action focus:outline-none"
            @input="syncJsonFromForm"
          />
          <div v-if="row.label" class="mt-0.5 truncate text-[10.5px] text-fg-subtle">{{ row.label }}</div>
        </div>
        <select
          v-model="row.valueType"
          :disabled="disabled"
          class="h-7 rounded border border-border bg-bg px-1.5 text-xs text-fg focus:border-action focus:outline-none"
          @change="syncJsonFromForm"
        >
          <option value="number">数值</option>
          <option value="boolean">开关</option>
          <option value="string">文本</option>
        </select>
        <select
          v-if="row.valueType === 'boolean'"
          v-model="row.value"
          :disabled="disabled"
          class="h-7 rounded border border-border bg-bg px-2 text-xs text-fg focus:border-action focus:outline-none"
          @change="syncJsonFromForm"
        >
          <option value="true">开启 (true)</option>
          <option value="false">关闭 (false)</option>
        </select>
        <input
          v-else
          v-model="row.value"
          :type="row.valueType === 'number' ? 'number' : 'text'"
          step="any"
          :disabled="disabled"
          placeholder="覆盖值"
          class="h-7 w-full rounded border border-border bg-bg px-2 text-xs text-fg focus:border-action focus:outline-none"
          @input="syncJsonFromForm"
        />
        <button
          type="button"
          aria-label="删除参数项"
          :disabled="disabled"
          class="grid size-7 place-items-center rounded text-fg-subtle hover:bg-ng-soft hover:text-ng cursor-pointer disabled:opacity-40"
          @click="removeRow(row.key)"
        >
          <Trash2 class="size-3.5" />
        </button>
      </div>
    </div>
    <p v-else class="rounded-md bg-surface/70 px-2.5 py-2 text-[11px] text-fg-subtle">
      暂未添加参数覆写项。点击「添加参数项」或从当前工程导入参数。
    </p>

    <details class="rounded-md border border-border/70 bg-surface/60 px-2.5 py-1.5" data-testid="station-site-profile-advanced">
      <summary class="cursor-pointer select-none text-[11px] font-medium text-fg-muted">
        高级：直接编辑下发报文 (JSON)
      </summary>
      <textarea
        :value="advancedJson"
        :disabled="disabled"
        rows="4"
        data-testid="station-site-profile-advanced-json"
        class="mt-2 w-full rounded border border-border bg-surface p-2 font-mono text-xs text-fg focus:border-action focus:outline-none"
        @input="handleJsonInput(($event.target as HTMLTextAreaElement).value)"
      />
    </details>

    <div class="flex items-center justify-between gap-2">
      <span v-if="validationError" class="text-xs text-ng-soft-fg">{{ validationError }}</span>
      <span v-else class="text-[11px] text-fg-subtle">下发后将由工站加载到当前生效配置</span>
      <UiButton
        size="xs"
        variant="secondary"
        :disabled="disabled"
        data-testid="btn-apply-site-profile"
        @click="handleSubmit"
      >
        <Send class="size-3" /> 下发参数配置
      </UiButton>
    </div>
  </div>
</template>
