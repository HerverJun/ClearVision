<script setup lang="ts">
import { onMounted } from 'vue';
import { Cable, CheckCircle2, Loader2, PlugZap, Plus, RefreshCw, Trash2, XCircle } from 'lucide-vue-next';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import UiButton from '@/components/ui/UiButton.vue';
import {
  SERIAL_BAUD_RATES,
  SERIAL_PARITY_LABELS,
  SERIAL_PARITY_OPTIONS,
  SERIAL_STOP_BITS_LABELS,
  SERIAL_STOP_BITS_OPTIONS,
  type SerialExecutionResourceProfile,
} from '@/types/communicationProfiles';

const props = defineProps<{
  canEdit: boolean;
  canTest?: boolean;
}>();

const store = useCommunicationProfilesStore();
const serialKeyMap = new WeakMap<object, string>();
let serialKeySeq = 0;
function getSerialKey(obj: object): string {
  let k = serialKeyMap.get(obj);
  if (!k) {
    serialKeySeq += 1;
    k = `ser-${serialKeySeq}`;
    serialKeyMap.set(obj, k);
  }
  return k;
}

async function handleTestSerial(serial: SerialExecutionResourceProfile): Promise<void> {
  if (!(props.canTest ?? props.canEdit) || store.testingSerialId) return;
  try {
    const res = await store.testSerialDraft(serial);
    pushToast(res.message || (res.success ? '串口试开成功' : '串口试开失败'), res.success ? 'success' : 'error');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '串口试开失败'), 'error');
  }
}

onMounted(() => {
  if (props.canEdit || props.canTest) {
    void store.fetchSerialPorts().catch(() => {});
  }
});
</script>

<template>
  <section class="rounded-lg border border-border bg-surface p-5 cv-shadow-card" data-testid="serial-profiles-section">
    <div class="mb-4 flex flex-wrap items-start justify-between gap-3 sm:flex-nowrap">
      <div class="min-w-0 flex-1 space-y-0.5">
        <h3 class="text-[14px] font-semibold text-fg">串口设备连接</h3>
        <p class="text-xs text-fg-muted">
          配置物理串口号与波特率/帧格式参数，供串口通讯算子通过下拉框选择设备连接安全调用。
        </p>
      </div>
      <div class="flex shrink-0 items-center gap-2">
        <UiButton
          variant="ghost"
          size="sm"
          :disabled="store.loadingSerialPorts"
          data-testid="btn-refresh-serial-ports"
          @click="store.fetchSerialPorts()"
        >
          <RefreshCw class="size-3.5" :class="store.loadingSerialPorts && 'animate-spin'" />
          <span>扫描串口</span>
        </UiButton>
        <UiButton
          variant="secondary"
          size="sm"
          class="shrink-0"
          data-testid="btn-add-serial-profile"
          :disabled="!canEdit"
          @click="store.addSerialProfile()"
        >
          <Plus class="size-3.5" />
          <span>新增串口连接</span>
        </UiButton>
      </div>
    </div>

    <div
      v-if="store.draft.serialProfiles.length === 0"
      class="flex flex-col items-center justify-center rounded-xl bg-toolbar/40 px-4 py-10 text-center"
      data-testid="serial-empty-list"
    >
      <span class="mb-2.5 grid size-10 place-items-center rounded-full bg-toolbar text-fg-subtle">
        <Cable class="size-5" />
      </span>
      <p class="text-[13px] font-medium text-fg">暂无串口设备连接</p>
      <p class="mt-1 text-xs text-fg-subtle">点击右上角「新增串口连接」创建物理串口连接配置。</p>
    </div>

    <div v-else class="flex flex-col gap-3">
      <article
        v-for="(serial, sIdx) in store.draft.serialProfiles"
        :key="getSerialKey(serial)"
        class="space-y-3 rounded-xl bg-toolbar/45 p-4 text-xs"
        :data-testid="`serial-profile-card-${sIdx}`"
      >
        <div class="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <label class="flex min-w-0 flex-col gap-1">
          <span class="text-fg-muted">连接标识</span>
          <input
            v-model.trim="serial.id"
            type="text"
            class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            :disabled="!canEdit"
            @input="store.markChanged()"
          />
        </label>
        <label class="flex min-w-0 flex-col gap-1">
          <span class="text-fg-muted">显示名称</span>
          <input
            v-model.trim="serial.name"
            type="text"
            placeholder="例如：光源控制器"
            class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            :disabled="!canEdit"
            @input="store.markChanged()"
          />
        </label>
        <label class="flex min-w-0 flex-col gap-1 sm:col-span-2 lg:col-span-2">
          <span class="text-fg-muted">串口号</span>
          <div class="flex min-w-0 gap-1.5">
            <select
              v-if="store.availableSerialPorts.length > 0"
              :value="store.availableSerialPorts.some((p) => p.portName === serial.portName) ? serial.portName : ''"
              class="cv-native-select appearance-none h-9 min-w-0 flex-1 rounded-md border border-border bg-surface pl-2.5 pr-7 font-mono text-fg focus:border-action focus:outline-none"
              :disabled="!canEdit"
              :data-testid="`select-serial-port-${sIdx}`"
              @change="(e) => { const v = (e.target as HTMLSelectElement).value; if (v) { serial.portName = v; store.markChanged(); } }"
            >
              <option value="">选择在线串口...</option>
              <option v-for="port in store.availableSerialPorts" :key="port.portName" :value="port.portName">
                {{ port.displayName || port.portName }}
              </option>
            </select>
            <input
              v-model.trim="serial.portName"
              type="text"
              placeholder="COM1"
              class="h-9 w-28 shrink-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
              :class="store.availableSerialPorts.length === 0 && 'w-full flex-1'"
              :disabled="!canEdit"
              @input="store.markChanged()"
            />
          </div>
        </label>
        <label class="flex min-w-0 flex-col gap-1">
          <span class="text-fg-muted">波特率</span>
          <select
            v-model.number="serial.baudRate"
            class="cv-native-select appearance-none h-9 w-full min-w-0 rounded-md border border-border bg-surface pl-2.5 pr-8 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            :disabled="!canEdit"
            @change="store.markChanged()"
          >
            <option v-for="rate in SERIAL_BAUD_RATES" :key="rate" :value="rate">{{ rate }}</option>
          </select>
        </label>
        <label class="flex min-w-0 flex-col gap-1">
          <span class="text-fg-muted">数据位</span>
          <input
            v-model.number="serial.dataBits"
            type="number"
            min="5"
            max="8"
            class="h-9 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            :disabled="!canEdit"
            @input="store.markChanged()"
          />
        </label>
        <label class="flex min-w-0 flex-col gap-1">
          <span class="text-fg-muted">停止位</span>
          <select
            v-model="serial.stopBits"
            class="cv-native-select appearance-none h-9 w-full min-w-0 rounded-md border border-border bg-surface pl-2.5 pr-8 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            :disabled="!canEdit"
            @change="store.markChanged()"
          >
            <option v-for="sb in SERIAL_STOP_BITS_OPTIONS" :key="sb" :value="sb">{{ SERIAL_STOP_BITS_LABELS[sb] }}</option>
          </select>
        </label>
        <label class="flex min-w-0 flex-col gap-1">
          <span class="text-fg-muted">校验位</span>
          <select
            v-model="serial.parity"
            class="cv-native-select appearance-none h-9 w-full min-w-0 rounded-md border border-border bg-surface pl-2.5 pr-8 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            :disabled="!canEdit"
            @change="store.markChanged()"
          >
            <option v-for="p in SERIAL_PARITY_OPTIONS" :key="p" :value="p">{{ SERIAL_PARITY_LABELS[p] }}</option>
          </select>
        </label>
        <div class="flex min-w-0 items-end justify-between gap-2 pb-1 sm:col-span-2 lg:col-span-2">
          <label class="inline-flex items-center gap-2 text-fg whitespace-nowrap cursor-pointer select-none">
            <input
              v-model="serial.enabled"
              type="checkbox"
              class="cv-mac-switch cv-mac-switch-sm accent-action cursor-pointer"
              :disabled="!canEdit"
              @change="store.markChanged()"
            />
            <span>启用</span>
          </label>
          <div class="flex items-center gap-1">
            <UiButton
              variant="secondary"
              size="xs"
              :disabled="!(canTest ?? canEdit) || !serial.portName || store.testingSerialId !== null"
              :data-testid="`btn-test-serial-${sIdx}`"
              @click="handleTestSerial(serial)"
            >
              <Loader2 v-if="store.testingSerialId === (serial.id || serial.portName)" class="size-3 animate-spin" />
              <PlugZap v-else class="size-3" />
              <span>试开</span>
            </UiButton>
            <UiButton
              variant="ghost"
              size="xs"
              class="text-fg-muted hover:bg-ng-soft hover:text-ng"
              :disabled="!canEdit"
              :data-testid="`btn-remove-serial-${sIdx}`"
              @click="store.removeSerialProfile(sIdx)"
            >
              <Trash2 class="size-3.5" />
            </UiButton>
          </div>
        </div>
        </div>
        <div
          v-if="store.serialTestResultById[serial.id || serial.portName]"
          class="flex items-center gap-2 rounded-lg px-3 py-1.5 text-xs"
          :class="store.serialTestResultById[serial.id || serial.portName]!.success ? 'bg-ok-soft text-ok-soft-fg' : 'bg-ng-soft text-ng-soft-fg'"
          :data-testid="`serial-test-result-${sIdx}`"
        >
          <CheckCircle2 v-if="store.serialTestResultById[serial.id || serial.portName]!.success" class="size-3.5 shrink-0" />
          <XCircle v-else class="size-3.5 shrink-0" />
          <span>{{ store.serialTestResultById[serial.id || serial.portName]!.message }}</span>
        </div>
      </article>
    </div>
  </section>
</template>
