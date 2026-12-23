<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { AlertTriangle, Plus, RefreshCw, RotateCcw, Save, Trash2 } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useExecutionResourcesStore } from '@/stores/executionResources';
import {
  describeApiError,
  isPersistenceConflictError,
  isStaleSessionError,
} from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import {
  defaultPortForPlcProtocol,
  EXECUTION_PLC_PROTOCOLS,
  MODBUS_FUNCTION_CODES,
  S7_CPU_TYPES,
  SERIAL_BAUD_RATES,
  SERIAL_PARITY_OPTIONS,
  SERIAL_STOP_BITS_OPTIONS,
  type PlcExecutionResourceBinding,
  type PlcExecutionResourceProfile,
} from '@/types/executionResources';

const auth = useAuthStore();
const store = useExecutionResourcesStore();

const errorBanner = ref('');
const canEdit = computed(() => auth.hasCapability(Capabilities.SETTINGS_UPDATE));
const KNOWN_DEFAULT_PORTS = new Set([502, 102, 5002, 9600]);

function handleProtocolChange(profile: PlcExecutionResourceProfile): void {
  if (KNOWN_DEFAULT_PORTS.has(profile.port)) {
    profile.port = defaultPortForPlcProtocol(profile.protocol);
  }
  store.markChanged();
}

function toggleModbusFunction(binding: PlcExecutionResourceBinding, code: string): void {
  if (!canEdit.value) return;
  const idx = binding.allowedFunctionCodes.indexOf(code);
  if (idx >= 0) {
    binding.allowedFunctionCodes.splice(idx, 1);
  } else {
    binding.allowedFunctionCodes.push(code);
  }
  store.markChanged();
}

async function handleLoad(): Promise<void> {
  errorBanner.value = '';
  try {
    await store.load();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    errorBanner.value = describeApiError(err, '加载执行资源 Profile 失败');
    pushToast(errorBanner.value, 'error');
  }
}

async function handleSave(): Promise<void> {
  if (store.saving || store.loading) return;
  errorBanner.value = '';
  try {
    const result = await store.save();
    pushToast(result.message, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    if (isPersistenceConflictError(err)) {
      errorBanner.value = '配置已被其他会话更新（409 冲突），请先刷新后再合并保存。';
      pushToast(errorBanner.value, 'warning');
      return;
    }
    errorBanner.value = describeApiError(err, '保存执行资源 Profile 失败');
    pushToast(errorBanner.value, 'error');
  }
}

onMounted(() => {
  if (!store.loaded || !store.dirty) {
    void handleLoad();
  }
});
</script>

<template>
  <div class="flex flex-col gap-4" data-testid="execution-resources-tab">
    <header class="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-border bg-surface p-4 cv-shadow-card">
      <div>
        <h2 class="text-base font-semibold text-fg">设备资源 Profile</h2>
        <p class="mt-0.5 text-xs text-fg-muted">
          维护 Modbus TCP / 通用 PLC 地址白名单与串口执行 Profile（供算子按 ProfileId 引用）。
        </p>
      </div>
      <div class="flex items-center gap-2">
        <UiButton variant="ghost" size="sm" :disabled="store.loading" @click="handleLoad">
          <RefreshCw class="size-3.5" />
          刷新
        </UiButton>
        <UiButton
          variant="ghost"
          size="sm"
          :disabled="!store.dirty || store.saving"
          @click="store.discardChanges()"
        >
          <RotateCcw class="size-3.5" />
          撤销更改
        </UiButton>
        <UiButton
          variant="primary"
          size="sm"
          data-testid="btn-save-execution-resources"
          :disabled="!canEdit || !store.dirty || store.saving || store.loading"
          @click="handleSave"
        >
          <Save class="size-3.5" />
          {{ store.saving ? '保存中...' : '保存配置' }}
        </UiButton>
      </div>
    </header>

    <div
      v-if="errorBanner"
      class="flex items-center gap-2 rounded-md border border-ng/40 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
      data-testid="execution-resources-error"
    >
      <AlertTriangle class="size-4 shrink-0" />
      <span>{{ errorBanner }}</span>
    </div>

    <!-- PLC / Modbus TCP Profiles -->
    <section class="rounded-lg border border-border bg-surface p-4">
      <div class="mb-3 flex items-center justify-between">
        <div>
          <h3 class="text-sm font-semibold text-fg">PLC / Modbus TCP Profile</h3>
          <p class="text-xs text-fg-muted">
            内置 S7 / MC / FINS 设置已同时支持按短名（S7/MC/FINS）引用；Modbus TCP 需在此配置并勾选允许功能码。
          </p>
        </div>
        <UiButton
          variant="secondary"
          size="sm"
          data-testid="btn-add-plc-profile"
          :disabled="!canEdit"
          @click="store.addPlcProfile()"
        >
          <Plus class="size-3.5" />
          新增 PLC Profile
        </UiButton>
      </div>

      <p
        v-if="store.draft.plcProfiles.length === 0"
        class="rounded border border-dashed border-border p-4 text-center text-xs text-fg-muted"
      >
        暂无自定义 PLC / Modbus TCP Profile。
      </p>

      <div v-else class="flex flex-col gap-4">
        <article
          v-for="(profile, pIdx) in store.draft.plcProfiles"
          :key="pIdx"
          class="rounded-md border border-border bg-bg p-3"
          :data-testid="`plc-profile-card-${pIdx}`"
        >
          <div class="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-6">
            <label class="flex min-w-0 flex-col gap-1 text-xs">
              <span class="text-fg-muted">ProfileId</span>
              <input
                v-model.trim="profile.id"
                type="text"
                class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                :disabled="!canEdit"
                @input="store.markChanged()"
              />
            </label>
            <label class="flex min-w-0 flex-col gap-1 text-xs">
              <span class="text-fg-muted">协议</span>
              <select
                v-model="profile.protocol"
                class="cv-native-select h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                :disabled="!canEdit"
                @change="handleProtocolChange(profile)"
              >
                <option v-for="proto in EXECUTION_PLC_PROTOCOLS" :key="proto" :value="proto">
                  {{ proto }}
                </option>
              </select>
            </label>
            <label class="flex min-w-0 flex-col gap-1 text-xs">
              <span class="text-fg-muted">主机 IP</span>
              <input
                v-model.trim="profile.host"
                type="text"
                class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                :disabled="!canEdit"
                @input="store.markChanged()"
              />
            </label>
            <label class="flex min-w-0 flex-col gap-1 text-xs">
              <span class="text-fg-muted">端口</span>
              <input
                v-model.number="profile.port"
                type="number"
                min="1"
                max="65535"
                class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                :disabled="!canEdit"
                @input="store.markChanged()"
              />
            </label>
            <label v-if="profile.protocol === 'MODBUS_TCP'" class="flex min-w-0 flex-col gap-1 text-xs">
              <span class="text-fg-muted">UnitId (从站号)</span>
              <input
                v-model.number="profile.unitId"
                type="number"
                min="1"
                max="255"
                class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                :disabled="!canEdit"
                @input="store.markChanged()"
              />
            </label>
            <template v-if="profile.protocol === 'S7'">
              <label class="flex min-w-0 flex-col gap-1 text-xs">
                <span class="text-fg-muted">CPU 型号</span>
                <select
                  v-model="profile.cpuType"
                  class="cv-native-select h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                  :disabled="!canEdit"
                  @change="store.markChanged()"
                >
                  <option v-for="cpu in S7_CPU_TYPES" :key="cpu" :value="cpu">{{ cpu }}</option>
                </select>
              </label>
              <div class="grid min-w-0 grid-cols-2 gap-2">
                <label class="flex min-w-0 flex-col gap-1 text-xs">
                  <span class="text-fg-muted">Rack</span>
                  <input
                    v-model.number="profile.rack"
                    type="number"
                    min="0"
                    max="15"
                    class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                    :disabled="!canEdit"
                    @input="store.markChanged()"
                  />
                </label>
                <label class="flex min-w-0 flex-col gap-1 text-xs">
                  <span class="text-fg-muted">Slot</span>
                  <input
                    v-model.number="profile.slot"
                    type="number"
                    min="0"
                    max="15"
                    class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                    :disabled="!canEdit"
                    @input="store.markChanged()"
                  />
                </label>
              </div>
            </template>
            <div class="flex min-w-0 items-end justify-between gap-2">
              <label class="flex items-center gap-1.5 text-xs text-fg whitespace-nowrap cursor-pointer">
                <input
                  v-model="profile.enabled"
                  type="checkbox"
                  class="accent-action cursor-pointer"
                  :disabled="!canEdit"
                  @change="store.markChanged()"
                />
                启用
              </label>
              <UiButton
                variant="ghost"
                size="sm"
                :disabled="!canEdit"
                @click="store.removePlcProfile(pIdx)"
              >
                <Trash2 class="size-3.5 text-ng" />
              </UiButton>
            </div>
          </div>

          <div class="mt-3 border-t border-border pt-2.5">
            <div class="mb-2 flex items-center justify-between">
              <span class="text-xs font-medium text-fg-muted">授权地址白名单</span>
              <UiButton
                variant="ghost"
                size="sm"
                :disabled="!canEdit"
                @click="store.addPlcBinding(pIdx)"
              >
                <Plus class="size-3.5" />
                新增地址
              </UiButton>
            </div>

            <div class="flex flex-col gap-2">
              <div
                v-for="(binding, bIdx) in profile.bindings"
                :key="bIdx"
                class="flex flex-wrap items-center gap-2 rounded border border-border bg-surface px-2.5 py-2 text-xs"
              >
                <input
                  v-model.trim="binding.address"
                  type="text"
                  placeholder="地址（如 0 或 D100）"
                  class="w-32 rounded border border-border bg-bg px-2 py-1 text-fg"
                  :disabled="!canEdit"
                  @input="store.markChanged()"
                />
                <input
                  v-model.trim="binding.dataType"
                  type="text"
                  placeholder="Word / Float"
                  class="w-24 rounded border border-border bg-bg px-2 py-1 text-fg"
                  :disabled="!canEdit"
                  @input="store.markChanged()"
                />
                <input
                  v-model.number="binding.maxElementCount"
                  type="number"
                  min="1"
                  max="999"
                  title="最大元素数"
                  class="w-20 rounded border border-border bg-bg px-2 py-1 text-fg"
                  :disabled="!canEdit"
                  @input="store.markChanged()"
                />
                <label class="flex items-center gap-1 cursor-pointer">
                  <input
                    v-model="binding.canRead"
                    type="checkbox"
                    class="accent-action cursor-pointer"
                    :disabled="!canEdit"
                    @change="store.markChanged()"
                  />
                  可读
                </label>
                <label class="flex items-center gap-1 cursor-pointer">
                  <input
                    v-model="binding.canWrite"
                    type="checkbox"
                    class="accent-action cursor-pointer"
                    :disabled="!canEdit"
                    @change="store.markChanged()"
                  />
                  可写
                </label>
                <div
                  v-if="profile.protocol === 'MODBUS_TCP'"
                  class="flex flex-wrap items-center gap-2 pl-2"
                >
                  <label
                    v-for="fc in MODBUS_FUNCTION_CODES"
                    :key="fc"
                    class="flex items-center gap-1 text-[11px] text-fg-muted cursor-pointer"
                  >
                    <input
                      type="checkbox"
                      class="accent-action cursor-pointer"
                      :checked="binding.allowedFunctionCodes.includes(fc)"
                      :disabled="!canEdit"
                      @change="toggleModbusFunction(binding, fc)"
                    />
                    {{ fc }}
                  </label>
                </div>
                <UiButton
                  variant="ghost"
                  size="sm"
                  class="ml-auto"
                  :disabled="!canEdit"
                  @click="store.removePlcBinding(pIdx, bIdx)"
                >
                  <Trash2 class="size-3.5 text-ng" />
                </UiButton>
              </div>
            </div>
          </div>
        </article>
      </div>
    </section>

    <!-- Serial Profiles -->
    <section class="rounded-lg border border-border bg-surface p-4">
      <div class="mb-3 flex items-center justify-between">
        <div>
          <h3 class="text-sm font-semibold text-fg">串口通信 Profile</h3>
          <p class="text-xs text-fg-muted">
            配置串口号与波特率参数，供串口通信算子通过 ProfileId 安全调用。
          </p>
        </div>
        <UiButton
          variant="secondary"
          size="sm"
          data-testid="btn-add-serial-profile"
          :disabled="!canEdit"
          @click="store.addSerialProfile()"
        >
          <Plus class="size-3.5" />
          新增串口 Profile
        </UiButton>
      </div>

      <p
        v-if="store.draft.serialProfiles.length === 0"
        class="rounded border border-dashed border-border p-4 text-center text-xs text-fg-muted"
      >
        暂无串口执行 Profile。
      </p>

      <div v-else class="flex flex-col gap-3">
        <article
          v-for="(serial, sIdx) in store.draft.serialProfiles"
          :key="sIdx"
          class="grid grid-cols-1 gap-3 rounded-md border border-border bg-bg p-3 text-xs sm:grid-cols-2 lg:grid-cols-4 xl:grid-cols-7"
          :data-testid="`serial-profile-card-${sIdx}`"
        >
          <label class="flex min-w-0 flex-col gap-1">
            <span class="text-fg-muted">ProfileId</span>
            <input
              v-model.trim="serial.id"
              type="text"
              class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @input="store.markChanged()"
            />
          </label>
          <label class="flex min-w-0 flex-col gap-1">
            <span class="text-fg-muted">串口号</span>
            <input
              v-model.trim="serial.portName"
              type="text"
              placeholder="COM1"
              class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @input="store.markChanged()"
            />
          </label>
          <label class="flex min-w-0 flex-col gap-1">
            <span class="text-fg-muted">波特率</span>
            <select
              v-model.number="serial.baudRate"
              class="cv-native-select h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @change="store.markChanged()"
            >
              <option v-for="rate in SERIAL_BAUD_RATES" :key="rate" :value="rate">
                {{ rate }}
              </option>
            </select>
          </label>
          <label class="flex min-w-0 flex-col gap-1">
            <span class="text-fg-muted">数据位</span>
            <input
              v-model.number="serial.dataBits"
              type="number"
              min="5"
              max="8"
              class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @input="store.markChanged()"
            />
          </label>
          <label class="flex min-w-0 flex-col gap-1">
            <span class="text-fg-muted">停止位</span>
            <select
              v-model="serial.stopBits"
              class="cv-native-select h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @change="store.markChanged()"
            >
              <option v-for="sb in SERIAL_STOP_BITS_OPTIONS" :key="sb" :value="sb">
                {{ sb }}
              </option>
            </select>
          </label>
          <label class="flex min-w-0 flex-col gap-1">
            <span class="text-fg-muted">校验位</span>
            <select
              v-model="serial.parity"
              class="cv-native-select h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @change="store.markChanged()"
            >
              <option v-for="p in SERIAL_PARITY_OPTIONS" :key="p" :value="p">
                {{ p }}
              </option>
            </select>
          </label>
          <div class="flex min-w-0 items-end justify-between gap-2">
            <label class="flex items-center gap-1.5 text-fg whitespace-nowrap cursor-pointer">
              <input
                v-model="serial.enabled"
                type="checkbox"
                class="accent-action cursor-pointer"
                :disabled="!canEdit"
                @change="store.markChanged()"
              />
              启用
            </label>
            <UiButton
              variant="ghost"
              size="sm"
              :disabled="!canEdit"
              @click="store.removeSerialProfile(sIdx)"
            >
              <Trash2 class="size-3.5 text-ng" />
            </UiButton>
          </div>
        </article>
      </div>
    </section>
  </div>
</template>
