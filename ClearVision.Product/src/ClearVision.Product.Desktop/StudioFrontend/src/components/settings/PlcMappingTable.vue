<script setup lang="ts">
import { computed } from 'vue';
import { Plus, Trash2, Table2 } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import {
  PLC_DATA_TYPES,
  PLC_PROTOCOL_META,
  type PlcAddressMapping,
  type PlcProtocol,
  type PlcValidationIssue,
} from '@/types/plc';

const props = defineProps<{
  protocol: PlcProtocol;
  mappings: PlcAddressMapping[];
  validationErrors: PlcValidationIssue[];
  disabled: boolean;
}>();

const emit = defineEmits<{
  add: [];
  update: [index: number, patch: Partial<PlcAddressMapping>];
  remove: [index: number];
}>();

const protocolMeta = computed(() => PLC_PROTOCOL_META[props.protocol]);

function getRowFieldErrors(index: number, field: string): string[] {
  return props.validationErrors
    .filter(
      (issue) =>
        issue.protocol === props.protocol &&
        issue.section === 'mapping' &&
        issue.field === field &&
        issue.index === index
    )
    .map((issue) => issue.message);
}

function handleTextInput(index: number, field: 'name' | 'address' | 'description', event: Event): void {
  const target = event.target as HTMLInputElement;
  emit('update', index, { [field]: target.value });
}

function handleDataTypeChange(index: number, event: Event): void {
  const target = event.target as HTMLSelectElement;
  emit('update', index, { dataType: target.value });
}

function handleAccessChange(index: number, event: Event): void {
  const target = event.target as HTMLSelectElement;
  emit('update', index, { canWrite: target.value === 'true' });
}
</script>

<template>
  <section
    class="rounded-lg border border-border bg-surface cv-shadow-card"
    data-testid="plc-mapping-section"
  >
    <div class="flex flex-wrap items-center justify-between gap-2 border-b border-border px-4 py-3">
      <div class="flex items-center gap-2 min-w-0">
        <Table2 class="size-4 shrink-0 text-fg-muted" />
        <div class="min-w-0">
          <h3 class="text-[13px] font-semibold text-fg">
            {{ protocolMeta.shortLabel }} 地址映射表
          </h3>
          <p class="text-xs text-fg-subtle">
            地址示例：{{ protocolMeta.addressExample }} · 共 {{ mappings.length }} 项
          </p>
        </div>
      </div>

      <UiButton
        variant="secondary"
        size="xs"
        :disabled="disabled"
        :title="disabled ? '当前账号没有编辑 PLC 配置的权限' : '新增一条 PLC 变量地址映射'"
        data-testid="btn-plc-add-mapping"
        @click="emit('add')"
      >
        <Plus class="size-3.5" />
        <span>添加变量</span>
      </UiButton>
    </div>

    <div class="overflow-x-auto">
      <table class="w-full min-w-[680px] border-collapse text-left text-[13px]">
        <thead>
          <tr class="border-b border-border bg-toolbar text-xs text-fg-muted">
            <th class="w-40 px-3 py-2 font-medium">变量名称</th>
            <th class="w-44 px-3 py-2 font-medium">PLC 地址</th>
            <th class="w-28 px-3 py-2 font-medium">数据类型</th>
            <th class="w-24 px-3 py-2 font-medium">读/写</th>
            <th class="px-3 py-2 font-medium">注释说明</th>
            <th class="w-16 px-3 py-2 text-right font-medium">操作</th>
          </tr>
        </thead>

        <tbody class="divide-y divide-border/70">
          <tr v-if="mappings.length === 0">
            <td
              colspan="6"
              class="px-4 py-10 text-center text-xs text-fg-subtle"
              data-testid="plc-mapping-empty"
            >
              暂无地址映射，点击右上角「添加变量」创建当前协议的变量映射。
            </td>
          </tr>

          <tr
            v-for="(item, index) in mappings"
            :key="index"
            class="align-top transition-colors hover:bg-toolbar/60"
            :data-testid="`plc-mapping-row-${index}`"
          >
            <td class="px-3 py-2">
              <input
                type="text"
                :value="item.name"
                :disabled="disabled"
                placeholder="如 Trigger"
                :data-testid="`plc-mapping-name-${index}`"
                class="h-9 w-full rounded-md border bg-surface px-2.5 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
                :class="getRowFieldErrors(index, 'name').length ? 'border-ng' : 'border-border'"
                @input="handleTextInput(index, 'name', $event)"
              />
              <p
                v-for="(msg, errIdx) in getRowFieldErrors(index, 'name')"
                :key="errIdx"
                class="mt-1 text-xs text-ng-soft-fg"
              >
                {{ msg }}
              </p>
            </td>

            <td class="px-3 py-2">
              <input
                type="text"
                :value="item.address"
                :disabled="disabled"
                :placeholder="protocolMeta.addressExample"
                :data-testid="`plc-mapping-address-${index}`"
                class="h-9 w-full rounded-md border bg-surface px-2.5 font-mono text-[13px] text-fg placeholder:font-sans placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
                :class="getRowFieldErrors(index, 'address').length ? 'border-ng' : 'border-border'"
                @input="handleTextInput(index, 'address', $event)"
              />
              <p
                v-for="(msg, errIdx) in getRowFieldErrors(index, 'address')"
                :key="errIdx"
                class="mt-1 text-xs text-ng-soft-fg"
              >
                {{ msg }}
              </p>
            </td>

            <td class="px-3 py-2">
              <select
                :value="item.dataType"
                :disabled="disabled"
                aria-label="数据类型"
                :data-testid="`plc-mapping-datatype-${index}`"
                class="cv-native-select h-9 w-full rounded-md border bg-surface px-2 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
                :class="getRowFieldErrors(index, 'dataType').length ? 'border-ng' : 'border-border'"
                @change="handleDataTypeChange(index, $event)"
              >
                <option v-for="typeName in PLC_DATA_TYPES" :key="typeName" :value="typeName">
                  {{ typeName }}
                </option>
              </select>
              <p
                v-for="(msg, errIdx) in getRowFieldErrors(index, 'dataType')"
                :key="errIdx"
                class="mt-1 text-xs text-ng-soft-fg"
              >
                {{ msg }}
              </p>
            </td>

            <td class="px-3 py-2">
              <select
                :value="String(item.canWrite)"
                :disabled="disabled"
                aria-label="读写权限"
                :data-testid="`plc-mapping-access-${index}`"
                class="cv-native-select h-9 w-full rounded-md border border-border bg-surface px-2 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
                @change="handleAccessChange(index, $event)"
              >
                <option value="false">只读 (R)</option>
                <option value="true">可写 (W)</option>
              </select>
            </td>

            <td class="px-3 py-2">
              <input
                type="text"
                :value="item.description"
                :disabled="disabled"
                placeholder="用途说明（可选）"
                :data-testid="`plc-mapping-desc-${index}`"
                class="h-9 w-full rounded-md border border-border bg-surface px-2.5 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
                @input="handleTextInput(index, 'description', $event)"
              />
            </td>

            <td class="px-3 py-2 text-right">
              <button
                type="button"
                :disabled="disabled"
                :title="disabled ? '当前账号没有编辑 PLC 配置的权限' : '删除该映射项'"
                :data-testid="`btn-plc-delete-mapping-${index}`"
                class="inline-flex size-8 items-center justify-center rounded-md border border-transparent text-fg-muted transition-colors hover:border-ng/30 hover:bg-ng-soft hover:text-ng cursor-pointer disabled:pointer-events-none disabled:opacity-35"
                @click="emit('remove', index)"
              >
                <Trash2 class="size-3.5" />
              </button>
            </td>
          </tr>
        </tbody>
      </table>
    </div>
  </section>
</template>
