<script setup lang="ts">
import { reactive, watch } from 'vue';
import { CheckCircle2, Info, Plus, X } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import type {
  CameraDiscoveryDiagnostics,
  CameraVendor,
  DiscoveredCameraInfo,
} from '@/types/camera';

const props = defineProps<{
  devices: DiscoveredCameraInfo[];
  diagnostics: CameraDiscoveryDiagnostics | null;
  vendor: CameraVendor | null;
  boundSerials: string[];
  existingCount: number;
  canEdit: boolean;
  saving: boolean;
}>();

const emit = defineEmits<{
  bind: [payload: { device: DiscoveredCameraInfo; displayName: string }];
  dismiss: [];
}>();

const nameDrafts = reactive<Record<string, string>>({});

watch(
  () => props.devices,
  (list) => {
    list.forEach((device, idx) => {
      if (!nameDrafts[device.cameraId]) {
        nameDrafts[device.cameraId] =
          device.name || device.model || `Cam_${props.existingCount + idx + 1}`;
      }
    });
  },
  { immediate: true }
);

function vendorLabel(vendor: CameraVendor | null): string {
  if (vendor === 'huaray') return '华睿';
  if (vendor === 'hikvision') return '海康';
  return '全部';
}

function isAlreadyBound(cameraId: string): boolean {
  const key = cameraId.trim().toLowerCase();
  return props.boundSerials.some((sn) => sn.trim().toLowerCase() === key);
}

function handleBind(device: DiscoveredCameraInfo): void {
  const displayName = (nameDrafts[device.cameraId] ?? '').trim() || device.name || device.cameraId;
  emit('bind', { device, displayName });
}
</script>

<template>
  <section
    class="overflow-hidden rounded-lg border border-border bg-surface cv-shadow-card"
    data-testid="camera-discovery-panel"
  >
    <div class="flex items-center justify-between gap-2 border-b border-[var(--cv-hairline)] px-5 py-3.5">
      <div class="flex items-center gap-2">
        <h3 class="text-[14px] font-semibold text-fg">发现的在线相机（{{ vendorLabel(vendor) }}）</h3>
        <span class="rounded-full border border-transparent bg-toolbar px-2.5 py-0.5 font-mono text-[11.5px] tabular-nums text-fg-muted">
          {{ devices.length }} 台
        </span>
      </div>
      <UiButton variant="ghost" size="xs" title="收起发现结果" @click="emit('dismiss')">
        <X class="size-3.5" />
        <span>收起</span>
      </UiButton>
    </div>

    <div
      v-if="diagnostics?.message"
      class="flex items-start gap-2 border-b border-[var(--cv-hairline)] px-5 py-2.5 text-xs"
      :class="devices.length > 0 ? 'bg-info-soft text-info-soft-fg' : 'bg-warn-soft text-warn-soft-fg'"
    >
      <Info class="mt-0.5 size-3.5 shrink-0" />
      <span class="leading-relaxed">{{ diagnostics.message }}</span>
    </div>

    <div v-if="devices.length === 0" class="px-5 py-7 text-center text-xs text-fg-subtle">
      未发现在线{{ vendorLabel(vendor) }}相机，请确认相机供电、网线与网卡网段后重试。
    </div>

    <div v-else class="overflow-x-auto">
      <table class="w-full min-w-[700px] border-collapse text-left text-[13px]">
        <thead>
          <tr class="border-b border-[var(--cv-hairline)] text-[11.5px] text-fg-subtle">
            <th class="py-2.5 pl-5 pr-3.5 font-medium">序列号 / 相机 ID</th>
            <th class="px-3.5 py-2.5 font-medium">制造商 / 型号</th>
            <th class="px-3.5 py-2.5 font-medium">IP / 接口</th>
            <th class="w-48 px-3.5 py-2.5 font-medium">逻辑名称</th>
            <th class="w-28 py-2.5 pl-3.5 pr-5 text-right font-medium">操作</th>
          </tr>
        </thead>
        <tbody class="divide-y divide-[var(--cv-hairline)]">
          <tr v-for="device in devices" :key="device.cameraId" class="hover:bg-toolbar/60">
            <td class="py-2.5 pl-5 pr-3.5 font-mono text-fg">{{ device.cameraId || '—' }}</td>
            <td class="px-3.5 py-2.5 text-fg-muted">
              <div class="font-medium text-fg">{{ device.manufacturer || '未知' }}</div>
              <div class="text-xs text-fg-subtle">{{ device.model || '—' }}</div>
            </td>
            <td class="px-3.5 py-2.5 font-mono text-fg-muted">
              <div>{{ device.ipAddress || '—' }}</div>
              <div class="text-xs text-fg-subtle">{{ device.connectionType || '—' }}</div>
            </td>
            <td class="px-3.5 py-2.5">
              <input
                v-model="nameDrafts[device.cameraId]"
                type="text"
                :disabled="!canEdit || isAlreadyBound(device.cameraId)"
                placeholder="输入逻辑名称"
                class="h-8 w-full rounded-[10px] border border-border bg-toolbar px-2.5 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:bg-surface focus:outline-none disabled:opacity-50"
              />
            </td>
            <td class="py-2.5 pl-3.5 pr-5 text-right">
              <span
                v-if="isAlreadyBound(device.cameraId)"
                class="inline-flex items-center gap-1 rounded-full border border-transparent bg-ok-soft px-2.5 py-0.5 text-[11.5px] font-medium text-ok-soft-fg"
              >
                <CheckCircle2 class="size-3" />
                已绑定
              </span>
              <UiButton
                v-else
                variant="secondary"
                size="xs"
                :disabled="!canEdit || saving"
                :title="canEdit ? '将该相机加入当前绑定列表并保存' : '当前账号没有修改相机绑定的权限'"
                @click="handleBind(device)"
              >
                <Plus class="size-3" />
                <span>添加绑定</span>
              </UiButton>
            </td>
          </tr>
        </tbody>
      </table>
    </div>
  </section>
</template>
