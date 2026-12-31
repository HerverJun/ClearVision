import type { Component } from 'vue';
import {
  Bot,
  Cable,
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
import { Capabilities } from '@/lib/permissions';

export type SettingsTabId =
  | 'general'
  | 'runtime'
  | 'storage'
  | 'camera'
  | 'communication'
  | 'station'
  | 'ai'
  | 'users'
  | 'database';

export type CommSectionId = 'plc' | 'tcp' | 'serial';

export interface SettingsNavItem {
  id: SettingsTabId;
  groupId: 'general' | 'devices' | 'system';
  label: string;
  description: string;
  keywords: string;
  icon: Component;
  requiredAnyCapabilities?: readonly string[];
  deniedHint?: string;
}

export interface SettingsNavGroup {
  id: 'general' | 'devices' | 'system';
  label: string;
  items: readonly SettingsNavItem[];
}

export interface SettingsCommandItem {
  id: string;
  tab: SettingsTabId;
  section?: CommSectionId;
  label: string;
  subtitle: string;
  keywords: string;
  icon: Component;
}

export const SETTINGS_TABS: readonly SettingsNavItem[] = [
  {
    id: 'general',
    groupId: 'general',
    label: '常规设置',
    description: '软件标题与本机外观主题偏好',
    keywords: 'general theme zhuti changgui 标题 主题 外观',
    icon: SlidersHorizontal,
  },
  {
    id: 'runtime',
    groupId: 'general',
    label: '生产运行保护',
    description: '自动运行、连续 NG 停机与缺料超时保护',
    keywords: 'runtime ng baohu yunxing 保护 停机 缺料',
    icon: ShieldCheck,
    deniedHint: '生产运行保护与开机自启动配置仅管理员可修改，当前账号为只读模式。',
  },
  {
    id: 'storage',
    groupId: 'general',
    label: '文件存储',
    description: '图像保存目录、留图策略与磁盘空间检测',
    keywords: 'storage disk cunchu 存储 目录 磁盘 留图',
    icon: HardDrive,
  },
  {
    id: 'camera',
    groupId: 'devices',
    label: '相机管理',
    description: '设备发现、绑定、参数与触发预览',
    keywords: 'camera xiangji 相机 标定 曝光 触发',
    icon: Camera,
    requiredAnyCapabilities: [
      Capabilities.CAMERA_BINDINGS_UPDATE,
      Capabilities.CAMERA_PREVIEW_OPERATE,
      Capabilities.CAMERA_CAPTURE,
      Capabilities.TRIGGER_INPUT_OPERATE,
    ],
    deniedHint: '当前账号缺少硬件操作权限（需要工程师或管理员权限），无法查看或管理相机设备。',
  },
  {
    id: 'communication',
    groupId: 'devices',
    label: '设备通讯',
    description: 'PLC / Modbus、TCP 与串口设备连接统一管理与调试',
    keywords: 'communication plc modbus s7 mc fins tcp serial profile shebei 通讯 串口 白名单 资源',
    icon: Network,
    requiredAnyCapabilities: [
      Capabilities.SETTINGS_UPDATE,
      Capabilities.PLC_CONNECTION_TEST,
      Capabilities.TCP_CONNECTIONS_OPERATE,
    ],
    deniedHint: '当前账号缺少硬件通讯操作权限（需要工程师或管理员权限），无法访问设备通讯配置。',
  },
  {
    id: 'station',
    groupId: 'devices',
    label: '工站通讯',
    description: '接入模式、发现端口与工站连接口令',
    keywords: 'station token gongzhan 工站 监听 同步 口令',
    icon: Radio,
    requiredAnyCapabilities: [Capabilities.STATION_COMMUNICATION_UPDATE],
    deniedHint: '工站通讯模式与工站连接口令配置仅管理员可查看和修改。',
  },
  {
    id: 'ai',
    groupId: 'devices',
    label: 'AI 模型',
    description: '服务商共享连接、上游发现、测试与角色路由',
    keywords: 'ai model llm provider 模型 服务商 路由',
    icon: Bot,
  },
  {
    id: 'users',
    groupId: 'system',
    label: '用户与安全',
    description: '账号角色维护、重置密码与登录安全策略',
    keywords: 'users role security yonghu anquan 用户 角色 密码 安全策略',
    icon: Users,
    requiredAnyCapabilities: [Capabilities.USERS_READ],
    deniedHint: '账号管理与全局安全策略仅管理员可查看和修改。',
  },
  {
    id: 'database',
    groupId: 'system',
    label: '系统维护',
    description: '数据库健康检查、备份恢复、历史清理与恢复默认设置',
    keywords: 'database sqlite backup restore cleanup reset weihu 数据库 备份 恢复 清理 重置 恢复默认',
    icon: Database,
    requiredAnyCapabilities: [Capabilities.DATABASE_STATUS_READ, Capabilities.SETTINGS_RESET],
    deniedHint: '数据库运维与恢复默认设置仅管理员可访问。',
  },
];

export const SETTINGS_NAV_GROUPS: readonly SettingsNavGroup[] = [
  {
    id: 'general',
    label: '常规与策略',
    items: SETTINGS_TABS.filter((item) => item.groupId === 'general'),
  },
  {
    id: 'devices',
    label: '设备与互联',
    items: SETTINGS_TABS.filter((item) => item.groupId === 'devices'),
  },
  {
    id: 'system',
    label: '系统运维',
    items: SETTINGS_TABS.filter((item) => item.groupId === 'system'),
  },
];

const TAB_BY_ID = new Map<SettingsTabId, SettingsNavItem>(
  SETTINGS_TABS.map((item) => [item.id, item])
);

const VALID_COMM_SECTIONS = new Set<CommSectionId>(['plc', 'tcp', 'serial']);

const LEGACY_TAB_ALIASES: Readonly<Record<string, { tab: SettingsTabId; section?: CommSectionId }>> = {
  cameras: { tab: 'camera' },
  plc: { tab: 'communication', section: 'plc' },
  tcp: { tab: 'communication', section: 'tcp' },
  resources: { tab: 'communication', section: 'serial' },
  serial: { tab: 'communication', section: 'serial' },
};

export function getSettingsTabMeta(tabId: SettingsTabId): SettingsNavItem {
  return TAB_BY_ID.get(tabId) ?? SETTINGS_TABS[0]!;
}

export function canAccessSettingsTab(
  tabId: SettingsTabId,
  hasCapability: (capability: string) => boolean
): boolean {
  const item = TAB_BY_ID.get(tabId);
  if (!item?.requiredAnyCapabilities || item.requiredAnyCapabilities.length === 0) {
    return true;
  }
  return item.requiredAnyCapabilities.some((cap) => hasCapability(cap));
}

export function resolveCommSection(raw: unknown): CommSectionId {
  const value = Array.isArray(raw) ? raw[0] : raw;
  if (typeof value === 'string') {
    const normalized = value.trim().toLowerCase() as CommSectionId;
    if (VALID_COMM_SECTIONS.has(normalized)) {
      return normalized;
    }
  }
  return 'plc';
}

export function resolveSettingsRouteTarget(
  rawTab: unknown,
  rawSection?: unknown
): { tab: SettingsTabId; section?: CommSectionId; redirected: boolean } {
  const value = Array.isArray(rawTab) ? rawTab[0] : rawTab;
  if (typeof value === 'string') {
    const normalized = value.trim().toLowerCase();
    if (TAB_BY_ID.has(normalized as SettingsTabId)) {
      const tab = normalized as SettingsTabId;
      return tab === 'communication'
        ? { tab, section: resolveCommSection(rawSection), redirected: false }
        : { tab, redirected: false };
    }
    const alias = LEGACY_TAB_ALIASES[normalized];
    if (alias) {
      return {
        tab: alias.tab,
        section: alias.section ?? resolveCommSection(rawSection),
        redirected: true,
      };
    }
  }
  return { tab: 'general', redirected: false };
}

export const SETTINGS_COMMAND_ENTRIES: readonly SettingsCommandItem[] = [
  ...SETTINGS_TABS.map((item) => ({
    id: `settings-${item.id}`,
    tab: item.id,
    label: `设置 · ${item.label}`,
    subtitle: item.description,
    keywords: `settings shezhi 设置 ${item.keywords}`,
    icon: item.icon,
  })),
  {
    id: 'settings-communication-plc',
    tab: 'communication',
    section: 'plc',
    label: '设置 · PLC / Modbus 通讯',
    subtitle: 'S7 / MC / FINS / Modbus TCP 连接参数与地址白名单',
    keywords: 'settings shezhi 设置 plc modbus s7 mc fins 地址 白名单',
    icon: Cpu,
  },
  {
    id: 'settings-communication-tcp',
    tab: 'communication',
    section: 'tcp',
    label: '设置 · TCP 通讯与调试',
    subtitle: 'TCP 客户端/服务端设备连接配置与收发调试',
    keywords: 'settings shezhi 设置 tcp socket 客户端 服务端 调试',
    icon: Network,
  },
  {
    id: 'settings-communication-serial',
    tab: 'communication',
    section: 'serial',
    label: '设置 · 串口通讯配置',
    subtitle: '物理串口号、波特率与帧格式设备连接管理',
    keywords: 'settings shezhi 设置 serial resources com 串口 资源',
    icon: Cable,
  },
];
