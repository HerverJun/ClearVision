<script setup lang="ts">
import { computed, type Component } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import {
  Bot,
  Camera,
  Cpu,
  Database,
  HardDrive,
  Network,
  Radio,
  ShieldCheck,
  SlidersHorizontal,
  Users,
} from 'lucide-vue-next';
import AiSettingsTab from '@/components/settings/AiSettingsTab.vue';
import CameraSettingsTab from '@/components/settings/CameraSettingsTab.vue';
import DatabaseMaintenanceTab from '@/components/settings/DatabaseMaintenanceTab.vue';
import GeneralSettingsTab from '@/components/settings/GeneralSettingsTab.vue';
import PlcSettingsTab from '@/components/settings/PlcSettingsTab.vue';
import RuntimeSettingsTab from '@/components/settings/RuntimeSettingsTab.vue';
import StationCommunicationTab from '@/components/settings/StationCommunicationTab.vue';
import StorageSettingsTab from '@/components/settings/StorageSettingsTab.vue';
import TcpSettingsTab from '@/components/settings/TcpSettingsTab.vue';
import UserManagementTab from '@/components/settings/UserManagementTab.vue';

type SettingsTabId =
  | 'general'
  | 'camera'
  | 'plc'
  | 'tcp'
  | 'station'
  | 'runtime'
  | 'storage'
  | 'ai'
  | 'users'
  | 'database';

interface SettingsNavItem {
  id: SettingsTabId;
  label: string;
  description: string;
  icon: Component;
}

const SETTINGS_TABS: readonly SettingsNavItem[] = [
  {
    id: 'general',
    label: '常规设置',
    description: '软件标题、外观主题、开机自启与恢复默认',
    icon: SlidersHorizontal,
  },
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
    id: 'station',
    label: '工站通讯',
    description: '监听入口、本机工站同步与共享 Token',
    icon: Radio,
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
    id: 'ai',
    label: 'AI 模型',
    description: '服务商共享连接、上游发现、测试与角色路由',
    icon: Bot,
  },
  {
    id: 'users',
    label: '用户管理',
    description: '账号角色维护、重置密码与登录安全策略',
    icon: Users,
  },
  {
    id: 'database',
    label: '数据库维护',
    description: '健康检查、备份恢复、修复与历史清理',
    icon: Database,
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
  return 'general';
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
        <p class="mt-0.5 text-[11px] text-fg-muted">常规、设备通讯、AI 模型与系统维护</p>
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
        全部设置项已迁入新版，仍可由顶栏「旧入口」临时回退。
      </div>
    </aside>

    <!-- Right Content Pane -->
    <section class="min-w-0 flex-1 overflow-hidden bg-bg">
      <GeneralSettingsTab v-if="activeTab === 'general'" />
      <CameraSettingsTab v-else-if="activeTab === 'camera'" />
      <div v-else-if="activeTab === 'plc'" class="h-full overflow-y-auto p-4">
        <PlcSettingsTab />
      </div>
      <TcpSettingsTab v-else-if="activeTab === 'tcp'" />
      <StationCommunicationTab v-else-if="activeTab === 'station'" />
      <div v-else-if="activeTab === 'runtime'" class="h-full overflow-y-auto p-4">
        <RuntimeSettingsTab />
      </div>
      <StorageSettingsTab v-else-if="activeTab === 'storage'" />
      <AiSettingsTab v-else-if="activeTab === 'ai'" />
      <UserManagementTab v-else-if="activeTab === 'users'" />
      <DatabaseMaintenanceTab v-else-if="activeTab === 'database'" />
    </section>
  </div>
</template>
