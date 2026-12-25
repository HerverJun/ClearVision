import type { OperatorIconMap, OperatorSvgIconDef } from './types';

/**
 * 默认算子兜底图标：精密六边形算子内核
 */
export const DEFAULT_OPERATOR_ICON: OperatorSvgIconDef = [
  { tag: 'polygon', role: 'tint', points: '12,3 19.8,7.5 19.8,16.5 12,21 4.2,16.5 4.2,7.5' },
  { tag: 'polygon', role: 'primary', points: '12,3 19.8,7.5 19.8,16.5 12,21 4.2,16.5 4.2,7.5' },
  { tag: 'circle', role: 'secondary', cx: 12, cy: 12, r: 3.5 },
  { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.2 },
];

/**
 * 14 个产品标准分类的高清双层线性 SVG 图标（viewBox 0 0 24 24）
 */
export const CATEGORY_ICON_REGISTRY: OperatorIconMap = {
  // 1. 采集：工业相机机身 + 双层光学镜头 + 快门指示灯
  采集: [
    { tag: 'path', role: 'tint', d: 'M3 8.5a2 2 0 0 1 2-2h2.2l1.4-2h6.8l1.4 2H19a2 2 0 0 1 2 2V18a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8.5Z' },
    { tag: 'path', role: 'primary', d: 'M3 8.5a2 2 0 0 1 2-2h2.2l1.4-2h6.8l1.4 2H19a2 2 0 0 1 2 2V18a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8.5Z' },
    { tag: 'circle', role: 'primary', cx: 12, cy: 13.2, r: 3.8, fillOpacity: 0.14 },
    { tag: 'circle', role: 'secondary', cx: 12, cy: 13.2, r: 1.7 },
    { tag: 'circle', role: 'accent', cx: 17.5, cy: 9.5, r: 0.9 },
  ],

  // 2. 图像预处理：双层对比画框 + 精密增益调节滑块
  图像预处理: [
    { tag: 'rect', role: 'tint', x: 3, y: 4, width: 18, height: 16, rx: 2.2 },
    { tag: 'rect', role: 'primary', x: 3, y: 4, width: 18, height: 16, rx: 2.2 },
    { tag: 'line', role: 'secondary', x1: 6.5, y1: 9, x2: 17.5, y2: 9 },
    { tag: 'line', role: 'secondary', x1: 6.5, y1: 15, x2: 17.5, y2: 15 },
    { tag: 'circle', role: 'primary', cx: 10, cy: 9, r: 1.7, fillOpacity: 0.25 },
    { tag: 'circle', role: 'primary', cx: 14.5, cy: 15, r: 1.7, fillOpacity: 0.25 },
  ],

  // 3. 分割与区域：区域蒙版双层叠加 + 轮廓分界
  分割与区域: [
    { tag: 'rect', role: 'tint', x: 3.5, y: 3.5, width: 11, height: 11, rx: 2.2 },
    { tag: 'rect', role: 'primary', x: 3.5, y: 3.5, width: 11, height: 11, rx: 2.2 },
    { tag: 'circle', role: 'tint', cx: 15, cy: 15, r: 5.5, fillOpacity: 0.2 },
    { tag: 'circle', role: 'primary', cx: 15, cy: 15, r: 5.5 },
    { tag: 'path', role: 'secondary', d: 'M9.8 14.5A5.5 5.5 0 0 1 14.5 9.8' },
  ],

  // 4. 特征提取：特征轮廓折线 + 4 个检测关键角点
  特征提取: [
    { tag: 'polygon', role: 'tint', points: '5,16 9,7 15,11 19,6 19,18 5,18' },
    { tag: 'polyline', role: 'primary', points: '5,16 9,7 15,11 19,6' },
    { tag: 'path', role: 'secondary', d: 'M3.5 19.5h17' },
    { tag: 'circle', role: 'accent', cx: 5, cy: 16, r: 1.4 },
    { tag: 'circle', role: 'accent', cx: 9, cy: 7, r: 1.5 },
    { tag: 'circle', role: 'accent', cx: 15, cy: 11, r: 1.4 },
    { tag: 'circle', role: 'accent', cx: 19, cy: 6, r: 1.5 },
  ],

  // 5. 匹配与定位：四角模板取景框 + 精密十字靶心
  匹配与定位: [
    { tag: 'circle', role: 'tint', cx: 12, cy: 12, r: 5.2 },
    { tag: 'path', role: 'primary', d: 'M3.5 8V5.2A1.7 1.7 0 0 1 5.2 3.5H8M16 3.5h2.8a1.7 1.7 0 0 1 1.7 1.7V8M20.5 16v2.8a1.7 1.7 0 0 1-1.7 1.7H16M8 20.5H5.2a1.7 1.7 0 0 1-1.7-1.7V16' },
    { tag: 'circle', role: 'primary', cx: 12, cy: 12, r: 4.5 },
    { tag: 'path', role: 'secondary', d: 'M12 5.5v2.2M12 16.3v2.2M5.5 12h2.2M16.3 12h2.2' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.3 },
  ],

  // 6. 测量：工业倾斜精密刻度尺 + 双向游标尺寸线
  测量: [
    { tag: 'rect', role: 'tint', x: 3, y: 12.5, width: 18, height: 6.5, rx: 1.4 },
    { tag: 'rect', role: 'primary', x: 3, y: 12.5, width: 18, height: 6.5, rx: 1.4 },
    { tag: 'path', role: 'secondary', d: 'M6.5 12.5v2.8M10 12.5v2M13.5 12.5v3.2M17 12.5v2' },
    { tag: 'path', role: 'primary', d: 'M4.5 7.5h15M6.8 5.3 4.5 7.5l2.3 2.2M17.2 5.3 19.5 7.5l-2.3 2.2' },
  ],

  // 7. 缺陷检测：检测视窗放大镜 + 表面异常裂纹标记
  缺陷检测: [
    { tag: 'circle', role: 'tint', cx: 10.5, cy: 10.5, r: 6.5 },
    { tag: 'circle', role: 'primary', cx: 10.5, cy: 10.5, r: 6.5 },
    { tag: 'line', role: 'primary', x1: 15.4, y1: 15.4, x2: 20.5, y2: 20.5, strokeWidth: 2 },
    { tag: 'polyline', role: 'primary', points: '7.5,11.8 9.8,9.2 11.4,11.3 13.5,8.5' },
    { tag: 'circle', role: 'accent', cx: 13.5, cy: 8.5, r: 1.1 },
  ],

  // 8. 标定与坐标：左下原点 XY 世界坐标轴 + 右上 2×2 标定棋盘格
  标定与坐标: [
    { tag: 'rect', role: 'tint', x: 9.2, y: 4.5, width: 5.2, height: 5.2, fillOpacity: 0.24 },
    { tag: 'rect', role: 'tint', x: 14.4, y: 9.7, width: 5.2, height: 5.2, fillOpacity: 0.24 },
    { tag: 'rect', role: 'primary', x: 9.2, y: 4.5, width: 10.4, height: 10.4, rx: 1.2 },
    { tag: 'path', role: 'secondary', d: 'M14.4 4.5v10.4M9.2 9.7h10.4' },
    { tag: 'path', role: 'primary', d: 'M4.5 19.5V4.5m-1.7 2 1.7-2 1.7 2M4.5 19.5h15m-2-1.7 2 1.7-2 1.7' },
    { tag: 'circle', role: 'accent', cx: 4.5, cy: 19.5, r: 1.1 },
  ],

  // 9. AI推理：神经网络三层拓扑 + 激活核心
  AI推理: [
    { tag: 'circle', role: 'tint', cx: 12, cy: 12, r: 4.5 },
    { tag: 'path', role: 'secondary', d: 'M6.4 7.5 10.5 10.6M6.4 16.5 10.5 13.4M13.5 10.6 17.6 7.5M13.5 13.4 17.6 16.5M6.5 12h2.7M14.8 12h2.7' },
    { tag: 'circle', role: 'primary', cx: 12, cy: 12, r: 2.8, fillOpacity: 0.22 },
    { tag: 'circle', role: 'primary', cx: 5, cy: 7, r: 1.6 },
    { tag: 'circle', role: 'primary', cx: 5, cy: 17, r: 1.6 },
    { tag: 'circle', role: 'primary', cx: 19, cy: 7, r: 1.6 },
    { tag: 'circle', role: 'primary', cx: 19, cy: 17, r: 1.6 },
  ],

  // 10. 3D点云：等轴三维立方体线框 + 内部点云散点
  '3D点云': [
    { tag: 'polygon', role: 'tint', points: '12,3 20,7.5 20,16.5 12,21 4,16.5 4,7.5' },
    { tag: 'polygon', role: 'primary', points: '12,3 20,7.5 20,16.5 12,21 4,16.5 4,7.5' },
    { tag: 'path', role: 'secondary', d: 'M4 7.5 12 12l8-4.5M12 12v9' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 7.4, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 8.2, cy: 13.8, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 15.8, cy: 13.8, r: 1.1 },
  ],

  // 11. 数据处理：结构化数据流卡片 + 运算矩阵符号
  数据处理: [
    { tag: 'rect', role: 'tint', x: 3.5, y: 4, width: 17, height: 16, rx: 2.2 },
    { tag: 'rect', role: 'primary', x: 3.5, y: 4, width: 17, height: 16, rx: 2.2 },
    { tag: 'path', role: 'secondary', d: 'M3.5 9.2h17M10 9.2V20' },
    { tag: 'path', role: 'primary', d: 'M6.3 13.2h1.4M6.3 16.4h1.4M12.8 13.2h4.8M12.8 16.4h3.2' },
    { tag: 'circle', role: 'accent', cx: 6.8, cy: 6.6, r: 0.9 },
  ],

  // 12. 流程控制：条件菱形节点 + 双路执行流
  流程控制: [
    { tag: 'polygon', role: 'tint', points: '12,3.2 16.5,7.7 12,12.2 7.5,7.7' },
    { tag: 'polygon', role: 'primary', points: '12,3.2 16.5,7.7 12,12.2 7.5,7.7' },
    { tag: 'path', role: 'primary', d: 'M7.5 7.7H5.5a1.5 1.5 0 0 0-1.5 1.5v5.3M16.5 7.7h2a1.5 1.5 0 0 1 1.5 1.5v5.3' },
    { tag: 'rect', role: 'primary', x: 2.5, y: 15, width: 4.5, height: 4.5, rx: 1, fillOpacity: 0.16 },
    { tag: 'rect', role: 'primary', x: 17, y: 15, width: 4.5, height: 4.5, rx: 1, fillOpacity: 0.16 },
    { tag: 'line', role: 'secondary', x1: 12, y1: 12.2, x2: 12, y2: 19.5, strokeDasharray: '2 2' },
  ],

  // 13. 通信：工业总线双向报文通道 + 端点节点
  通信: [
    { tag: 'rect', role: 'tint', x: 3, y: 4.5, width: 6.2, height: 15, rx: 1.5 },
    { tag: 'rect', role: 'tint', x: 14.8, y: 4.5, width: 6.2, height: 15, rx: 1.5 },
    { tag: 'rect', role: 'primary', x: 3, y: 4.5, width: 6.2, height: 15, rx: 1.5 },
    { tag: 'rect', role: 'primary', x: 14.8, y: 4.5, width: 6.2, height: 15, rx: 1.5 },
    { tag: 'path', role: 'primary', d: 'M9.2 9.5h5.6m-1.8-1.8 1.8 1.8-1.8 1.8M14.8 14.5H9.2m1.8-1.8-1.8 1.8 1.8 1.8' },
    { tag: 'circle', role: 'accent', cx: 6.1, cy: 8, r: 0.9 },
    { tag: 'circle', role: 'accent', cx: 17.9, cy: 16, r: 0.9 },
  ],

  // 14. 输出与辅助：结果汇出托盘 + 向上/向外导出箭头
  输出与辅助: [
    { tag: 'path', role: 'tint', d: 'M4 13.5h16V18a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2v-4.5Z' },
    { tag: 'path', role: 'primary', d: 'M4 13.5V18a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-4.5' },
    { tag: 'path', role: 'primary', d: 'M12 14.5V4m-3.8 3.6L12 3.8l3.8 3.8' },
    { tag: 'line', role: 'secondary', x1: 8, y1: 16.8, x2: 16, y2: 16.8 },
  ],
};

/**
 * 将历史或中英文混排分类名归一化到 14 个标准分类图标
 */
export function resolveCategoryIconDef(category?: string | null): OperatorSvgIconDef {
  const cat = String(category || '').trim();
  if (!cat) return DEFAULT_OPERATOR_ICON;
  if (CATEGORY_ICON_REGISTRY[cat]) return CATEGORY_ICON_REGISTRY[cat];

  if (/采集|输入/i.test(cat)) return CATEGORY_ICON_REGISTRY['采集'];
  if (/AI|推理|深度学习/i.test(cat)) return CATEGORY_ICON_REGISTRY['AI推理'];
  if (/3D|点云/i.test(cat)) return CATEGORY_ICON_REGISTRY['3D点云'];
  if (/缺陷|检测|Detection/i.test(cat)) return CATEGORY_ICON_REGISTRY['缺陷检测'];
  if (/特征|识别|纹理|Texture|Analysis/i.test(cat)) return CATEGORY_ICON_REGISTRY['特征提取'];
  if (/匹配|定位/i.test(cat)) return CATEGORY_ICON_REGISTRY['匹配与定位'];
  if (/测量|几何/i.test(cat)) return CATEGORY_ICON_REGISTRY['测量'];
  if (/标定|坐标/i.test(cat)) return CATEGORY_ICON_REGISTRY['标定与坐标'];
  if (/区域|分割|形态|Region|Morphology/i.test(cat)) return CATEGORY_ICON_REGISTRY['分割与区域'];
  if (/通信|Communication/i.test(cat)) return CATEGORY_ICON_REGISTRY['通信'];
  if (/控制|流程|Flow/i.test(cat)) return CATEGORY_ICON_REGISTRY['流程控制'];
  if (/数据|变量|逻辑|脚本/i.test(cat)) return CATEGORY_ICON_REGISTRY['数据处理'];
  if (/输出|辅助|通用|存储|保存/i.test(cat)) return CATEGORY_ICON_REGISTRY['输出与辅助'];
  if (/预处理|图像|颜色|频域|拆分|Frequency/i.test(cat)) return CATEGORY_ICON_REGISTRY['图像预处理'];

  return DEFAULT_OPERATOR_ICON;
}
