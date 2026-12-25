<script setup lang="ts">
import { Plus, Trash2 } from 'lucide-vue-next';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import UiButton from '@/components/ui/UiButton.vue';
import {
  SERIAL_BAUD_RATES,
  SERIAL_PARITY_OPTIONS,
  SERIAL_STOP_BITS_OPTIONS,
} from '@/types/communicationProfiles';

defineProps<{
  canEdit: boolean;
}>();

const store = useCommunicationProfilesStore();
</script>

<template>
  <section class="rounded-lg border border-border bg-surface p-4 cv-shadow-card" data-testid="serial-profiles-section">
    <div class="mb-3 flex flex-wrap items-center justify-between gap-2">
      <div>
        <h3 class="text-sm font-semibold text-fg">串口通讯 Profile</h3>
        <p class="text-xs text-fg-muted">
          配置物理串口号与波特率/帧格式参数，供串口通讯算子通过下拉框选择 ProfileId 安全调用。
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
        <span>新增串口 Profile</span>
      </UiButton>
    </div>

    <p
      v-if="store.draft.serialProfiles.length === 0"
      class="rounded border border-dashed border-border p-6 text-center text-xs text-fg-muted"
      data-testid="serial-empty-list"
    >
      暂无串口 Profile，点击右上角「新增串口 Profile」创建。
    </p>

    <div v-else class="flex flex-col gap-3">
      <article
        v-for="(serial, sIdx) in store.draft.serialProfiles"
        :key="sIdx"
        class="grid grid-cols-1 gap-3 rounded-md border border-border bg-bg p-3 text-xs sm:grid-cols-2 lg:grid-cols-4 xl:grid-cols-8"
        :data-testid="`serial-profile-card-${sIdx}`"
      >
        <label class="flex min-w-0 flex-col gap-1">
          <span class="text-fg-muted">ProfileId</span>
          <input
            v-model.trim="serial.id"
            type="text"
            class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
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
            class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            :disabled="!canEdit"
            @input="store.markChanged()"
          />
        </label>
        <label class="flex min-w-0 flex-col gap-1">
          <span class="text-fg-muted">波特率</span>
          <select
            v-model.number="serial.baudRate"
            class="cv-native-select appearance-none h-8.5 w-full min-w-0 rounded-md border border-border bg-surface pl-2.5 pr-8 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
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
            class="h-8.5 w-full min-w-0 rounded-md border border-border bg-surface px-2.5 font-mono text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            :disabled="!canEdit"
            @input="store.markChanged()"
          />
        </label>
        <label class="flex min-w-0 flex-col gap-1">
          <span class="text-fg-muted">停止位</span>
          <select
            v-model="serial.stopBits"
            class="cv-native-select appearance-none h-8.5 w-full min-w-0 rounded-md border border-border bg-surface pl-2.5 pr-8 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            :disabled="!canEdit"
            @change="store.markChanged()"
          >
            <option v-for="sb in SERIAL_STOP_BITS_OPTIONS" :key="sb" :value="sb">{{ sb }}</option>
          </select>
        </label>
        <label class="flex min-w-0 flex-col gap-1">
          <span class="text-fg-muted">校验位</span>
          <select
            v-model="serial.parity"
            class="cv-native-select appearance-none h-8.5 w-full min-w-0 rounded-md border border-border bg-surface pl-2.5 pr-8 text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            :disabled="!canEdit"
            @change="store.markChanged()"
          >
            <option v-for="p in SERIAL_PARITY_OPTIONS" :key="p" :value="p">{{ p }}</option>
          </select>
        </label>
        <div class="flex min-w-0 items-end justify-between gap-2">
          <label class="inline-flex items-center gap-1.5 text-fg whitespace-nowrap cursor-pointer select-none">
            <input
              v-model="serial.enabled"
              type="checkbox"
              class="accent-action cursor-pointer"
              :disabled="!canEdit"
              @change="store.markChanged()"
            />
            <span>启用</span>
          </label>
          <UiButton
            variant="ghost"
            size="xs"
            :disabled="!canEdit"
            :data-testid="`btn-remove-serial-${sIdx}`"
            @click="store.removeSerialProfile(sIdx)"
          >
            <Trash2 class="size-3.5 text-ng" />
          </UiButton>
        </div>
      </article>
    </div>
  </section>
</template>
