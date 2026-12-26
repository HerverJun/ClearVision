import type { OperatorIconMap } from './types';

/**
 * 第 4 组：匹配与定位（17 个工业视觉算子）
 * 统一规范：viewBox 0 0 24 24，双层线性（tint / secondary / primary / accent），坐标严格落在 [2, 22] 安全区。
 */
export const LOCATE_MATCH_ICONS: OperatorIconMap = {
  // 1. 模板匹配：外围四角取景定位括号 + 居中实心微填充模板小方块 + 精准中心十字
  TemplateMatching: [
    { tag: 'rect', role: 'tint', x: 7, y: 7, width: 10, height: 10, rx: 1.6, fillOpacity: 0.2 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M3 7.5V4.5A1.5 1.5 0 0 1 4.5 3h3M16.5 3h3A1.5 1.5 0 0 1 21 4.5v3M21 16.5v3a1.5 1.5 0 0 1-1.5 1.5h-3M7.5 21h-3A1.5 1.5 0 0 1 3 19.5v-3',
    },
    { tag: 'rect', role: 'primary', x: 7, y: 7, width: 10, height: 10, rx: 1.6 },
    { tag: 'path', role: 'secondary', d: 'M12 9.2v5.6M9.2 12h5.6', opacity: 0.78 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.25 },
  ],

  // 2. 旋转尺度模板匹配：六边形工业零件轮廓（微填充）+ 外围带旋转弧箭头的定位参考圈
  ShapeMatching: [
    { tag: 'polygon', role: 'tint', points: '12,7.3 16.1,9.7 16.1,14.3 12,16.7 7.9,14.3 7.9,9.7', fillOpacity: 0.2 },
    { tag: 'polygon', role: 'primary', points: '12,7.3 16.1,9.7 16.1,14.3 12,16.7 7.9,14.3 7.9,9.7' },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M3.8 9.8A8.5 8.5 0 0 1 20.2 9.8M20.2 14.2A8.5 8.5 0 0 1 3.8 14.2',
      strokeWidth: 1.4,
      opacity: 0.75,
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M18.3 8.4 20.2 9.8l.9-2.2M5.7 15.6 3.8 14.2l-.9 2.2',
      strokeWidth: 1.45,
    },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.3 },
  ],

  // 3. 梯度形状匹配：斜弧轮廓实体（微填充）+ 沿轮廓法线方向垂直伸出的 4 根梯度矢量箭头
  GradientShapeMatch: [
    { tag: 'path', role: 'tint', d: 'M9 20A11 11 0 0 1 20 9v9.5a1.5 1.5 0 0 1-1.5 1.5H9Z', fillOpacity: 0.18 },
    { tag: 'path', role: 'primary', d: 'M9 20A11 11 0 0 1 20 9' },
    { tag: 'path', role: 'secondary', d: 'M12.5 20A7.5 7.5 0 0 1 20 12.5', strokeDasharray: '2 2' },
    {
      tag: 'path',
      role: 'primary',
      d: 'M9.2 17.7 4.5 16.7M6.2 15.9 4.5 16.7l1.2 1.5M10.9 13.9 6.9 11.2M8.8 11.1 6.9 11.2l.6 1.8M13.9 10.9 11.2 6.9M13 7.5 11.2 6.9l-.1 1.9M17.7 9.2 16.7 4.5M18.2 5.7 16.7 4.5l-.8 1.7',
      strokeWidth: 1.4,
    },
    { tag: 'circle', role: 'accent', cx: 9.2, cy: 17.7, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 10.9, cy: 13.9, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 13.9, cy: 10.9, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 17.7, cy: 9.2, r: 1.05 },
  ],

  // 4. 金字塔形状匹配：三层自下而上逐级缩小的金字塔图像层级阶梯 + 顶部锁定点
  PyramidShapeMatch: [
    { tag: 'rect', role: 'tint', x: 3, y: 17.6, width: 18, height: 3.6, rx: 1.2, fillOpacity: 0.14 },
    { tag: 'rect', role: 'tint', x: 6, y: 12.2, width: 12, height: 3.3, rx: 1.1, fillOpacity: 0.2 },
    { tag: 'rect', role: 'tint', x: 9, y: 7.1, width: 6, height: 3, rx: 1, fillOpacity: 0.28 },
    { tag: 'rect', role: 'primary', x: 3, y: 17.6, width: 18, height: 3.6, rx: 1.2 },
    { tag: 'rect', role: 'primary', x: 6, y: 12.2, width: 12, height: 3.3, rx: 1.1 },
    { tag: 'rect', role: 'primary', x: 9, y: 7.1, width: 6, height: 3, rx: 1 },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M4.2 17.6 6 15.5M7.2 12.2 9 10.1M10.1 7.1 11.3 5M19.8 17.6 18 15.5M16.8 12.2 15 10.1M13.9 7.1 12.7 5',
      opacity: 0.68,
    },
    { tag: 'circle', role: 'accent', cx: 12, cy: 3.8, r: 1.25 },
  ],

  // 5. 平面特征匹配：透视倾斜平面面板（微填充）+ 四个投影角点 + 对角单应性投影参考线
  PlanarMatching: [
    { tag: 'polygon', role: 'tint', points: '6.5,4.5 18.5,6.5 20,19.5 4,16.5', fillOpacity: 0.18 },
    { tag: 'polygon', role: 'primary', points: '6.5,4.5 18.5,6.5 20,19.5 4,16.5' },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M6.5 4.5 20 19.5M18.5 6.5 4 16.5',
      strokeDasharray: '2.2 1.8',
      opacity: 0.72,
    },
    { tag: 'circle', role: 'accent', cx: 6.5, cy: 4.5, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 18.5, cy: 6.5, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 20, cy: 19.5, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 4, cy: 16.5, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 12.2, cy: 10.8, r: 1.1 },
  ],

  // 6. 局部可变形匹配：发生柔顺波浪弯曲变形的 2×2 网格曲块（微填充）+ 网格交点变形偏移锚点
  LocalDeformableMatching: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M4 7.5Q8 4 12 6.8Q16 9.6 20 6.2Q20.8 11.6 20 17.2Q16 20.6 12 17.8Q8 15 4 18.5Q3.2 13 4 7.5Z',
      fillOpacity: 0.18,
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M4 7.5Q8 4 12 6.8Q16 9.6 20 6.2Q20.8 11.6 20 17.2Q16 20.6 12 17.8Q8 15 4 18.5Q3.2 13 4 7.5Z',
    },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M3.6 13Q8.1 9.8 12.7 12.2Q16.6 14.3 20.4 11.6M12 6.8Q13.4 12.2 12 17.8',
      opacity: 0.75,
    },
    { tag: 'circle', role: 'accent', cx: 12.7, cy: 12.3, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 6.8, r: 1.15 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 17.8, r: 1.15 },
    { tag: 'circle', role: 'accent', cx: 3.6, cy: 13, r: 1.15 },
    { tag: 'circle', role: 'accent', cx: 20.4, cy: 11.6, r: 1.15 },
  ],

  // 7. AKAZE 特征匹配：左右双图轮廓 + 多尺度大小不同圆圈关键点 + 跨图 2 条平行匹配连线
  AkazeFeatureMatch: [
    { tag: 'rect', role: 'tint', x: 2.5, y: 4.5, width: 7.2, height: 15, rx: 1.6 },
    { tag: 'rect', role: 'tint', x: 14.3, y: 4.5, width: 7.2, height: 15, rx: 1.6 },
    { tag: 'rect', role: 'primary', x: 2.5, y: 4.5, width: 7.2, height: 15, rx: 1.6 },
    { tag: 'rect', role: 'primary', x: 14.3, y: 4.5, width: 7.2, height: 15, rx: 1.6 },
    { tag: 'circle', role: 'primary', cx: 6.1, cy: 9.2, r: 2, strokeWidth: 1.35, fillOpacity: 0.22 },
    { tag: 'circle', role: 'primary', cx: 17.9, cy: 10.2, r: 2, strokeWidth: 1.35, fillOpacity: 0.22 },
    { tag: 'circle', role: 'accent', cx: 6.1, cy: 15.4, r: 1.25 },
    { tag: 'circle', role: 'accent', cx: 17.9, cy: 16.4, r: 1.25 },
    { tag: 'path', role: 'secondary', d: 'M8.1 9.4 15.9 10.05M7.4 15.5 16.6 16.25', opacity: 0.8 },
  ],

  // 8. ORB 特征匹配：带方向指针的环形特征核（中心圆+外围采样点+朝向射线）+ 两条快速连线配对
  OrbFeatureMatch: [
    { tag: 'circle', role: 'tint', cx: 9, cy: 12, r: 5.4, fillOpacity: 0.18 },
    { tag: 'circle', role: 'primary', cx: 9, cy: 12, r: 5.4 },
    { tag: 'line', role: 'primary', x1: 9, y1: 12, x2: 13.6, y2: 8.1, strokeWidth: 1.55 },
    { tag: 'path', role: 'secondary', d: 'M13.6 8.1 18.6 7.5M13.8 14.6 18.6 16.3', opacity: 0.8 },
    { tag: 'circle', role: 'accent', cx: 9, cy: 12, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 9, cy: 6.6, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 4.3, cy: 14.7, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 9, cy: 17.4, r: 1.1 },
    { tag: 'circle', role: 'primary', cx: 20, cy: 7.5, r: 1.45, fillOpacity: 0.24 },
    { tag: 'circle', role: 'primary', cx: 20, cy: 16.5, r: 1.45, fillOpacity: 0.24 },
  ],

  // 9. 点位偏差计算：参考十字虚点 A 与检测实心点 B + 连接两点的 ΔX/ΔY 直角折线与偏移箭头
  PointAlignment: [
    { tag: 'polygon', role: 'tint', points: '6.5,17.5 17.5,17.5 17.5,6.5', fillOpacity: 0.15 },
    { tag: 'path', role: 'secondary', d: 'M9.5 17.5h8v-7.9', strokeDasharray: '2.2 1.8', opacity: 0.78 },
    { tag: 'path', role: 'secondary', d: 'M15.2 17.5v-2.3h2.3', opacity: 0.72 },
    { tag: 'path', role: 'primary', d: 'M4 17.5h5M6.5 15v5', strokeWidth: 1.5 },
    { tag: 'path', role: 'primary', d: 'M8.8 15.2 15.1 8.9M12.2 8.9h2.9v2.9', strokeWidth: 1.5 },
    { tag: 'circle', role: 'primary', cx: 17.5, cy: 6.5, r: 2.8, fillOpacity: 0.18 },
    { tag: 'circle', role: 'accent', cx: 17.5, cy: 6.5, r: 1.35 },
  ],

  // 10. 点位刚性补偿：旧位置虚线点组通过旋转平移弧箭头校准到新位置实心高亮目标点
  PointCorrection: [
    { tag: 'polygon', role: 'tint', points: '5,16.5 13.2,11.2 18.6,7.2 11.2,19', fillOpacity: 0.14 },
    { tag: 'line', role: 'secondary', x1: 6.7, y1: 17.2, x2: 9.5, y2: 18.3, strokeDasharray: '1.8 1.4' },
    { tag: 'circle', role: 'secondary', cx: 5, cy: 16.5, r: 1.8, opacity: 0.68 },
    { tag: 'circle', role: 'secondary', cx: 11.2, cy: 19, r: 1.8, opacity: 0.68 },
    { tag: 'line', role: 'primary', x1: 13.2, y1: 11.2, x2: 18.6, y2: 7.2 },
    { tag: 'circle', role: 'accent', cx: 13.2, cy: 11.2, r: 1.85 },
    { tag: 'circle', role: 'accent', cx: 18.6, cy: 7.2, r: 1.85 },
    { tag: 'path', role: 'primary', d: 'M5.6 12.6Q6.8 5.2 14.8 5.2M12.6 3.5l2.2 1.7-2.2 1.7', strokeWidth: 1.5 },
  ],

  // 11. ROI 位姿补偿：虚线原位矩形框 + 偏移后的实心微填充新位置矩形框 + 中心位移矢量
  PositionCorrection: [
    {
      tag: 'rect',
      role: 'secondary',
      x: 3,
      y: 3.5,
      width: 10.5,
      height: 10,
      rx: 1.4,
      strokeDasharray: '2.2 1.8',
      opacity: 0.72,
    },
    { tag: 'rect', role: 'tint', x: 10.5, y: 10.5, width: 10.5, height: 10, rx: 1.4, fillOpacity: 0.2 },
    { tag: 'rect', role: 'primary', x: 10.5, y: 10.5, width: 10.5, height: 10, rx: 1.4 },
    { tag: 'circle', role: 'accent', cx: 8.2, cy: 8.5, r: 1.25 },
    { tag: 'path', role: 'primary', d: 'M8.2 8.5 15.5 15.5M15.5 12.9v2.6h-2.6', strokeWidth: 1.5 },
  ],

  // 12. ROI 位姿变换：基准水平虚线 ROI 框 + 经旋转与缩放后的倾斜微填充 ROI 框 + 旋转角度小弧线
  RoiTransform: [
    {
      tag: 'rect',
      role: 'secondary',
      x: 4.3,
      y: 7.2,
      width: 13,
      height: 9.6,
      rx: 1.2,
      strokeDasharray: '2.2 1.8',
      opacity: 0.72,
    },
    { tag: 'polygon', role: 'tint', points: '4.1,11.8 13.6,5.9 17.5,12.2 8,18.1', fillOpacity: 0.2 },
    { tag: 'polygon', role: 'primary', points: '4.1,11.8 13.6,5.9 17.5,12.2 8,18.1' },
    { tag: 'path', role: 'primary', d: 'M20 12A9.2 9.2 0 0 0 18.4 6.9M20.4 7.6 18.4 6.9 18.3 9', strokeWidth: 1.5 },
    { tag: 'circle', role: 'accent', cx: 10.8, cy: 12, r: 1.3 },
  ],

  // 13. 边线交点：两条斜向相交长直线（延伸参考虚线）+ 交点处高亮靶圈与实心交点锚点
  EdgeIntersection: [
    { tag: 'circle', role: 'tint', cx: 14.5, cy: 10.5, r: 3.4, fillOpacity: 0.22 },
    { tag: 'path', role: 'primary', d: 'M3.5 14.2 11.3 11.6M10.5 20.5 13.2 13.7' },
    { tag: 'path', role: 'secondary', d: 'M17.7 9.4 21 8.3M15.8 7.3 17.1 4', strokeDasharray: '2 1.6', opacity: 0.75 },
    { tag: 'circle', role: 'primary', cx: 14.5, cy: 10.5, r: 3.4 },
    { tag: 'circle', role: 'accent', cx: 14.5, cy: 10.5, r: 1.4 },
  ],

  // 14. 平行线查找：两条清晰平行倾斜直线 + 垂直法向双箭头与等距平行双斜杠标记
  ParallelLineFind: [
    { tag: 'polygon', role: 'tint', points: '3.5,13.5 13.5,3.5 20.5,10.5 10.5,20.5', fillOpacity: 0.14 },
    { tag: 'line', role: 'primary', x1: 3.5, y1: 13.5, x2: 13.5, y2: 3.5 },
    { tag: 'line', role: 'primary', x1: 10.5, y1: 20.5, x2: 20.5, y2: 10.5 },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M7.2 11.2 12.8 16.8M7.2 13.6v-2.4h2.4M12.8 14.4v2.4h-2.4',
      strokeWidth: 1.35,
      opacity: 0.85,
    },
    { tag: 'path', role: 'primary', d: 'M13.5 9.2 15.8 6.9M15.2 10.9 17.5 8.6', strokeWidth: 1.45 },
    { tag: 'circle', role: 'accent', cx: 11.8, cy: 5.2, r: 1.15 },
    { tag: 'circle', role: 'accent', cx: 18.8, cy: 12.2, r: 1.15 },
  ],

  // 15. 四边形查找：明显非直角的任意不规则四边形（微填充）+ 四个清晰突出顶点锚点
  QuadrilateralFind: [
    { tag: 'polygon', role: 'tint', points: '4.2,5.8 14.2,4.6 19.8,18.8 8.2,17.2', fillOpacity: 0.18 },
    { tag: 'polygon', role: 'primary', points: '4.2,5.8 14.2,4.6 19.8,18.8 8.2,17.2' },
    { tag: 'line', role: 'secondary', x1: 14.2, y1: 4.6, x2: 8.2, y2: 17.2, strokeDasharray: '2.2 2', opacity: 0.68 },
    { tag: 'circle', role: 'accent', cx: 4.2, cy: 5.8, r: 1.75 },
    { tag: 'circle', role: 'accent', cx: 14.2, cy: 4.6, r: 1.75 },
    { tag: 'circle', role: 'accent', cx: 19.8, cy: 18.8, r: 1.75 },
    { tag: 'circle', role: 'accent', cx: 8.2, cy: 17.2, r: 1.75 },
  ],

  // 16. 矩形检测：规范直角检测矩形（微填充）+ 四角外部检测括号 + 内角直角小方标
  RectangleDetection: [
    { tag: 'rect', role: 'tint', x: 5, y: 7, width: 14, height: 10, fillOpacity: 0.18 },
    { tag: 'rect', role: 'primary', x: 5, y: 7, width: 14, height: 10 },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M2.5 8V4.5H6M18 4.5h3.5V8M21.5 16v3.5H18M6 19.5H2.5V16',
      strokeWidth: 1.4,
      opacity: 0.75,
    },
    { tag: 'path', role: 'secondary', d: 'M5 14.2h2.8V17M16.2 7v2.8H19', strokeWidth: 1.3, opacity: 0.85 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.25 },
  ],

  // 17. 轮廓极值：流畅闭合不规则轮廓（微填充）+ 上下左右切线虚线与醒目极值实心圆点
  ContourExtrema: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M9.5 4.5C14.8 4.5 19.5 6.4 19.5 10C19.5 15.2 17.8 19.5 14.5 19.5C9.2 19.5 4.5 17.6 4.5 14C4.5 8.8 6.2 4.5 9.5 4.5Z',
      fillOpacity: 0.18,
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M9.5 4.5C14.8 4.5 19.5 6.4 19.5 10C19.5 15.2 17.8 19.5 14.5 19.5C9.2 19.5 4.5 17.6 4.5 14C4.5 8.8 6.2 4.5 9.5 4.5Z',
    },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M5 4.5h9M10 19.5h9M4.5 9.5v9M19.5 5.5v9',
      strokeDasharray: '2 1.6',
      opacity: 0.72,
    },
    { tag: 'circle', role: 'accent', cx: 9.5, cy: 4.5, r: 1.6 },
    { tag: 'circle', role: 'accent', cx: 19.5, cy: 10, r: 1.6 },
    { tag: 'circle', role: 'accent', cx: 14.5, cy: 19.5, r: 1.6 },
    { tag: 'circle', role: 'accent', cx: 4.5, cy: 14, r: 1.6 },
  ],
};
