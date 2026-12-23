/** 紧致无回弹阻尼弹簧（用于 Quiet Precision 导航/Tab/视图滑块） */
export const SPRING_SNAPPY = {
  type: 'spring' as const,
  stiffness: 520,
  damping: 38,
  mass: 0.9,
};

/** 异步懒加载精简的 motion-v domMax 特性包（借独立包装模块触发 Rollup tree-shaking） */
export function loadMotionFeatures() {
  return import('./motionDomMax').then((mod) => mod.default);
}
