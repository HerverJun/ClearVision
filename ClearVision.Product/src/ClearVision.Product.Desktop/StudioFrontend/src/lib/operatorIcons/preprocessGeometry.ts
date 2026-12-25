import type { OperatorIconMap } from './types';

/**
 * 图像预处理·几何变换与像素组合算子（16 个）双层线性（Duotone-Line）SVG 图标
 * 画布：viewBox="0 0 24 24"，所有几何元素与端点安全区 [2, 22]
 */
export const PREPROCESS_GEOMETRY_ICONS: OperatorIconMap = {
  // 1. 图像裁剪：交叉裁剪直角标尺 + 内部高亮微填充选区 + 对角采样参考线
  ImageCrop: [
    { tag: 'rect', role: 'tint', x: 6.5, y: 6.5, width: 11, height: 11, rx: 0.6, fillOpacity: 0.18 },
    { tag: 'line', role: 'secondary', x1: 8.5, y1: 15.5, x2: 15.5, y2: 8.5, strokeDasharray: '2 2' },
    { tag: 'path', role: 'primary', d: 'M6.5 3v14.5H21' },
    { tag: 'path', role: 'primary', d: 'M3 6.5h14.5V21' },
    { tag: 'circle', role: 'accent', cx: 6.5, cy: 6.5, r: 1.15 },
    { tag: 'circle', role: 'accent', cx: 17.5, cy: 17.5, r: 1.15 },
  ],

  // 2. 图像缩放：右下虚线目标大画框 + 左上微填充小画框 + 斜向双向缩放箭头
  ImageResize: [
    { tag: 'rect', role: 'tint', x: 3.8, y: 3.8, width: 8, height: 8, rx: 1.2, fillOpacity: 0.18 },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M11.8 3.8h7.6a1.4 1.4 0 0 1 1.4 1.4v14.2a1.4 1.4 0 0 1-1.4 1.4H5.2a1.4 1.4 0 0 1-1.4-1.4v-7.6',
      strokeDasharray: '2.2 2',
    },
    { tag: 'rect', role: 'primary', x: 3.8, y: 3.8, width: 8, height: 8, rx: 1.2 },
    { tag: 'path', role: 'primary', d: 'M13.4 13.4l5 5M15.8 13.4h-2.4v2.4M16 18.4h2.4V16' },
    { tag: 'circle', role: 'accent', cx: 3.8, cy: 3.8, r: 1.15 },
  ],

  // 3. 图像旋转：居中微倾斜图像卡片 + 环绕顺时针圆弧旋转箭头 + 中心枢轴锚点
  ImageRotate: [
    { tag: 'polygon', role: 'tint', points: '9.1,7.1 17.4,10.1 14.9,16.9 6.6,13.9', fillOpacity: 0.18 },
    { tag: 'polygon', role: 'primary', points: '9.1,7.1 17.4,10.1 14.9,16.9 6.6,13.9' },
    { tag: 'path', role: 'primary', d: 'M5.1 16.8A8.4 8.4 0 1 1 19.6 8.5' },
    { tag: 'polyline', role: 'primary', points: '16.8,7.6 19.6,8.5 20.3,5.5' },
    { tag: 'path', role: 'secondary', d: 'M19.9 14.9A8.4 8.4 0 0 1 8.5 19.6', strokeDasharray: '2 2' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.3 },
  ],

  // 4. 仿射变换：虚线正矩形参考框 + 对边平行倾斜四边形前景 + 3 个仿射基控制点
  AffineTransform: [
    { tag: 'rect', role: 'secondary', x: 3.5, y: 7.8, width: 11.5, height: 12, rx: 0.8, strokeDasharray: '2.2 2' },
    { tag: 'polygon', role: 'tint', points: '8,5.2 19.5,5.2 16,17.2 4.5,17.2', fillOpacity: 0.18 },
    { tag: 'polygon', role: 'primary', points: '8,5.2 19.5,5.2 16,17.2 4.5,17.2' },
    { tag: 'circle', role: 'accent', cx: 8, cy: 5.2, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 19.5, cy: 5.2, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 4.5, cy: 17.2, r: 1.35 },
  ],

  // 5. 透视变换：虚线正矩形背景 + 上窄下宽透视梯形微填充前景 + 4 个单应性角点
  PerspectiveTransform: [
    { tag: 'rect', role: 'secondary', x: 4.5, y: 3.5, width: 15, height: 13, rx: 0.8, strokeDasharray: '2.2 2' },
    { tag: 'polygon', role: 'tint', points: '7.5,6 16.5,6 20.5,19 3.5,19', fillOpacity: 0.18 },
    { tag: 'polygon', role: 'primary', points: '7.5,6 16.5,6 20.5,19 3.5,19' },
    { tag: 'line', role: 'secondary', x1: 5.7, y1: 12.3, x2: 18.3, y2: 12.3 },
    { tag: 'circle', role: 'accent', cx: 7.5, cy: 6, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 16.5, cy: 6, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 20.5, cy: 19, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 3.5, cy: 19, r: 1.35 },
  ],

  // 6. 极坐标展开：左侧同心半圆环扇区 + 极心点 + 向右展开箭头 + 右侧矩形条带
  PolarUnwrap: [
    { tag: 'path', role: 'tint', d: 'M8.8 6.2A5.8 5.8 0 0 0 8.8 17.8V14.6A2.6 2.6 0 0 1 8.8 9.4Z', fillOpacity: 0.18 },
    { tag: 'path', role: 'primary', d: 'M8.8 6.2A5.8 5.8 0 0 0 8.8 17.8V14.6A2.6 2.6 0 0 1 8.8 9.4Z' },
    { tag: 'circle', role: 'accent', cx: 8.8, cy: 12, r: 1.05 },
    { tag: 'path', role: 'primary', d: 'M11.3 12h3.7m-1.7-1.7L15 12l-1.7 1.7' },
    { tag: 'rect', role: 'primary', x: 16.8, y: 5.2, width: 4.2, height: 13.6, rx: 0.9, fillOpacity: 0.16 },
    { tag: 'path', role: 'secondary', d: 'M16.8 9.7h4.2M16.8 14.3h4.2' },
  ],

  // 7. 图像拼接：左右微填充图像框于中央重叠缝合 + 垂直虚线缝合线 + 横向拼接短钉
  ImageStitching: [
    { tag: 'rect', role: 'tint', x: 3, y: 5.5, width: 11, height: 13, rx: 1.4, fillOpacity: 0.14 },
    { tag: 'rect', role: 'tint', x: 10, y: 5.5, width: 11, height: 13, rx: 1.4, fillOpacity: 0.14 },
    { tag: 'path', role: 'primary', d: 'M10 5.5H4.4A1.4 1.4 0 0 0 3 6.9v10.2a1.4 1.4 0 0 0 1.4 1.4H10' },
    { tag: 'path', role: 'primary', d: 'M14 5.5h5.6a1.4 1.4 0 0 1 1.4 1.4v10.2a1.4 1.4 0 0 1-1.4 1.4H14' },
    { tag: 'line', role: 'secondary', x1: 12, y1: 3, x2: 12, y2: 21, strokeDasharray: '2 2' },
    { tag: 'path', role: 'primary', d: 'M9.8 8.8h4.4M9.8 12h4.4M9.8 15.2h4.4' },
  ],

  // 8. 图像切片：2×2 带清晰间隙的独立小瓦片（对角微填充）+ 十字切分虚线
  ImageTiling: [
    { tag: 'rect', role: 'primary', x: 3.4, y: 3.4, width: 6.8, height: 6.8, rx: 1.3, fillOpacity: 0.2 },
    { tag: 'rect', role: 'primary', x: 13.8, y: 3.4, width: 6.8, height: 6.8, rx: 1.3 },
    { tag: 'rect', role: 'primary', x: 3.4, y: 13.8, width: 6.8, height: 6.8, rx: 1.3 },
    { tag: 'rect', role: 'primary', x: 13.8, y: 13.8, width: 6.8, height: 6.8, rx: 1.3, fillOpacity: 0.2 },
    { tag: 'path', role: 'secondary', d: 'M12 2.8v18.4M2.8 12h18.4', strokeDasharray: '2 2' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1 },
  ],

  // 9. 图像组合：虚线组合画板外框 + 左上/左下/右上三张源图卡片 + 右下汇合加号
  ImageCompose: [
    { tag: 'rect', role: 'secondary', x: 2.6, y: 2.6, width: 18.8, height: 18.8, rx: 2.2, strokeDasharray: '2.5 2' },
    { tag: 'rect', role: 'primary', x: 4.8, y: 4.8, width: 6.8, height: 6, rx: 1, fillOpacity: 0.2 },
    { tag: 'rect', role: 'primary', x: 13.8, y: 4.8, width: 5.4, height: 6, rx: 1, fillOpacity: 0.14 },
    { tag: 'rect', role: 'primary', x: 4.8, y: 13, width: 6.8, height: 6.2, rx: 1, fillOpacity: 0.14 },
    { tag: 'path', role: 'primary', d: 'M16.5 14v4.2M14.4 16.1h4.2' },
  ],

  // 10. 边界填充：外圈中空回字形微填充扩展边框 + 四边外扩短线 + 内部实心线框原图
  CopyMakeBorder: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M4.6 2.8H19.4A1.8 1.8 0 0 1 21.2 4.6V19.4A1.8 1.8 0 0 1 19.4 21.2H4.6A1.8 1.8 0 0 1 2.8 19.4V4.6A1.8 1.8 0 0 1 4.6 2.8ZM7.8 7.8V16.2H16.2V7.8Z',
      fillOpacity: 0.2,
    },
    { tag: 'rect', role: 'secondary', x: 2.8, y: 2.8, width: 18.4, height: 18.4, rx: 1.8, strokeDasharray: '2.4 2' },
    { tag: 'rect', role: 'primary', x: 7.8, y: 7.8, width: 8.4, height: 8.4, rx: 0.8 },
    { tag: 'path', role: 'primary', d: 'M12 7.8V5M12 16.2V19M7.8 12H5M16.2 12H19' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.05 },
  ],

  // 11. 图像加法：交错双卡（右上微填充叠影）+ 前卡居中显著粗加号
  ImageAdd: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M7.5 7.5V5.3A1.8 1.8 0 0 1 9.3 3.5h9.4a1.8 1.8 0 0 1 1.8 1.8v9.4a1.8 1.8 0 0 1-1.8 1.8h-2.2V9.3a1.8 1.8 0 0 0-1.8-1.8H7.5Z',
      fillOpacity: 0.22,
    },
    { tag: 'rect', role: 'tint', x: 3.5, y: 7.5, width: 13, height: 13, rx: 1.8, fillOpacity: 0.1 },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M7.5 7.5V5.3A1.8 1.8 0 0 1 9.3 3.5h9.4a1.8 1.8 0 0 1 1.8 1.8v9.4a1.8 1.8 0 0 1-1.8 1.8h-2.2',
    },
    { tag: 'rect', role: 'primary', x: 3.5, y: 7.5, width: 13, height: 13, rx: 1.8 },
    { tag: 'path', role: 'primary', d: 'M10 10.8v6.4M6.8 14h6.4', strokeWidth: 2 },
  ],

  // 12. 图像减法：交错双卡（后卡虚线消隐）+ 前卡居中显著粗减号
  ImageSubtract: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M7.5 7.5V5.3A1.8 1.8 0 0 1 9.3 3.5h9.4a1.8 1.8 0 0 1 1.8 1.8v9.4a1.8 1.8 0 0 1-1.8 1.8h-2.2V9.3a1.8 1.8 0 0 0-1.8-1.8H7.5Z',
      fillOpacity: 0.08,
    },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M7.5 7.5V5.3A1.8 1.8 0 0 1 9.3 3.5h9.4a1.8 1.8 0 0 1 1.8 1.8v9.4a1.8 1.8 0 0 1-1.8 1.8h-2.2',
      strokeDasharray: '2.2 2',
    },
    { tag: 'rect', role: 'primary', x: 3.5, y: 7.5, width: 13, height: 13, rx: 1.8, fillOpacity: 0.16 },
    { tag: 'line', role: 'primary', x1: 6.6, y1: 14, x2: 13.4, y2: 14, strokeWidth: 2.1 },
  ],

  // 13. 图像融合：两对角重叠圆角方框 + 重叠交区高浓度微填充与斜线混合纹理
  ImageBlend: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M10.3 8.5H15.5v5.2a1.8 1.8 0 0 1-1.8 1.8H8.5v-5.2a1.8 1.8 0 0 1 1.8-1.8Z',
      fillOpacity: 0.24,
    },
    { tag: 'line', role: 'secondary', x1: 9.6, y1: 12.8, x2: 12.8, y2: 9.6 },
    { tag: 'line', role: 'secondary', x1: 11.2, y1: 14.4, x2: 14.4, y2: 11.2 },
    { tag: 'rect', role: 'primary', x: 3, y: 3, width: 12.5, height: 12.5, rx: 1.8 },
    { tag: 'rect', role: 'primary', x: 8.5, y: 8.5, width: 12.5, height: 12.5, rx: 1.8 },
  ],

  // 14. 帧平均：三层等距透视堆叠帧卡片（后两层渐隐）+ 前层均值波纹与均值横杠
  FrameAveraging: [
    {
      tag: 'path',
      role: 'secondary',
      d: 'M8.4 7V5.8a1.6 1.6 0 0 1 1.6-1.6h9.2a1.6 1.6 0 0 1 1.6 1.6V13a1.6 1.6 0 0 1-1.6 1.6h-1',
      opacity: 0.38,
    },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M5.8 9.8V8.6A1.6 1.6 0 0 1 7.4 7h9.2a1.6 1.6 0 0 1 1.6 1.6v7.2a1.6 1.6 0 0 1-1.6 1.6h-1',
      opacity: 0.65,
    },
    { tag: 'rect', role: 'tint', x: 3.2, y: 9.8, width: 12.4, height: 10.4, rx: 1.6, fillOpacity: 0.16 },
    { tag: 'rect', role: 'primary', x: 3.2, y: 9.8, width: 12.4, height: 10.4, rx: 1.6 },
    { tag: 'path', role: 'secondary', d: 'M5.6 13.4q1.9-1.6 3.8 0t3.8 0', opacity: 0.72 },
    { tag: 'line', role: 'primary', x1: 5.6, y1: 16.8, x2: 13.2, y2: 16.8 },
  ],

  // 15. 颜色空间转换：三原色品字形圆环（顶圆微填充）+ 外围对称双环形转换箭头
  ColorConversion: [
    { tag: 'circle', role: 'primary', cx: 12, cy: 9, r: 3.2, fillOpacity: 0.2 },
    { tag: 'circle', role: 'primary', cx: 9.4, cy: 13.5, r: 3.2 },
    { tag: 'circle', role: 'primary', cx: 14.6, cy: 13.5, r: 3.2 },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M15.2 4.1A8.5 8.5 0 0 1 20.5 12M8.8 19.9A8.5 8.5 0 0 1 3.5 12',
      opacity: 0.72,
    },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M18.6 10.4L20.5 12l1.2-2.1M5.4 13.6L3.5 12l-1.2 2.1',
      opacity: 0.72,
    },
  ],

  // 16. ROI 裁剪与掩膜：虚线整图外框 + 内部带四角操控手柄的高亮微填充 ROI 选区
  RoiManager: [
    { tag: 'rect', role: 'secondary', x: 3, y: 3.5, width: 18, height: 17, rx: 2, strokeDasharray: '2.4 2' },
    { tag: 'rect', role: 'tint', x: 7, y: 7.5, width: 10, height: 9, rx: 0.8, fillOpacity: 0.2 },
    { tag: 'rect', role: 'primary', x: 7, y: 7.5, width: 10, height: 9, rx: 0.8 },
    { tag: 'path', role: 'secondary', d: 'M10.5 12h3M12 10.5v3' },
    { tag: 'rect', role: 'accent', x: 5.8, y: 6.3, width: 2.4, height: 2.4, rx: 0.5 },
    { tag: 'rect', role: 'accent', x: 15.8, y: 6.3, width: 2.4, height: 2.4, rx: 0.5 },
    { tag: 'rect', role: 'accent', x: 15.8, y: 15.3, width: 2.4, height: 2.4, rx: 0.5 },
    { tag: 'rect', role: 'accent', x: 5.8, y: 15.3, width: 2.4, height: 2.4, rx: 0.5 },
  ],
};
