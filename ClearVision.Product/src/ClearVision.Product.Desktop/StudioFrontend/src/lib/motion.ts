/** 紧致无回弹阻尼弹簧（用于 Quiet Precision 导航/Tab/视图滑块） */
export const SPRING_SNAPPY = {
  type: 'spring' as const,
  stiffness: 460,
  damping: 35,
  mass: 0.85,
};

/** Apple Fluid 丝滑物理弹簧（侧栏胶囊、Spotlight 选中跟随、分段滑块） */
export const SPRING_MAC_FLUID = {
  type: 'spring' as const,
  stiffness: 410,
  damping: 32,
  mass: 0.85,
};

/** Apple Sheet 柔和阻尼弹簧（画廊重排、面板与大卡片过渡） */
export const SPRING_MAC_SHEET = {
  type: 'spring' as const,
  stiffness: 350,
  damping: 34,
  mass: 0.92,
};

/** Apple 微弹触感弹簧（消息气泡、徽标与轻反馈） */
export const SPRING_MAC_BOUNCY = {
  type: 'spring' as const,
  stiffness: 500,
  damping: 27,
  mass: 0.78,
};

/** 异步懒加载精简的 motion-v domMax 特性包（借独立包装模块触发 Rollup tree-shaking） */
export function loadMotionFeatures() {
  return import('./motionDomMax').then((mod) => mod.default);
}
