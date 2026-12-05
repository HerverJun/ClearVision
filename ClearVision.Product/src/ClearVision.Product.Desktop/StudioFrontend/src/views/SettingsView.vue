<script setup lang="ts">
import { computed, type Component } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { Camera, Cpu, HardDrive, Network, Radio, ShieldCheck } from 'lucide-vue-next';
import CameraSettingsTab from '@/components/settings/CameraSettingsTab.vue';
import PlcSettingsTab from '@/components/settings/PlcSettingsTab.vue';
import RuntimeSettingsTab from '@/components/settings/RuntimeSettingsTab.vue';
import StationCommunicationTab from '@/components/settings/StationCommunicationTab.vue';
import StorageSettingsTab from '@/components/settings/StorageSettingsTab.vue';
import TcpSettingsTab from '@/components/settings/TcpSettingsTab.vue';

type SettingsTabId = 'camera' | 'plc' | 'tcp' | 'runtime' | 'storage' | 'station';

interface SettingsNavItem {
  id: SettingsTabId;
  label: string;
  description: string;
  icon: Component;
}

const SETTINGS_TABS: readonly SettingsNavItem[] = [
  {
    id: 'camera',
    label: '相机管理',
    description: '设备发现、绑定、参数与触发预览',
    icon: Camera,
  },
  {
    id: 'plc',
    label: 'PLC 通讯',
    description: '协议连接参数、地址映射与连通性测试',
    icon: Cpu,
  },
  {
    id: 'tcp',
    label: 'TCP 通讯',
    description: '服务端 / 客户端配置与在线收发调试',
    icon: Network,
  },
  {
    id: 'runtime',
    label: '生产运行保护',
    description: '自动运行、连续 NG 停机与缺料超时保护',
    icon: ShieldCheck,
  },
  {
    id: 'storage',
    label: '文件存储',
    description: '图像保存目录、留图策略与磁盘空间检测',
    icon: HardDrive,
  },
  {
    id: 'station',
    label: '工站通讯',
    description: '监听入口、本机工站同步与共享 Token',
    icon: Radio,
  },
];

const VALID_TABS = new Set<SettingsTabId>(SETTINGS_TABS.map((item) => item.id));

const route = useRoute();
const router = useRouter();

function resolveTab(raw: unknown): SettingsTabId {
  const value = Array.isArray(raw) ? raw[0] : raw;
  if (typeof value === 'string' && VALID_TABS.has(value as SettingsTabId)) {
    return value as SettingsTabId;
  }
  return 'camera';
}

const activeTab = computed<SettingsTabId>(() => resolveTab(route.query.tab));

function selectTab(tab: SettingsTabId): void {
  if (activeTab.value === tab && route.query.tab === tab) {
    return;
  }
  void router.replace({
    name: 'settings',
    query: { ...route.query, tab },
  });
}
</script>

<template>
  <div class="flex h-full overflow-hidden bg-bg" data-testid="settings-view">
    <!-- Left Settings Navigation -->
    <aside class="flex w-56 shrink-0 flex-col border-r border-border bg-surface">
      <div class="shrink-0 border-b border-border px-4 py-3">
        <h1 class="text-sm font-semibold text-fg">系统设置</h1>
        <p class="mt-0.5 text-[11px] text-fg-muted">硬件设备与通讯参数配置</p>
      </div>

      <nav class="flex flex-1 flex-col gap-1 overflow-y-auto p-2.5" aria-label="设置目录">
        <button
          v-for="item in SETTINGS_TABS"
          :key="item.id"
          type="button"
          class="flex w-full items-start gap-2.5 rounded-md border px-3 py-2.5 text-left transition-colors duration-100 cursor-pointer"
          :class="
            activeTab === item.id
              ? 'border-action/65 bg-action-soft text-action-soft-fg'
              : 'border-transparent text-fg-muted hover:bg-surface-2 hover:text-fg'
          "
          :aria-current="activeTab === item.id ? 'page' : undefined"
          :data-testid="`settings-tab-${item.id}`"
          @click="selectTab(item.id)"
        >
          <component :is="item.icon" class="mt-0.5 size-4 shrink-0" />
          <span class="min-w-0">
            <span
              class="block text-xs"
              :class="activeTab === item.id ? 'font-semibold' : 'font-medium text-fg'"
            >
              {{ item.label }}
            </span>
            <span class="mt-0.5 block text-[11px] leading-snug text-fg-subtle">
              {{ item.description }}
            </span>
          </span>
        </button>
      </nav>

      <div
        class="shrink-0 border-t border-border px-3.5 py-2.5 text-[11px] leading-relaxed text-fg-subtle"
        data-testid="settings-legacy-hint"
      >
        其余设置项将在后续里程碑迁入，当前可由顶栏「旧入口」访问。
      </div>
    </aside>

    <!-- Right Content Pane -->
    <section class="min-w-0 flex-1 overflow-hidden bg-bg">
      <CameraSettingsTab v-if="activeTab === 'camera'" />
      <div v-else-if="activeTab === 'plc'" class="h-full overflow-y-auto p-4">
        <PlcSettingsTab />
      </div>
      <TcpSettingsTab v-else-if="activeTab === 'tcp'" />
      <div v-else-if="activeTab === 'runtime'" class="h-full overflow-y-auto p-4">
        <RuntimeSettingsTab />
      </div>
      <StorageSettingsTab v-else-if="activeTab === 'storage'" />
      <StationCommunicationTab v-else-if="activeTab === 'station'" />
    </section>
  </div>
</template>
