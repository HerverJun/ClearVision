<script setup lang="ts">
import { AlertTriangle, CheckCircle2, Cpu, FlaskConical, Loader2, PlugZap, Plus, Trash2, XCircle } from 'lucide-vue-next';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import UiButton from '@/components/ui/UiButton.vue';
import {
  defaultPortForPlcProtocol,
  isLoopbackHost,
  isModbusWriteFunction,
  MC_ADDRESS_MODE_OPTIONS,
  MODBUS_FUNCTION_CODES,
  PLC_BYTE_ORDERS,
  PLC_DATA_TYPES,
  PLC_PROTOCOLS,
  S7_CPU_TYPES,
  type PlcExecutionResourceBinding,
  type PlcExecutionResourceProfile,
} from '@/types/communicationProfiles';

const props = defineProps<{
  canEdit: boolean;
  canTest: boolean;
}>();

const store = useCommunicationProfilesStore();
const KNOWN_DEFAULT_PORTS = new Set([502, 102, 5002, 9600]);
const objectKeyMap = new WeakMap<object, string>();
let objectKeySeq = 0;
function getStableKey(obj: object): string {
  let k = objectKeyMap.get(obj);
  if (!k) {
    objectKeySeq += 1;
    k = `k-${objectKeySeq}`;
    objectKeyMap.set(obj, k);
  }
  return k;
}

function handleProtocolChange(profile: PlcExecutionResourceProfile): void {
  if (KNOWN_DEFAULT_PORTS.has(profile.port)) {
    profile.port = defaultPortForPlcProtocol(profile.protocol);
  }
  if (profile.protocol === 'MODBUS_TCP') {
    for (const binding of profile.bindings) {
      if (binding.allowedFunctionCodes.length === 0) {
        binding.allowedFunctionCodes.push('ReadHolding');
      }
    }
  }
  store.markChanged();
}

function toggleModbusFunction(binding: PlcExecutionResourceBinding, code: string): void {
  if (!props.canEdit) return;
  const idx = binding.allowedFunctionCodes.indexOf(code);
  if (idx >= 0) {
    binding.allowedFunctionCodes.splice(idx, 1);
  } else {
    binding.allowedFunctionCodes.push(code);
    if (isModbusWriteFunction(code)) {
      binding.canWrite = true;
    } else {
      binding.canRead = true;
    }
  }
  store.markChanged();
}

function handleHostInput(profile: PlcExecutionResourceProfile): void {
  if (profile.allowSandboxLiveTest && !isLoopbackHost(profile.host)) {
    profile.allowSandboxLiveTest = false;
  }
  store.markChanged();
}

function handleAddVirtualPresets(): void {
  const added = store.addVirtualPlcPresets();
  if (added > 0) {
    pushToast(`已添加 ${added} 个虚拟 PLC 预设到草稿，请点击顶部「保存配置」生效`, 'info');
  } else {
    pushToast('虚拟 PLC 预设（lab-modbus / lab-mc / lab-fins）已存在', 'info');
  }
}

async function handleTestConnection(profile: PlcExecutionResourceProfile): Promise<void> {
  if (!props.canTest || store.testingPlcId) return;
  try {
    const res = await store.testPlcConnection(profile.id, profile);
    const tone = !res.success ? 'error' : res.verifiedProtocol === false ? 'warning' : 'success';
    pushToast(res.message || (res.success ? 'PLC 连接测试成功' : 'PLC 连接测试失败'), tone);
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, 'PLC 连接测试失败'), 'error');
  }
}
</script>

<template>
  <section class="rounded-lg border border-border bg-surface p-5 cv-shadow-card" data-testid="plc-profiles-section">
    <div class="mb-4 flex flex-wrap items-start justify-between gap-3 sm:flex-nowrap">
      <div class="min-w-0 flex-1 space-y-0.5">
        <h3 class="text-[14px] font-semibold text-fg">PLC / Modbus TCP 设备连接</h3>
        <p class="text-xs text-fg-muted">
          统一维护 S7 / MC / FINS / Modbus TCP 连接参数、心跳与地址白名单，供算子下拉引用。
        </p>
      </div>
      <div class="flex shrink-0 flex-wrap items-center gap-2">
        <UiButton
          variant="ghost"
          size="sm"
          data-testid="btn-add-virtual-plc-presets"
          :disabled="!canEdit"
          title="追加本地回环虚拟 PLC 联调预设（lab-modbus / lab-mc / lab-fins）到草稿"
          @click="handleAddVirtualPresets"
        >
          <FlaskConical class="size-3.5" />
          <span>添加虚拟 PLC 预设</span>
        </UiButton>
        <UiButton
          variant="secondary"
          size="sm"
          data-testid="btn-add-plc-profile"
          :disabled="!canEdit"
          @click="store.addPlcProfile()"
        >
          <Plus class="size-3.5" />
          <span>新增 PLC 连接</span>
        </UiButton>
      </div>
    </div>

    <div
      v-if="store.draft.plcProfiles.length === 0"
      class="flex flex-col items-center justify-center rounded-xl bg-toolbar/40 px-4 py-10 text-center"
      data-testid="plc-empty-list"
    >
      <span class="mb-2.5 grid size-10 place-items-center rounded-full bg-toolbar text-fg-subtle">
        <Cpu class="size-5" />
      </span>
      <p class="text-[13px] font-medium text-fg">暂无 PLC / Modbus 设备连接</p>
      <p class="mt-1 text-xs text-fg-subtle">点击右上角「新增 PLC 连接」或加载虚拟联调预设开始配置。</p>
    </div>

    <div v-else class="flex flex-col gap-4">
      <article
        v-for="(profile, pIdx) in store.draft.plcProfiles"
        :key="getStableKey(profile)"
        class="rounded-xl bg-toolbar/45 p-4"
        :data-testid="`plc-profile-card-${pIdx}`"
      >
        <!-- Profile Header & Actions -->
        <div class="mb-3.5 flex flex-wrap items-center justify-between gap-2 border-b border-[var(--cv-hairline)] pb-3">
          <div class="flex flex-wrap items-center gap-2">
            <span class="rounded-full border border-transparent bg-info-soft px-2.5 py-0.5 font-mono text-[11.5px] font-medium text-info-soft-fg">
              {{ profile.protocol }}
            </span>
            <span class="text-[13px] font-semibold text-fg">{{ profile.name || profile.id || '未命名 PLC' }}</span>
            <span v-if="!profile.enabled" class="rounded-full border border-transparent bg-surface-2 px-2.5 py-0.5 text-[11.5px] text-fg-subtle">
              已禁用
            </span>
          </div>

          <div class="flex flex-wrap items-center gap-2.5">
            <label class="inline-flex items-center gap-2 text-xs text-fg cursor-pointer select-none">
              <input
                v-model="profile.enabled"
                type="checkbox"
                class="cv-mac-switch cv-mac-switch-sm accent-action cursor-pointer"
                :disabled="!canEdit"
                @change="store.markChanged()"
              />
              <span>启用</span>
            </label>
            <UiButton
              variant="secondary"
              size="xs"
              :data-testid="`btn-test-plc-${profile.id || pIdx}`"
              :disabled="!canTest || !profile.enabled || store.testingPlcId !== null"
              :title="
                !canTest
                  ? '需要硬件操作权限'
                  : !profile.enabled
                    ? '请先启用该设备连接'
                    : store.isPlcProfileSavedUnchanged(profile)
                      ? '对已保存的 PLC 端点发起连通性探测'
                      : '直接以当前草稿参数发起无状态连通性测试（无需先保存）'
              "
              @click="handleTestConnection(profile)"
            >
              <Loader2 v-if="store.testingPlcId === profile.id" class="size-3 animate-spin" />
              <PlugZap v-else class="size-3" />
              <span>{{ store.testingPlcId === profile.id ? '测试中...' : '测试连接' }}</span>
            </UiButton>
            <UiButton
              variant="ghost"
              size="xs"
              class="text-fg-muted hover:bg-ng-soft hover:text-ng"
              :disabled="!canEdit"
              :data-testid="`btn-remove-plc-${pIdx}`"
              @click="store.removePlcProfile(pIdx)"
            >
              <Trash2 class="size-3.5" />
            </UiButton>
          </div>
        </div>

        <!-- Inline Test Result -->
        <div
          v-if="profile.id && store.plcTestResultById[profile.id]"
          class="mb-3 flex flex-wrap items-center gap-2 rounded-xl border border-transparent px-3.5 py-2 text-xs"
          :class="
            !store.plcTestResultById[profile.id]!.success
              ? 'bg-ng-soft text-ng-soft-fg'
              : store.plcTestResultById[profile.id]!.verifiedProtocol === false
                ? 'bg-warn-soft text-warn-soft-fg'
                : 'bg-ok-soft text-ok-soft-fg'
          "
          :data-testid="`plc-test-result-${profile.id}`"
        >
          <XCircle v-if="!store.plcTestResultById[profile.id]!.success" class="size-3.5 shrink-0" />
          <AlertTriangle v-else-if="store.plcTestResultById[profile.id]!.verifiedProtocol === false" class="size-3.5 shrink-0" />
          <CheckCircle2 v-else class="size-3.5 shrink-0" />
          <span>{{ store.plcTestResultById[profile.id]!.message }}</span>
          <span v-if="store.plcTestResultById[profile.id]!.verifiedProtocol === false" class="text-[11px] opacity-90">
            （{{ store.plcTestResultById[profile.id]!.warning || '仅验证了网络端口连通，未校验协议握手' }}）
          </span>
          <span class="ml-auto font-mono tabular-nums opacity-80">
            {{ store.plcTestResultById[profile.id]!.durationMs }} ms
          </span>
        </div>

        <!-- Connection & Protocol Fields -->
        <div class="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <label class="flex min-w-0 flex-col gap-1 text-xs">
            <span class="text-fg-muted">连接标识</span>
            <input
              v-model.trim="profile.id"
              type="text"
              class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @input="store.markChanged()"
            />
          </label>
          <label class="flex min-w-0 flex-col gap-1 text-xs">
            <span class="text-fg-muted">显示名称</span>
            <input
              v-model.trim="profile.name"
              type="text"
              placeholder="例如：主线西门子 PLC"
              class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @input="store.markChanged()"
            />
          </label>
          <label class="flex min-w-0 flex-col gap-1 text-xs">
            <span class="text-fg-muted">协议</span>
            <select
              v-model="profile.protocol"
              class="cv-native-select appearance-none h-9 w-full min-w-0 rounded-md border border-border bg-surface pl-2.5 pr-8 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              :data-testid="`select-plc-protocol-${pIdx}`"
              @change="handleProtocolChange(profile)"
            >
              <option v-for="proto in PLC_PROTOCOLS" :key="proto" :value="proto">{{ proto }}</option>
            </select>
          </label>
          <label class="flex min-w-0 flex-col gap-1 text-xs">
            <span class="text-fg-muted">字节序 (ByteOrder)</span>
            <select
              v-model="profile.byteOrder"
              class="cv-native-select appearance-none h-9 w-full min-w-0 rounded-md border border-border bg-surface pl-2.5 pr-8 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              :data-testid="`select-plc-byteorder-${pIdx}`"
              @change="store.markChanged()"
            >
              <option v-for="order in PLC_BYTE_ORDERS" :key="order" :value="order">{{ order }}</option>
            </select>
          </label>
          <label class="flex min-w-0 flex-col gap-1 text-xs">
            <span class="text-fg-muted">主机 IP / 域名</span>
            <input
              v-model.trim="profile.host"
              type="text"
              placeholder="192.168.1.10"
              class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              :data-testid="`input-plc-host-${pIdx}`"
              @input="handleHostInput(profile)"
            />
          </label>
          <label class="flex min-w-0 flex-col gap-1 text-xs">
            <span class="text-fg-muted">端口</span>
            <input
              v-model.number="profile.port"
              type="number"
              min="1"
              max="65535"
              class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @input="store.markChanged()"
            />
          </label>

          <!-- Modbus TCP Specific -->
          <label v-if="profile.protocol === 'MODBUS_TCP'" class="flex min-w-0 flex-col gap-1 text-xs">
            <span class="text-fg-muted">UnitId (0-255)</span>
            <input
              v-model.number="profile.unitId"
              type="number"
              min="0"
              max="255"
              class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @input="store.markChanged()"
            />
          </label>

          <!-- Mitsubishi MC Address Mode -->
          <label v-if="profile.protocol === 'MC'" class="flex min-w-0 flex-col gap-1 text-xs">
            <span class="text-fg-muted">三菱 X/Y 地址模式</span>
            <select
              :value="profile.mcAddressMode || 'Default'"
              class="cv-native-select appearance-none h-9 w-full min-w-0 rounded-md border border-border bg-surface pl-2.5 pr-8 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              :data-testid="`select-plc-mc-mode-${pIdx}`"
              @change="(e) => { profile.mcAddressMode = (e.target as HTMLSelectElement).value as 'Default' | 'IqF_Octal'; store.markChanged(); }"
            >
              <option v-for="opt in MC_ADDRESS_MODE_OPTIONS" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
            </select>
          </label>

          <!-- S7 Specific -->
          <template v-if="profile.protocol === 'S7'">
            <label class="flex min-w-0 flex-col gap-1 text-xs">
              <span class="text-fg-muted">S7 CPU 型号</span>
              <select
                v-model="profile.cpuType"
                class="cv-native-select appearance-none h-9 w-full min-w-0 rounded-md border border-border bg-surface pl-2.5 pr-8 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                :disabled="!canEdit"
                @change="store.markChanged()"
              >
                <option v-for="cpu in S7_CPU_TYPES" :key="cpu" :value="cpu">{{ cpu }}</option>
              </select>
            </label>
            <div class="grid min-w-0 grid-cols-2 gap-2">
              <label class="flex min-w-0 flex-col gap-1 text-xs">
                <span class="text-fg-muted">Rack (0-15)</span>
                <input
                  v-model.number="profile.rack"
                  type="number"
                  min="0"
                  max="15"
                  class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                  :disabled="!canEdit"
                  @input="store.markChanged()"
                />
              </label>
              <label class="flex min-w-0 flex-col gap-1 text-xs">
                <span class="text-fg-muted">Slot (0-31)</span>
                <input
                  v-model.number="profile.slot"
                  type="number"
                  min="0"
                  max="31"
                  class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                  :disabled="!canEdit"
                  @input="store.markChanged()"
                />
              </label>
            </div>
          </template>

          <!-- Heartbeat Optional Fields -->
          <label class="flex min-w-0 flex-col gap-1 text-xs">
            <span class="text-fg-muted">心跳地址（可选）</span>
            <input
              v-model.trim="profile.heartbeatAddress"
              type="text"
              placeholder="如 DB1.DBW0 / D100"
              class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @input="store.markChanged()"
            />
          </label>
          <label class="flex min-w-0 flex-col gap-1 text-xs">
            <span class="text-fg-muted">心跳间隔 ms（0=关闭，1000~600000）</span>
            <input
              v-model.number="profile.heartbeatIntervalMs"
              type="number"
              min="0"
              max="600000"
              class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              @input="store.markChanged()"
            />
          </label>
          <label class="flex min-w-0 flex-col gap-1 text-xs sm:col-span-2">
            <span class="text-fg-muted">用途备注</span>
            <input
              v-model="profile.description"
              type="text"
              placeholder="如：工位1上下料主控 PLC"
              class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :disabled="!canEdit"
              :data-testid="`input-plc-description-${pIdx}`"
              @input="store.markChanged()"
            />
          </label>
          <div class="flex items-end pb-1.5 sm:col-span-2">
            <label
              class="inline-flex items-center gap-2 text-xs select-none"
              :class="!canEdit || !isLoopbackHost(profile.host) ? 'cursor-not-allowed text-fg-subtle' : 'cursor-pointer text-fg'"
              :title="
                isLoopbackHost(profile.host)
                  ? '允许 AI 沙盒对该本地回环 PLC 发起联调读写'
                  : '仅支持本机回环地址（127.0.0.1 / localhost / ::1）启用沙盒虚拟联调'
              "
            >
              <input
                v-model="profile.allowSandboxLiveTest"
                type="checkbox"
                class="accent-action"
                :disabled="!canEdit || !isLoopbackHost(profile.host)"
                :data-testid="`checkbox-plc-sandbox-${pIdx}`"
                @change="store.markChanged()"
              />
              <span>允许 AI 沙盒虚拟联调（仅本机回环）</span>
            </label>
          </div>
        </div>

        <!-- Authorized Address Bindings -->
        <div class="mt-4 border-t border-[var(--cv-hairline)] pt-3.5">
          <div class="mb-2.5 flex flex-wrap items-center justify-between gap-2">
            <div class="flex flex-wrap items-center gap-2">
              <span class="text-xs font-medium text-fg-muted">授权地址白名单 ({{ profile.bindings.length }})</span>
              <span v-if="profile.protocol === 'MODBUS_TCP'" class="text-[11px] text-fg-subtle">
                提示：Modbus 地址采用从 0 开始偏移（如常规手册 40001 对应输入 0）
              </span>
            </div>
            <UiButton
              variant="ghost"
              size="xs"
              :disabled="!canEdit"
              :data-testid="`btn-add-plc-binding-${pIdx}`"
              @click="store.addPlcBinding(pIdx)"
            >
              <Plus class="size-3.5" />
              <span>新增地址</span>
            </UiButton>
          </div>

          <div class="flex flex-col gap-2">
            <div
              v-for="(binding, bIdx) in profile.bindings"
              :key="getStableKey(binding)"
              class="flex flex-col gap-2 rounded-xl bg-surface/85 p-3 text-xs"
            >
              <div class="flex flex-wrap items-center gap-2">
                <input
                  v-model.trim="binding.address"
                  type="text"
                  :placeholder="profile.protocol === 'MODBUS_TCP' ? '寄存器号(0-65535)' : '地址（如 DB1.DBW0 / D100）'"
                  class="h-8.5 w-32 shrink-0 rounded-md border border-border bg-bg px-2.5 font-mono text-fg"
                  :disabled="!canEdit"
                  :data-testid="`input-plc-binding-address-${pIdx}-${bIdx}`"
                  @input="store.markChanged()"
                />
                <input
                  v-model="binding.name"
                  type="text"
                  placeholder="如：检测总结果"
                  aria-label="点位名称"
                  class="h-8.5 w-32 shrink-0 rounded-md border border-border bg-bg px-2.5 text-fg"
                  :disabled="!canEdit"
                  :data-testid="`input-plc-binding-name-${pIdx}-${bIdx}`"
                  @input="store.markChanged()"
                />
                <input
                  v-model="binding.description"
                  type="text"
                  placeholder="如：1=OK, 2=NG"
                  aria-label="说明或值约定"
                  class="h-8.5 min-w-[160px] flex-1 rounded-md border border-border bg-bg px-2.5 text-fg"
                  :disabled="!canEdit"
                  :data-testid="`input-plc-binding-desc-${pIdx}-${bIdx}`"
                  @input="store.markChanged()"
                />
                <UiButton
                  variant="ghost"
                  size="xs"
                  class="ml-auto shrink-0 text-fg-muted hover:bg-ng-soft hover:text-ng"
                  :disabled="!canEdit"
                  @click="store.removePlcBinding(pIdx, bIdx)"
                >
                  <Trash2 class="size-3.5" />
                </UiButton>
              </div>
              <div class="flex flex-wrap items-center gap-2">
                <select
                  v-model="binding.dataType"
                  aria-label="数据类型"
                  class="cv-native-select appearance-none h-8.5 w-28 rounded-md border border-border bg-bg pl-2.5 pr-7 text-fg"
                  :disabled="!canEdit"
                  :data-testid="`select-plc-datatype-${pIdx}-${bIdx}`"
                  @change="store.markChanged()"
                >
                  <option v-for="dt in PLC_DATA_TYPES" :key="dt" :value="dt">{{ dt }}</option>
                </select>
                <input
                  v-model.number="binding.maxElementCount"
                  type="number"
                  min="1"
                  :max="profile.protocol === 'MODBUS_TCP' ? 2000 : 999"
                  title="最大读写元素数"
                  class="h-8.5 w-20 rounded-md border border-border bg-bg px-2.5 font-mono text-fg"
                  :disabled="!canEdit"
                  @input="store.markChanged()"
                />
                <label class="inline-flex items-center gap-1 cursor-pointer select-none">
                  <input
                    v-model="binding.canRead"
                    type="checkbox"
                    class="accent-action cursor-pointer"
                    :disabled="!canEdit"
                    @change="store.markChanged()"
                  />
                  <span>可读</span>
                </label>
                <label class="inline-flex items-center gap-1 cursor-pointer select-none">
                  <input
                    v-model="binding.canWrite"
                    type="checkbox"
                    class="accent-action cursor-pointer"
                    :disabled="!canEdit"
                    @change="store.markChanged()"
                  />
                  <span>可写</span>
                </label>

                <div
                  v-if="profile.protocol === 'MODBUS_TCP'"
                  class="flex flex-wrap items-center gap-2 border-l border-[var(--cv-hairline)] pl-2"
                  :data-testid="`modbus-fc-group-${pIdx}-${bIdx}`"
                >
                  <label
                    v-for="fc in MODBUS_FUNCTION_CODES"
                    :key="fc"
                    class="inline-flex items-center gap-1 text-[11px] text-fg-muted cursor-pointer select-none"
                  >
                    <input
                      type="checkbox"
                      class="accent-action cursor-pointer"
                      :checked="binding.allowedFunctionCodes.includes(fc)"
                      :disabled="!canEdit"
                      @change="toggleModbusFunction(binding, fc)"
                    />
                    <span>{{ fc }}</span>
                  </label>
                </div>
              </div>
            </div>
          </div>
        </div>
      </article>
    </div>
  </section>
</template>
