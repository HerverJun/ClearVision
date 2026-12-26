import type { OperatorIconMap } from './types';

/**
 * 分割、区域与形态学算子双层线性 SVG 图标集（共 17 个，viewBox 0 0 24 24）
 */
export const REGION_MORPHOLOGY_ICONS: OperatorIconMap = {
  // 1. 全局阈值处理：圆角方框被垂直阈值切线平分（左高浓度前景 / 右留白）+ 底部标尺滑块
  Thresholding: [
    { tag: 'path', role: 'tint', d: 'M5 3H11.5V17H5A2 2 0 0 1 3 15V5A2 2 0 0 1 5 3Z', fillOpacity: 0.28 },
    { tag: 'rect', role: 'primary', x: 3, y: 3, width: 18, height: 14, rx: 2 },
    { tag: 'line', role: 'primary', x1: 11.5, y1: 3, x2: 11.5, y2: 17 },
    { tag: 'path', role: 'secondary', d: 'M3.5 20.2H20.5M3.5 19.2V21.2M20.5 19.2V21.2' },
    { tag: 'circle', role: 'accent', cx: 11.5, cy: 20.2, r: 1.5 },
  ],

  // 2. 自适应阈值：波浪形自适应分割曲面 + 上方局部微填充 + 3x3 局部格点参考
  AdaptiveThreshold: [
    { tag: 'path', role: 'tint', d: 'M5.2 3H18.8A2.2 2.2 0 0 1 21 5.2V10.5C17.5 17.2 14.5 17.2 12 12C9.5 6.8 6.5 6.8 3 13.5V5.2A2.2 2.2 0 0 1 5.2 3Z', fillOpacity: 0.24 },
    { tag: 'path', role: 'secondary', d: 'M9 3V21M15 3V21M3 9H21M3 15H21', strokeDasharray: '1.8 1.8', opacity: 0.45 },
    { tag: 'rect', role: 'primary', x: 3, y: 3, width: 18, height: 18, rx: 2.2 },
    { tag: 'path', role: 'primary', d: 'M3 13.5C6.5 6.8 9.5 6.8 12 12C14.5 17.2 17.5 17.2 21 10.5' },
    { tag: 'circle', role: 'accent', cx: 7.9, cy: 8.3, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 16.1, cy: 15.7, r: 1.05 },
  ],

  // 3. 二值图转区域：左像素阶梯二值块 -> 短箭头 -> 右平滑闭合区域轮廓
  BinaryImageToRegion: [
    { tag: 'path', role: 'tint', d: 'M5.2 6.4H8V14.8H5.2V17.6H2.4V9.2H5.2Z', fillOpacity: 0.14 },
    { tag: 'path', role: 'secondary', d: 'M5.2 9.2H8M2.4 12H8M2.4 14.8H5.2M5.2 9.2V14.8', strokeWidth: 1.1 },
    { tag: 'path', role: 'primary', d: 'M5.2 6.4H8V14.8H5.2V17.6H2.4V9.2H5.2Z' },
    { tag: 'path', role: 'primary', d: 'M9.9 12H13.2M11.8 10.5L13.3 12L11.8 13.5', strokeWidth: 1.45 },
    { tag: 'path', role: 'tint', d: 'M18.6 6.2C20.8 6.2 21.6 8.2 21.4 11C21.2 13.8 20.2 15.2 18.8 16.2C17.4 17.2 16 18 15.4 16.8C14.8 15.6 15.2 13 15.6 10.6C16 8.2 16.8 6.2 18.6 6.2Z', fillOpacity: 0.26 },
    { tag: 'path', role: 'primary', d: 'M18.6 6.2C20.8 6.2 21.6 8.2 21.4 11C21.2 13.8 20.2 15.2 18.8 16.2C17.4 17.2 16 18 15.4 16.8C14.8 15.6 15.2 13 15.6 10.6C16 8.2 16.8 6.2 18.6 6.2Z' },
    { tag: 'circle', role: 'accent', cx: 18.3, cy: 11.8, r: 1.05 },
  ],

  // 4. 矩形框定义：圆角定义矩形框 + 四角实心拖拽柄 + 左上原点坐标十字小标
  RectangleRegion: [
    { tag: 'rect', role: 'tint', x: 7, y: 7, width: 13, height: 13, rx: 1.5 },
    { tag: 'rect', role: 'primary', x: 7, y: 7, width: 13, height: 13, rx: 1.5 },
    { tag: 'path', role: 'secondary', d: 'M9.8 13.5H17.2M13.5 9.8V17.2', strokeDasharray: '1.8 1.8' },
    { tag: 'path', role: 'primary', d: 'M2.3 3.7H5.1M3.7 2.3V5.1', strokeWidth: 1.45 },
    { tag: 'rect', role: 'accent', x: 5.8, y: 5.8, width: 2.4, height: 2.4, rx: 0.5 },
    { tag: 'rect', role: 'accent', x: 18.8, y: 5.8, width: 2.4, height: 2.4, rx: 0.5 },
    { tag: 'rect', role: 'accent', x: 5.8, y: 18.8, width: 2.4, height: 2.4, rx: 0.5 },
    { tag: 'rect', role: 'accent', x: 18.8, y: 18.8, width: 2.4, height: 2.4, rx: 0.5 },
  ],

  // 5. Blob 分析：三个形态大小各异的有机连通域 + 最大斑点外接标注框与质心点
  BlobAnalysis: [
    { tag: 'rect', role: 'secondary', x: 3, y: 3, width: 10, height: 9.8, rx: 1, strokeDasharray: '2.2 1.6' },
    { tag: 'path', role: 'tint', d: 'M8 4.4C10.3 4.2 11.8 5.6 11.6 7.9C11.4 10 9.6 11.6 7.4 11.4C5.4 11.2 4.3 9.6 4.6 7.4C4.9 5.6 6.2 4.6 8 4.4Z', fillOpacity: 0.24 },
    { tag: 'path', role: 'primary', d: 'M8 4.4C10.3 4.2 11.8 5.6 11.6 7.9C11.4 10 9.6 11.6 7.4 11.4C5.4 11.2 4.3 9.6 4.6 7.4C4.9 5.6 6.2 4.6 8 4.4Z' },
    { tag: 'circle', role: 'accent', cx: 8, cy: 7.9, r: 1.15 },
    { tag: 'path', role: 'primary', d: 'M12.8 15.2C15.4 15 17.4 16.1 17.2 18C17 19.9 14.8 20.9 12.2 20.7C9.8 20.5 8.6 19.2 9.1 17.4C9.5 16 10.8 15.3 12.8 15.2Z', fillOpacity: 0.16 },
    { tag: 'path', role: 'primary', d: 'M18.2 5.4C19.8 5.4 20.7 6.6 20.4 8.2C20.1 9.6 18.6 10.3 17.2 9.8C15.9 9.3 15.7 7.6 16.5 6.4C17 5.7 17.5 5.4 18.2 5.4Z', fillOpacity: 0.16 },
  ],

  // 6. 距离变换：三层嵌套同心圆角轮廓（外弱中适中内高亮等高场）+ 中心最远峰值点
  DistanceTransform: [
    { tag: 'rect', role: 'tint', x: 3, y: 3, width: 18, height: 18, rx: 4.8, fillOpacity: 0.09 },
    { tag: 'rect', role: 'secondary', x: 3, y: 3, width: 18, height: 18, rx: 4.8, opacity: 0.55 },
    { tag: 'rect', role: 'tint', x: 6, y: 6, width: 12, height: 12, rx: 3.4, fillOpacity: 0.14 },
    { tag: 'rect', role: 'primary', x: 6, y: 6, width: 12, height: 12, rx: 3.4, strokeWidth: 1.4, opacity: 0.78 },
    { tag: 'rect', role: 'primary', x: 9, y: 9, width: 6, height: 6, rx: 2.1, fillOpacity: 0.24 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.35 },
  ],

  // 7. 形态学操作（通用）：3x3 十字结构核叠加在形态边界轮廓拐点上
  MorphologicalOperation: [
    { tag: 'rect', role: 'tint', x: 3.2, y: 8.8, width: 12, height: 12, rx: 2.2, fillOpacity: 0.12 },
    { tag: 'rect', role: 'secondary', x: 3.2, y: 8.8, width: 12, height: 12, rx: 2.2, strokeDasharray: '2.2 1.8' },
    { tag: 'path', role: 'tint', d: 'M13.5 3.7H16.9V7.1H20.3V10.5H16.9V13.9H13.5V10.5H10.1V7.1H13.5Z', fillOpacity: 0.26 },
    { tag: 'path', role: 'primary', d: 'M13.5 3.7H16.9V7.1H20.3V10.5H16.9V13.9H13.5V10.5H10.1V7.1H13.5Z' },
    { tag: 'rect', role: 'secondary', x: 13.5, y: 7.1, width: 3.4, height: 3.4, strokeWidth: 1.1 },
    { tag: 'circle', role: 'accent', cx: 15.2, cy: 8.8, r: 1 },
  ],

  // 8. 形态学（旧版）：居中圆盘结构核（带中心点）+ 左侧原轮廓 / 右侧变换虚线轮廓对比
  Morphology: [
    { tag: 'path', role: 'tint', d: 'M9 5.2H5A2 2 0 0 0 3 7.2V16.8A2 2 0 0 0 5 18.8H9V16.6A5.5 5.5 0 0 1 9 7.4Z', fillOpacity: 0.12 },
    { tag: 'path', role: 'primary', d: 'M9 5.2H5A2 2 0 0 0 3 7.2V16.8A2 2 0 0 0 5 18.8H9' },
    { tag: 'path', role: 'secondary', d: 'M15 4H17A4 4 0 0 1 21 8V16A4 4 0 0 1 17 20H15', strokeDasharray: '2.2 1.8' },
    { tag: 'circle', role: 'tint', cx: 12, cy: 12, r: 3.8, fillOpacity: 0.26 },
    { tag: 'circle', role: 'primary', cx: 12, cy: 12, r: 3.8 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.25 },
  ],

  // 9. 区域腐蚀：外圈虚线原区域 + 内部缩小核心微填充 + 四向朝内收缩箭头
  RegionErosion: [
    { tag: 'rect', role: 'secondary', x: 2.8, y: 2.8, width: 18.4, height: 18.4, rx: 4, strokeDasharray: '2.6 2' },
    { tag: 'rect', role: 'tint', x: 8.6, y: 8.6, width: 6.8, height: 6.8, rx: 1.8, fillOpacity: 0.28 },
    { tag: 'rect', role: 'primary', x: 8.6, y: 8.6, width: 6.8, height: 6.8, rx: 1.8 },
    { tag: 'path', role: 'primary', d: 'M12 3.5V7.2M10.4 5.6L12 7.3L13.6 5.6M12 20.5V16.8M10.4 18.4L12 16.7L13.6 18.4M3.5 12H7.2M5.6 10.4L7.3 12L5.6 13.6M20.5 12H16.8M18.4 10.4L16.7 12L18.4 13.6', strokeWidth: 1.45 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 0.95 },
  ],

  // 10. 区域膨胀：外圈扩大实线微填充 + 内部虚线原小区域 + 四向朝外扩张箭头
  RegionDilation: [
    { tag: 'rect', role: 'tint', x: 2.8, y: 2.8, width: 18.4, height: 18.4, rx: 4, fillOpacity: 0.18 },
    { tag: 'rect', role: 'primary', x: 2.8, y: 2.8, width: 18.4, height: 18.4, rx: 4 },
    { tag: 'rect', role: 'secondary', x: 8.8, y: 8.8, width: 6.4, height: 6.4, rx: 1.6, strokeDasharray: '2 1.6' },
    { tag: 'path', role: 'primary', d: 'M12 8.2V4.5M10.4 6.1L12 4.4L13.6 6.1M12 15.8V19.5M10.4 17.9L12 19.6L13.6 17.9M8.2 12H4.5M6.1 10.4L4.4 12L6.1 13.6M15.8 12H19.5M17.9 10.4L19.6 12L17.9 13.6', strokeWidth: 1.45 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 0.9 },
  ],

  // 11. 区域开运算：左右两块已断开分离的平滑区域 + 中间虚线噪点桥擦除痕迹
  RegionOpening: [
    { tag: 'rect', role: 'primary', x: 2.8, y: 6, width: 6.4, height: 12, rx: 3.2, fillOpacity: 0.24 },
    { tag: 'rect', role: 'primary', x: 14.8, y: 6, width: 6.4, height: 12, rx: 3.2, fillOpacity: 0.24 },
    { tag: 'path', role: 'secondary', d: 'M9.6 9.6H14.4M9.6 14.4H14.4', strokeDasharray: '1.6 1.6' },
    { tag: 'path', role: 'primary', d: 'M11 11L13 13M13 11L11 13', strokeWidth: 1.35, opacity: 0.75 },
    { tag: 'circle', role: 'accent', cx: 6, cy: 12, r: 1 },
    { tag: 'circle', role: 'accent', cx: 18, cy: 12, r: 1 },
  ],

  // 12. 区域闭运算：完整闭合外轮廓区域 + 内部小孔洞被高亮虚线缝合填平
  RegionClosing: [
    { tag: 'rect', role: 'tint', x: 3, y: 4.5, width: 18, height: 15, rx: 5.5, fillOpacity: 0.16 },
    { tag: 'rect', role: 'primary', x: 3, y: 4.5, width: 18, height: 15, rx: 5.5 },
    { tag: 'circle', role: 'tint', cx: 12, cy: 12, r: 3.6, fillOpacity: 0.22 },
    { tag: 'circle', role: 'secondary', cx: 12, cy: 12, r: 3.6, strokeDasharray: '2 1.6', opacity: 0.75 },
    { tag: 'path', role: 'primary', d: 'M12 10.2V13.8M10.2 12H13.8', strokeWidth: 1.5 },
  ],

  // 13. 区域骨架化：外围柔和虚线 Y 形宽区域（淡微填充）+ 内部精细拓扑中轴骨架线与节点
  RegionSkeleton: [
    { tag: 'path', role: 'tint', d: 'M4.4 8A2.55 2.55 0 0 1 8 4.4L12 8.4L16 4.4A2.55 2.55 0 0 1 19.6 8L14.6 13V18.8A2.6 2.6 0 0 1 9.4 18.8V13Z', fillOpacity: 0.14 },
    { tag: 'path', role: 'secondary', d: 'M4.4 8A2.55 2.55 0 0 1 8 4.4L12 8.4L16 4.4A2.55 2.55 0 0 1 19.6 8L14.6 13V18.8A2.6 2.6 0 0 1 9.4 18.8V13Z', strokeDasharray: '2.2 1.8' },
    { tag: 'path', role: 'primary', d: 'M6.2 6.2L12 12L17.8 6.2M12 12V18.8' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 6.2, cy: 6.2, r: 1 },
    { tag: 'circle', role: 'accent', cx: 17.8, cy: 6.2, r: 1 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 18.8, r: 1 },
  ],

  // 14. 区域并集 A∪B：两重叠圆合并为统一外轮廓与整体微填充 + 内部极淡交叠虚线
  RegionUnion: [
    { tag: 'path', role: 'tint', d: 'M12 7.6A5.5 5.5 0 1 1 12 16.4A5.5 5.5 0 1 1 12 7.6Z', fillOpacity: 0.24 },
    { tag: 'path', role: 'primary', d: 'M12 7.6A5.5 5.5 0 1 1 12 16.4A5.5 5.5 0 1 1 12 7.6Z' },
    { tag: 'path', role: 'secondary', d: 'M12 7.6A5.5 5.5 0 0 1 12 16.4', strokeDasharray: '1.8 1.8', strokeWidth: 1.15, opacity: 0.42 },
    { tag: 'path', role: 'secondary', d: 'M12 16.4A5.5 5.5 0 0 1 12 7.6', strokeDasharray: '1.8 1.8', strokeWidth: 1.15, opacity: 0.42 },
  ],

  // 15. 区域交集 A∩B：两圆外轮廓弱化 + 仅中间橄榄形交集区粗描边与高浓度微填充
  RegionIntersection: [
    { tag: 'path', role: 'secondary', d: 'M12 16.4A5.5 5.5 0 1 1 12 7.6', opacity: 0.52 },
    { tag: 'path', role: 'secondary', d: 'M12 7.6A5.5 5.5 0 1 1 12 16.4', opacity: 0.52 },
    { tag: 'path', role: 'tint', d: 'M12 7.6A5.5 5.5 0 0 1 12 16.4A5.5 5.5 0 0 1 12 7.6Z', fillOpacity: 0.32 },
    { tag: 'path', role: 'primary', d: 'M12 7.6A5.5 5.5 0 0 1 12 16.4A5.5 5.5 0 0 1 12 7.6Z', strokeWidth: 1.8 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.1 },
  ],

  // 16. 区域差集 A-B：左侧月牙形 A-B 实线高微填充 + 右侧减去区域 B 虚线轮廓留白
  RegionDifference: [
    { tag: 'path', role: 'tint', d: 'M12 16.4A5.5 5.5 0 1 1 12 7.6A5.5 5.5 0 0 0 12 16.4Z', fillOpacity: 0.28 },
    { tag: 'path', role: 'primary', d: 'M12 16.4A5.5 5.5 0 1 1 12 7.6A5.5 5.5 0 0 0 12 16.4Z' },
    { tag: 'path', role: 'secondary', d: 'M12 7.6A5.5 5.5 0 1 1 12 16.4', strokeDasharray: '2.2 1.8', opacity: 0.6 },
    { tag: 'line', role: 'secondary', x1: 13.8, y1: 12, x2: 17.2, y2: 12, opacity: 0.7 },
  ],

  // 17. 区域补集：外侧画幅背景高浓度微填充（反向绕行挖空）+ 居中留白目标子区域与清晰内边界
  RegionComplement: [
    { tag: 'path', role: 'tint', d: 'M5.5 3H18.5A2.5 2.5 0 0 1 21 5.5V18.5A2.5 2.5 0 0 1 18.5 21H5.5A2.5 2.5 0 0 1 3 18.5V5.5A2.5 2.5 0 0 1 5.5 3ZM16.3 12A4.3 4.3 0 0 0 7.7 12A4.3 4.3 0 0 0 16.3 12Z', fillOpacity: 0.28 },
    { tag: 'rect', role: 'primary', x: 3, y: 3, width: 18, height: 18, rx: 2.5 },
    { tag: 'circle', role: 'primary', cx: 12, cy: 12, r: 4.3 },
    { tag: 'path', role: 'secondary', d: 'M5.2 7.2V5.2H7.2M16.8 5.2H18.8V7.2M18.8 16.8V18.8H16.8M7.2 18.8H5.2V16.8', opacity: 0.55 },
  ],
};
