import type { OperatorIconMap } from './types';

/**
 * 特征提取（13）+ 缺陷检测（4）+ AI 推理（4）共 21 个算子的双层线性 SVG 图标（viewBox 0 0 24 24）
 */
export const FEATURE_DEFECT_AI_ICONS: OperatorIconMap = {
  // =========================================================================
  // 特征提取（13）
  // =========================================================================

  // 1. 边缘检测：左实块与右留白被锐利折线边缘剖开 + 左右阶跃指示短线
  EdgeDetection: [
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.22,
      d: 'M5 3.5h8.5l-2.7 5.5 2.4 6-2.7 5.5H5a2 2 0 0 1-2-2v-13a2 2 0 0 1 2-2Z',
    },
    { tag: 'rect', role: 'secondary', x: 3, y: 3.5, width: 18, height: 17, rx: 2 },
    {
      tag: 'polyline',
      role: 'primary',
      strokeWidth: 1.85,
      points: '13.5,3.5 10.8,9 13.2,15 10.5,20.5',
    },
    { tag: 'path', role: 'primary', d: 'M5.2 8.5h3M15.8 15.5h3' },
    { tag: 'circle', role: 'accent', cx: 10.8, cy: 9, r: 1.2 },
    { tag: 'circle', role: 'accent', cx: 13.2, cy: 15, r: 1.2 },
  ],

  // 2. 亚像素边缘：3×3 虚线像素网格 + 光滑曲线亚像素斜穿格中并标注插值节点
  SubpixelEdgeDetection: [
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.16,
      d: 'M3 18.5C9 17.5 12 7.5 21 5.5v14a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 19.5v-1Z',
    },
    { tag: 'rect', role: 'secondary', x: 3, y: 3, width: 18, height: 18, rx: 1.5 },
    {
      tag: 'path',
      role: 'secondary',
      strokeDasharray: '2 2',
      d: 'M9 3v18M15 3v18M3 9h18M3 15h18',
    },
    { tag: 'path', role: 'primary', d: 'M3 18.5C9 17.5 12 7.5 21 5.5' },
    { tag: 'circle', role: 'primary', cx: 10.9, cy: 12.4, r: 2.3 },
    { tag: 'circle', role: 'accent', cx: 6.6, cy: 16.7, r: 1.2 },
    { tag: 'circle', role: 'accent', cx: 10.9, cy: 12.4, r: 1 },
    { tag: 'circle', role: 'accent', cx: 16.7, cy: 7.3, r: 1.2 },
  ],

  // 3. 轮廓检测：内外嵌套层次闭合轮廓（外实线 + 内虚线岛洞与微填充）
  ContourDetection: [
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.12,
      d: 'M7 4.2C10.5 2.8 16.5 3.6 19.2 7.2C21.6 10.4 20.8 16.2 17.5 18.8C14.2 21.4 7.8 21.2 5 17.8C2.6 14.8 3.2 5.7 7 4.2Z',
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M7 4.2C10.5 2.8 16.5 3.6 19.2 7.2C21.6 10.4 20.8 16.2 17.5 18.8C14.2 21.4 7.8 21.2 5 17.8C2.6 14.8 3.2 5.7 7 4.2Z',
    },
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.24,
      d: 'M10.2 9.4C12 8.2 14.8 9 15.4 11.2C16 13.4 14.2 15.6 11.6 15.4C9.2 15.2 8.4 10.6 10.2 9.4Z',
    },
    {
      tag: 'path',
      role: 'secondary',
      strokeWidth: 1.45,
      opacity: 0.78,
      strokeDasharray: '2.2 1.8',
      d: 'M10.2 9.4C12 8.2 14.8 9 15.4 11.2C16 13.4 14.2 15.6 11.6 15.4C9.2 15.2 8.4 10.6 10.2 9.4Z',
    },
    { tag: 'circle', role: 'accent', cx: 7, cy: 4.2, r: 1.2 },
    { tag: 'circle', role: 'accent', cx: 10.2, cy: 9.4, r: 1.1 },
  ],

  // 4. 角点检测：L 形折角几何块 + 锐利拐角精准双圈与高亮十字角点标记
  CornerDetection: [
    { tag: 'polygon', role: 'tint', points: '9.5,9.5 20.5,9.5 20.5,14.8 14.8,14.8 14.8,20.5 9.5,20.5' },
    { tag: 'polygon', role: 'primary', points: '9.5,9.5 20.5,9.5 20.5,14.8 14.8,14.8 14.8,20.5 9.5,20.5' },
    { tag: 'circle', role: 'secondary', cx: 9.5, cy: 9.5, r: 5.2, strokeDasharray: '2.4 1.8', opacity: 0.72 },
    { tag: 'path', role: 'secondary', d: 'M9.5 2.8v2.2M9.5 14v2.2M2.8 9.5h2.2M14 9.5h2.2' },
    { tag: 'circle', role: 'primary', cx: 9.5, cy: 9.5, r: 2.6, fillOpacity: 0.14 },
    { tag: 'circle', role: 'accent', cx: 9.5, cy: 9.5, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 14.8, cy: 14.8, r: 1 },
  ],

  // 5. Blob 分类标注：两个微填充小斑点分别挂出引线标注标签卡片
  BlobLabeling: [
    { tag: 'circle', role: 'tint', cx: 6.4, cy: 8.2, r: 2.8, fillOpacity: 0.22 },
    { tag: 'ellipse', role: 'tint', cx: 6.6, cy: 16.4, rx: 3.1, ry: 2.3, fillOpacity: 0.16 },
    { tag: 'circle', role: 'primary', cx: 6.4, cy: 8.2, r: 2.8 },
    { tag: 'ellipse', role: 'primary', cx: 6.6, cy: 16.4, rx: 3.1, ry: 2.3 },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M8.8 6.8 11 5.6h2.5M9.5 16.8 11.3 17.8h2.2M15.4 6.2h3.6M15.4 17.8h3.6',
    },
    { tag: 'rect', role: 'primary', x: 13.5, y: 3.5, width: 7.5, height: 5.3, rx: 1.2, fillOpacity: 0.1 },
    { tag: 'rect', role: 'primary', x: 13.5, y: 15.2, width: 7.5, height: 5.3, rx: 1.2, fillOpacity: 0.1 },
    { tag: 'circle', role: 'accent', cx: 6.4, cy: 8.2, r: 1 },
    { tag: 'circle', role: 'accent', cx: 6.6, cy: 16.4, r: 1 },
  ],

  // 6. 条码/二维码识别：四角取景框 + 左上定位方块与宽窄条码竖条
  CodeRecognition: [
    { tag: 'rect', role: 'tint', x: 5.5, y: 5.5, width: 13, height: 13, rx: 1.2, fillOpacity: 0.1 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M3 7.5V5a2 2 0 0 1 2-2h2.5M16.5 3H19a2 2 0 0 1 2 2v2.5M21 16.5V19a2 2 0 0 1-2 2h-2.5M7.5 21H5a2 2 0 0 1-2-2v-2.5',
    },
    { tag: 'rect', role: 'primary', x: 6.2, y: 6.2, width: 5, height: 5, rx: 0.8, fillOpacity: 0.22 },
    { tag: 'rect', role: 'accent', x: 7.9, y: 7.9, width: 1.6, height: 1.6, rx: 0.3 },
    { tag: 'path', role: 'primary', strokeWidth: 2, d: 'M14.4 6.4v11.2M6.8 14v3.6' },
    { tag: 'path', role: 'secondary', strokeWidth: 1.4, opacity: 0.72, d: 'M10.4 14v3.6M17.6 6.4v11.2' },
  ],

  // 7. 颜色分析：三扇区 HSV 色轮（主扇区深微填充）+ 顶部颜色范围检出指针
  ColorDetection: [
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.28,
      d: 'M5.9 10.2A7 7 0 0 1 18.1 10.2L14.6 12.2A3 3 0 0 0 9.4 12.2Z',
    },
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.12,
      d: 'M18.1 10.2A7 7 0 0 1 12 20.7v-4A3 3 0 0 0 14.6 12.2Z',
    },
    { tag: 'circle', role: 'primary', cx: 12, cy: 13.7, r: 7 },
    { tag: 'circle', role: 'primary', cx: 12, cy: 13.7, r: 3 },
    { tag: 'path', role: 'secondary', d: 'M4 9.1 9.4 12.2M20 9.1 14.6 12.2M12 16.7v4' },
    { tag: 'polygon', role: 'accent', points: '12,6.1 10,3.2 14,3.2' },
  ],

  // 8. 直方图分析：坐标轴 + 钟形分布直方图柱群 + 均值竖虚线与标准差标注
  HistogramAnalysis: [
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.2,
      d: 'M5.5 20.5v-4h2.8V12h2.8V8.5h2.8v4h2.8V17h2.8v3.5Z',
    },
    { tag: 'path', role: 'secondary', d: 'M8.3 16.5v4M11.1 12v8.5M13.9 12.5v8M16.7 17v3.5' },
    { tag: 'line', role: 'secondary', x1: 12.5, y1: 3.5, x2: 12.5, y2: 20.5, strokeDasharray: '2 1.8' },
    { tag: 'path', role: 'primary', d: 'M3.5 4v16.5H21' },
    { tag: 'path', role: 'primary', d: 'M5.5 20.5v-4h2.8V12h2.8V8.5h2.8v4h2.8V17h2.8v3.5' },
    { tag: 'path', role: 'primary', d: 'M8.8 5.2h7.4M8.8 3.8v2.8M16.2 3.8v2.8' },
    { tag: 'circle', role: 'accent', cx: 12.5, cy: 5.2, r: 1.3 },
  ],

  // 9. 图像差异率分析：两张重叠对比画框 + 中央交集高对比差值闪烁斑块
  ImageDiff: [
    { tag: 'rect', role: 'tint', x: 7.5, y: 7.5, width: 9, height: 9, rx: 1, fillOpacity: 0.22 },
    { tag: 'rect', role: 'primary', x: 3, y: 3, width: 13.5, height: 13.5, rx: 2 },
    { tag: 'rect', role: 'primary', x: 7.5, y: 7.5, width: 13.5, height: 13.5, rx: 2 },
    { tag: 'path', role: 'secondary', d: 'M9 15 10.5 13.5M13.5 10.5 15 9' },
    {
      tag: 'polygon',
      role: 'accent',
      points: '12,8.8 13,11 15.2,12 13,13 12,15.2 11,13 8.8,12 11,11',
    },
  ],

  // 10. 像素统计：2×2 不同灰度微填充像素方阵 + 行列投影线与右下求和符号
  PixelStatistics: [
    { tag: 'rect', role: 'primary', x: 3, y: 3, width: 4.8, height: 4.8, rx: 0.9, fillOpacity: 0.36 },
    { tag: 'rect', role: 'primary', x: 9.2, y: 3, width: 4.8, height: 4.8, rx: 0.9, fillOpacity: 0.14 },
    { tag: 'rect', role: 'primary', x: 3, y: 9.2, width: 4.8, height: 4.8, rx: 0.9, fillOpacity: 0.24 },
    { tag: 'rect', role: 'primary', x: 9.2, y: 9.2, width: 4.8, height: 4.8, rx: 0.9, fillOpacity: 0.06 },
    { tag: 'path', role: 'secondary', d: 'M16.4 5.4h4.1M16.4 11.4h2.6M5.4 16.4v4.1M11.4 16.4v2.6' },
    { tag: 'polyline', role: 'primary', points: '20.5,14.2 15.6,14.2 18.3,17.2 15.6,20.2 20.5,20.2' },
    { tag: 'circle', role: 'accent', cx: 5.4, cy: 5.4, r: 1 },
  ],

  // 11. 清晰度评估：四角对焦框内，低缓失焦虚线波 vs 同心高耸锐利聚焦尖峰曲线
  SharpnessEvaluation: [
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.22,
      d: 'M7.4 17.5C9.8 17.5 10.6 6.8 12 6.8S14.2 17.5 16.6 17.5Z',
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M3 7.5V5a2 2 0 0 1 2-2h2.5M16.5 3H19a2 2 0 0 1 2 2v2.5M21 16.5V19a2 2 0 0 1-2 2h-2.5M7.5 21H5a2 2 0 0 1-2-2v-2.5',
    },
    { tag: 'line', role: 'secondary', x1: 5, y1: 17.5, x2: 19, y2: 17.5 },
    {
      tag: 'path',
      role: 'secondary',
      strokeDasharray: '2 1.6',
      opacity: 0.78,
      d: 'M5.2 17.5C7.6 17.5 9.1 12.2 12 12.2S16.4 17.5 18.8 17.5',
    },
    { tag: 'path', role: 'primary', d: 'M7.4 17.5C9.8 17.5 10.6 6.8 12 6.8S14.2 17.5 16.6 17.5' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 6.8, r: 1.25 },
  ],

  // 12. GLCM 纹理特征：45° 纹理条纹方块 + 对角共生偏移双点箭头
  GlcmTexture: [
    { tag: 'rect', role: 'tint', x: 3.5, y: 3.5, width: 17, height: 17, rx: 2 },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M14.5 3.5 20.5 9.5M9.3 3.5 20.5 14.7M3.5 9.3 14.7 20.5M3.5 14.5 9.5 20.5',
    },
    { tag: 'rect', role: 'primary', x: 3.5, y: 3.5, width: 17, height: 17, rx: 2 },
    { tag: 'path', role: 'primary', strokeWidth: 1.7, d: 'M9.2 14.8 14.4 9.6M11.8 9.6h2.6v2.6' },
    { tag: 'circle', role: 'accent', cx: 7.8, cy: 16.2, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 16.2, cy: 7.8, r: 1.45 },
  ],

  // 13. Laws 纹理滤波：3×3 编织棋盘能量矩阵 + 对角高能微填充块
  LawsTextureFilter: [
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.28,
      d: 'M3.3 5.1a1.8 1.8 0 0 1 1.8-1.8h4v5.8H3.3V5.1ZM9.1 9.1h5.8v5.8H9.1V9.1ZM14.9 14.9h5.8v4a1.8 1.8 0 0 1-1.8 1.8h-4v-5.8Z',
    },
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.13,
      d: 'M14.9 3.3h4a1.8 1.8 0 0 1 1.8 1.8v4h-5.8V3.3ZM3.3 14.9h5.8v5.8h-4a1.8 1.8 0 0 1-1.8-1.8v-4Z',
    },
    { tag: 'path', role: 'secondary', d: 'M9.1 3.3v17.4M14.9 3.3v17.4M3.3 9.1h17.4M3.3 14.9h17.4' },
    { tag: 'rect', role: 'primary', x: 3.3, y: 3.3, width: 17.4, height: 17.4, rx: 1.8 },
    { tag: 'path', role: 'primary', strokeWidth: 1.4, d: 'M12 5v2.4M12 16.6V19M5 12h2.4M16.6 12H19' },
    { tag: 'circle', role: 'accent', cx: 6.2, cy: 6.2, r: 1.15 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 17.8, cy: 17.8, r: 1.15 },
  ],

  // =========================================================================
  // 缺陷检测（4）
  // =========================================================================

  // 14. 表面缺陷检测：光滑工业平板表面 + 中央醒目划痕裂纹 + 缺陷告警虚线框
  SurfaceDefectDetection: [
    { tag: 'rect', role: 'tint', x: 3, y: 4.5, width: 18, height: 15, rx: 2, fillOpacity: 0.13 },
    { tag: 'rect', role: 'tint', x: 6.5, y: 7.5, width: 11, height: 9, rx: 1.2, fillOpacity: 0.16 },
    { tag: 'rect', role: 'primary', x: 3, y: 4.5, width: 18, height: 15, rx: 2 },
    {
      tag: 'rect',
      role: 'secondary',
      x: 6.5,
      y: 7.5,
      width: 11,
      height: 9,
      rx: 1.2,
      strokeDasharray: '2.4 1.8',
      opacity: 0.78,
    },
    { tag: 'polyline', role: 'primary', strokeWidth: 1.85, points: '8.4,14.4 11.1,11.2 12.9,12.8 15.5,9.5' },
    { tag: 'circle', role: 'accent', cx: 17.5, cy: 7.5, r: 1.45 },
  ],

  // 15. 边缘间距缺陷检测：平行上下边界中下缘出现局部凹陷缺口 + 实心缺陷警报点
  EdgePairDefect: [
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.16,
      d: 'M3 6.5H21V17.5H15.4L12 12.6L8.6 17.5H3Z',
    },
    { tag: 'line', role: 'primary', x1: 3, y1: 6.5, x2: 21, y2: 6.5 },
    { tag: 'path', role: 'primary', d: 'M3 17.5H8.6L12 12.6L15.4 17.5H21' },
    { tag: 'line', role: 'secondary', x1: 8.6, y1: 17.5, x2: 15.4, y2: 17.5, strokeDasharray: '2 1.8' },
    { tag: 'path', role: 'secondary', d: 'M5.8 8.2v7.6M4.6 9.5 5.8 8.2l1.2 1.3M4.6 14.5 5.8 15.8l1.2-1.3' },
    { tag: 'circle', role: 'secondary', cx: 12, cy: 12.6, r: 3.1, strokeDasharray: '2 1.6', opacity: 0.75 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12.6, r: 1.5 },
  ],

  // 16. 检测顺序判定：从左到右串联 1-2-3 序列表块与箭头 + 右端顺序校验对勾
  DetectionSequenceJudge: [
    { tag: 'rect', role: 'primary', x: 2.5, y: 4.6, width: 4.2, height: 4.8, rx: 1, fillOpacity: 0.12 },
    { tag: 'rect', role: 'primary', x: 9.9, y: 4.6, width: 4.2, height: 4.8, rx: 1, fillOpacity: 0.22 },
    { tag: 'rect', role: 'primary', x: 17.3, y: 4.6, width: 4.2, height: 4.8, rx: 1, fillOpacity: 0.34 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M6.7 7h3M8.5 5.8 9.7 7 8.5 8.2M14.1 7h3m-1.2-1.2L17.1 7l-1.2 1.2',
    },
    { tag: 'path', role: 'secondary', strokeDasharray: '2 1.8', d: 'M4.6 11.2V16h9.5M12 11.2V16' },
    { tag: 'circle', role: 'primary', cx: 17.8, cy: 16, r: 3.5, fillOpacity: 0.16 },
    { tag: 'polyline', role: 'primary', points: '16.2,16 17.3,17.2 19.4,14.8' },
    { tag: 'circle', role: 'accent', cx: 4.6, cy: 16, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 16, r: 1.1 },
  ],

  // 17. 双模态投票：左上圆与左下双形态输入汇聚至右侧决策盾牌输出
  DualModalVoting: [
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.2,
      d: 'M16.6 6.4 20.8 8.2V12c0 2.9-1.8 5-4.2 5.9-2.4-.9-4.2-3-4.2-5.9V8.2l4.2-1.8Z',
    },
    { tag: 'path', role: 'secondary', d: 'M8.1 6.5h1.1a1 1 0 0 1 1 1v9a1 1 0 0 1-1 1H8M10.2 12h2.2' },
    { tag: 'circle', role: 'primary', cx: 5.5, cy: 6.5, r: 2.6, fillOpacity: 0.18 },
    { tag: 'rect', role: 'primary', x: 3, y: 15, width: 5, height: 5, rx: 1, fillOpacity: 0.18 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M16.6 6.4 20.8 8.2V12c0 2.9-1.8 5-4.2 5.9-2.4-.9-4.2-3-4.2-5.9V8.2l4.2-1.8Z',
    },
    { tag: 'polyline', role: 'primary', points: '14.9,12.1 16.1,13.4 18.5,10.8' },
    { tag: 'circle', role: 'accent', cx: 10.2, cy: 12, r: 1.3 },
  ],

  // =========================================================================
  // AI 推理（4）
  // =========================================================================

  // 18. 深度学习：精炼 3 层全连接神经网络（左 2 → 中 3 微填充 → 右 2）
  DeepLearning: [
    {
      tag: 'path',
      role: 'secondary',
      d: 'M6.5 7.2 10.2 5.8M6.3 8.7 10.4 11M5.8 9.3 10.9 17.2M5.8 14.7 10.9 6.8M6.3 15.3 10.4 13M6.5 16.8 10.2 18.2M13.8 5.8 17.5 7.2M13.6 11 17.7 8.7M13.1 17.2 18.2 9.3M13.1 6.8 18.2 14.7M13.6 13 17.7 15.3M13.8 18.2 17.5 16.8',
    },
    { tag: 'circle', role: 'primary', cx: 4.8, cy: 7.8, r: 1.8 },
    { tag: 'circle', role: 'primary', cx: 4.8, cy: 16.2, r: 1.8 },
    { tag: 'circle', role: 'primary', cx: 12, cy: 5.2, r: 1.9, fillOpacity: 0.24 },
    { tag: 'circle', role: 'primary', cx: 12, cy: 12, r: 1.9, fillOpacity: 0.28 },
    { tag: 'circle', role: 'primary', cx: 12, cy: 18.8, r: 1.9, fillOpacity: 0.24 },
    { tag: 'circle', role: 'primary', cx: 19.2, cy: 7.8, r: 1.8 },
    { tag: 'circle', role: 'primary', cx: 19.2, cy: 16.2, r: 1.8 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 0.85 },
  ],

  // 19. 语义分割：图像画框平滑分割为背景、地面、前景物体 3 层语义掩码
  SemanticSegmentation: [
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.06,
      d: 'M5.2 3.5h13.6A2.2 2.2 0 0 1 21 5.7v7.5C14.5 13.8 8 14.2 3 14.8V5.7a2.2 2.2 0 0 1 2.2-2.2Z',
    },
    {
      tag: 'path',
      role: 'tint',
      fillOpacity: 0.17,
      d: 'M3 14.8C8 14.2 14.5 13.8 21 13.2v5.1a2.2 2.2 0 0 1-2.2 2.2H5.2A2.2 2.2 0 0 1 3 18.3v-3.5Z',
    },
    {
      tag: 'path',
      role: 'secondary',
      strokeDasharray: '2.2 1.6',
      d: 'M3 14.8C4.8 14.6 6 14.5 7.1 14.4M15.3 13.9C17.4 13.7 19.2 13.5 21 13.2',
    },
    { tag: 'rect', role: 'primary', x: 3, y: 3.5, width: 18, height: 17, rx: 2.2 },
    {
      tag: 'path',
      role: 'primary',
      fillOpacity: 0.28,
      d: 'M7.2 15.6C6.8 11.2 8.2 7.2 11.4 7.2C14.6 7.2 15.6 10.8 15.2 15.2C13 15.9 9.6 16.1 7.2 15.6Z',
    },
    { tag: 'circle', role: 'accent', cx: 11.2, cy: 11.4, r: 1.2 },
  ],

  // 20. 异常检测：虚线包络圈内规律正常圆点集群 + 圈外孤立醒目菱形异常离群点
  AnomalyDetection: [
    { tag: 'circle', role: 'tint', cx: 9.2, cy: 14.3, r: 6.2 },
    { tag: 'circle', role: 'secondary', cx: 9.2, cy: 14.3, r: 6.2, strokeDasharray: '2.4 1.8', opacity: 0.72 },
    { tag: 'circle', role: 'primary', cx: 7, cy: 12.1, r: 1.15, fillOpacity: 0.18 },
    { tag: 'circle', role: 'primary', cx: 11.4, cy: 12.1, r: 1.15, fillOpacity: 0.18 },
    { tag: 'circle', role: 'primary', cx: 7, cy: 16.5, r: 1.15, fillOpacity: 0.18 },
    { tag: 'circle', role: 'primary', cx: 11.4, cy: 16.5, r: 1.15, fillOpacity: 0.18 },
    { tag: 'circle', role: 'tint', cx: 18, cy: 6.2, r: 3.1, fillOpacity: 0.16 },
    { tag: 'polygon', role: 'accent', points: '18,3.6 20.6,6.2 18,8.8 15.4,6.2' },
  ],

  // 21. OCR 识别：四角取景框 + 纯几何路径字符 A + 水平光学扫描线与微填充光带
  OcrRecognition: [
    { tag: 'rect', role: 'tint', x: 4.5, y: 7.4, width: 15, height: 3.6, rx: 0.6, fillOpacity: 0.18 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M3 7.5V5a2 2 0 0 1 2-2h2.5M16.5 3H19a2 2 0 0 1 2 2v2.5M21 16.5V19a2 2 0 0 1-2 2h-2.5M7.5 21H5a2 2 0 0 1-2-2v-2.5',
    },
    { tag: 'path', role: 'primary', d: 'M8.2 17.6 12 6.4l3.8 11.2M9.4 14.2h5.2' },
    { tag: 'line', role: 'secondary', x1: 4.5, y1: 11, x2: 19.5, y2: 11, opacity: 0.78 },
    { tag: 'circle', role: 'accent', cx: 4.5, cy: 11, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 19.5, cy: 11, r: 1.1 },
  ],

  // 22. 统计黄金模板比对：基准模板框 + 均值/方差容差带 + 超差缺陷高亮峰值点
  VariationModel: [
    { tag: 'rect', role: 'tint', x: 3.2, y: 7.8, width: 17.6, height: 8.4, rx: 1.5, fillOpacity: 0.16 },
    { tag: 'rect', role: 'primary', x: 3.2, y: 3.6, width: 17.6, height: 16.8, rx: 2.2 },
    { tag: 'line', role: 'secondary', x1: 4.4, y1: 8.2, x2: 19.6, y2: 8.2, strokeDasharray: '2.2 1.5', opacity: 0.8 },
    { tag: 'line', role: 'secondary', x1: 4.4, y1: 15.8, x2: 19.6, y2: 15.8, strokeDasharray: '2.2 1.5', opacity: 0.8 },
    { tag: 'path', role: 'primary', d: 'M4.4 12.2c2.1 0 3.1-0.9 4.7-0.9 1.6 0 2.5 1.7 3.9 1.7 1.3 0 1.9-5.8 3.2-5.8 1.2 0 1.8 4.8 3.4 4.8' },
    { tag: 'circle', role: 'accent', cx: 16.2, cy: 7.2, r: 1.45 },
  ],

  // 23. 颜色分布异常检测：色域三叶聚类分布包络 + 圈外色偏离群异常点
  ColorAnomaly: [
    { tag: 'circle', role: 'tint', cx: 9.6, cy: 10.6, r: 4.2, fillOpacity: 0.15 },
    { tag: 'circle', role: 'tint', cx: 13.6, cy: 14.4, r: 4.2, fillOpacity: 0.12 },
    { tag: 'circle', role: 'primary', cx: 9.6, cy: 10.6, r: 4.2 },
    { tag: 'circle', role: 'primary', cx: 13.6, cy: 14.4, r: 4.2 },
    { tag: 'circle', role: 'secondary', cx: 8.6, cy: 15.2, r: 3.6, strokeDasharray: '2.2 1.5', opacity: 0.78 },
    { tag: 'path', role: 'accent', d: 'M18.6 4.2 21 6.6 18.6 9 16.2 6.6Z' },
    { tag: 'circle', role: 'accent', cx: 18.6, cy: 6.6, r: 0.75 },
  ],
};
