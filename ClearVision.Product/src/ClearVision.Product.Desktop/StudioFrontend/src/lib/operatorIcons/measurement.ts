import type { OperatorIconMap } from './types';

/**
 * 第 5 组：精密测量与几何拟合算子双层线性（Duotone-Line）SVG 图标（共 17 个，viewBox 0 0 24 24）
 */
export const MEASUREMENT_ICONS: OperatorIconMap = {
  // 1. Measurement（通用基础测量）：对角倾斜刻度尺 + 左下/右上被测锚点与直连尺寸虚线
  Measurement: [
    { tag: 'polygon', role: 'tint', points: '6.5,17.5 17.5,6.5 20.3,9.3 9.3,20.3' },
    { tag: 'line', role: 'secondary', x1: 4.4, y1: 14.4, x2: 14.4, y2: 4.4, strokeDasharray: '2 2' },
    { tag: 'path', role: 'secondary', d: 'M4.4 14.4l1.7 1.7M14.4 4.4l1.7 1.7M9.3 14.7l1.5 1.5M12 12l2 2M14.7 9.3l1.5 1.5' },
    { tag: 'polygon', role: 'primary', points: '6.5,17.5 17.5,6.5 20.3,9.3 9.3,20.3' },
    { tag: 'circle', role: 'accent', cx: 4.4, cy: 14.4, r: 1.5 },
    { tag: 'circle', role: 'accent', cx: 14.4, cy: 4.4, r: 1.5 },
  ],

  // 2. CaliperTool（卡尺工具）：主尺横梁 + 左侧固定量爪 + 右侧活动游标量爪微填充 + 扫描方向箭
  CaliperTool: [
    { tag: 'path', role: 'tint', d: 'M14.2 5H17.8V15.8L15 19.5H14.2Z', fillOpacity: 0.22 },
    { tag: 'path', role: 'secondary', d: 'M9.2 6.5v2M11.7 6.5v2M19.2 6.5v2' },
    { tag: 'path', role: 'primary', d: 'M3.5 6.5H20.5V10.5H6.8V19.5H6L3.5 15.8Z' },
    { tag: 'path', role: 'primary', d: 'M14.2 5H17.8V15.8L15 19.5H14.2Z' },
    { tag: 'path', role: 'primary', d: 'M8.4 15h4.4m-1.7-1.7 1.7 1.7-1.7 1.7' },
    { tag: 'circle', role: 'accent', cx: 16, cy: 8.5, r: 0.9 },
  ],

  // 3. ArcCaliper（圆弧卡尺）：弯曲环形扇区扫描带 + 沿弧 3 条径向探测短线 + 弧边检测锚点
  ArcCaliper: [
    { tag: 'path', role: 'tint', d: 'M6.2 4.6A15.5 15.5 0 0 1 19.4 17.8L12.4 18.8A8.5 8.5 0 0 0 5.2 11.6Z' },
    { tag: 'path', role: 'secondary', d: 'M5.7 8.1A12 12 0 0 1 15.9 18.3', strokeDasharray: '2 2' },
    { tag: 'path', role: 'secondary', d: 'M7.5 11.3L9.5 6.5M10.6 13.4L14.3 9.7M12.7 16.5L17.5 14.5' },
    { tag: 'path', role: 'primary', d: 'M6.2 4.6A15.5 15.5 0 0 1 19.4 17.8L12.4 18.8A8.5 8.5 0 0 0 5.2 11.6Z' },
    { tag: 'circle', role: 'accent', cx: 8.5, cy: 8.9, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 12.5, cy: 11.5, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 15.1, cy: 15.5, r: 1.3 },
  ],

  // 4. WidthMeasurement（宽度测量）：左右竖直平行工件边缘墙 + 双向水平测宽箭头 + 多扫描微横线
  WidthMeasurement: [
    { tag: 'rect', role: 'tint', x: 5, y: 4, width: 14, height: 16 },
    { tag: 'path', role: 'secondary', d: 'M5 7H19M5 17H19', strokeDasharray: '2 2' },
    { tag: 'path', role: 'primary', d: 'M5 3.5V20.5M19 3.5V20.5' },
    { tag: 'path', role: 'primary', d: 'M6.2 12H17.8M9 9.4L6.2 12 9 14.6M15 9.4L17.8 12 15 14.6' },
    { tag: 'circle', role: 'accent', cx: 5, cy: 7, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 19, cy: 7, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 5, cy: 17, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 19, cy: 17, r: 1.1 },
  ],

  // 5. GapMeasurement（间隙测量）：左右微填充实心矩形块（留出中间空隙）+ 空隙间双向间隙标尺箭头
  GapMeasurement: [
    { tag: 'rect', role: 'tint', x: 3, y: 4.5, width: 5.2, height: 15, rx: 1 },
    { tag: 'rect', role: 'tint', x: 15.8, y: 4.5, width: 5.2, height: 15, rx: 1 },
    { tag: 'line', role: 'secondary', x1: 8.2, y1: 8.5, x2: 15.8, y2: 8.5, strokeDasharray: '2 1.8' },
    { tag: 'rect', role: 'primary', x: 3, y: 4.5, width: 5.2, height: 15, rx: 1 },
    { tag: 'rect', role: 'primary', x: 15.8, y: 4.5, width: 5.2, height: 15, rx: 1 },
    { tag: 'path', role: 'primary', d: 'M8.8 14.2H15.2M10.7 12.3L8.8 14.2l1.9 1.9M13.3 12.3L15.2 14.2l-1.9 1.9' },
    { tag: 'circle', role: 'accent', cx: 8.2, cy: 8.5, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 15.8, cy: 8.5, r: 1.1 },
  ],

  // 6. LineMeasurement（直线测量）：倾斜检测主直线 + 3 条垂直卡尺采样短辅线 + 两端测量端点圆
  LineMeasurement: [
    { tag: 'polygon', role: 'tint', points: '5,14 15.5,5.6 19,10 8.5,18.4' },
    { tag: 'path', role: 'secondary', d: 'M6.2 12.5l4 5M10 9.5l4 5M13.8 6.5l4 5' },
    { tag: 'line', role: 'primary', x1: 6.1, y1: 16.7, x2: 17.9, y2: 7.3 },
    { tag: 'circle', role: 'primary', cx: 4.5, cy: 18, r: 2, fillOpacity: 0.22 },
    { tag: 'circle', role: 'primary', cx: 19.5, cy: 6, r: 2, fillOpacity: 0.22 },
    { tag: 'circle', role: 'accent', cx: 8.2, cy: 15, r: 1 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1 },
    { tag: 'circle', role: 'accent', cx: 15.8, cy: 9, r: 1 },
  ],

  // 7. CircleMeasurement（圆测量）：标准测量主圆 + 圆心实心点 + 带箭头的半径测量线 R 与圆周采样点
  CircleMeasurement: [
    { tag: 'circle', role: 'tint', cx: 12, cy: 12, r: 8 },
    { tag: 'path', role: 'secondary', d: 'M4.8 12H9.5M12 19.2V14.5', strokeDasharray: '2 2' },
    { tag: 'circle', role: 'primary', cx: 12, cy: 12, r: 8 },
    { tag: 'path', role: 'primary', d: 'M12 12l5.3-5.3M14.7 6.7h2.6v2.6' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.5 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 4, r: 1.2 },
    { tag: 'circle', role: 'accent', cx: 4, cy: 12, r: 1.2 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 20, r: 1.2 },
    { tag: 'circle', role: 'accent', cx: 20, cy: 12, r: 1.2 },
  ],

  // 8. AngleMeasurement（角度测量）：左下顶点发出两条夹角射线 + 扇形角度微填充与测量圆弧
  AngleMeasurement: [
    { tag: 'path', role: 'tint', d: 'M4.5 19L10.1 10.7A10 10 0 0 1 14.5 19Z' },
    { tag: 'path', role: 'secondary', d: 'M7.6 14.4A5.5 5.5 0 0 1 10 19', strokeDasharray: '2 1.8' },
    { tag: 'path', role: 'primary', d: 'M14.2 4.5L4.5 19H20.5' },
    { tag: 'path', role: 'primary', d: 'M10.1 10.7A10 10 0 0 1 14.5 19' },
    { tag: 'circle', role: 'accent', cx: 4.5, cy: 19, r: 1.5 },
    { tag: 'circle', role: 'accent', cx: 10.1, cy: 10.7, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 14.5, cy: 19, r: 1.1 },
  ],

  // 9. ContourMeasurement（轮廓测量）：有机不规则闭合轮廓 + 内部十字质心点 + 外围周长指示箭头
  ContourMeasurement: [
    { tag: 'path', role: 'tint', d: 'M10.5 6C14.5 5.2 18 7.5 17.4 11C17 13 18.4 15.5 16 17.4C13.5 19.2 8.2 18.5 6.4 15.6C5 13.4 6.6 11.2 6.4 9.2C6.2 7 8 6.5 10.5 6Z' },
    { tag: 'path', role: 'secondary', d: 'M9.2 12.2h5.2M11.8 9.6v5.2' },
    { tag: 'path', role: 'secondary', d: 'M3.4 10.4A9 9 0 0 1 8.4 3.6M6.2 3.1l2.2.5-1.4 1.7', opacity: 0.78 },
    { tag: 'path', role: 'secondary', d: 'M20.6 13.6A9 9 0 0 1 15.6 20.4M17.8 20.9l-2.2-.5 1.4-1.7', opacity: 0.78 },
    { tag: 'path', role: 'primary', d: 'M10.5 6C14.5 5.2 18 7.5 17.4 11C17 13 18.4 15.5 16 17.4C13.5 19.2 8.2 18.5 6.4 15.6C5 13.4 6.6 11.2 6.4 9.2C6.2 7 8 6.5 10.5 6Z' },
    { tag: 'circle', role: 'accent', cx: 11.8, cy: 12.2, r: 1.3 },
  ],

  // 10. PointLineDistance（点线距离）：底部倾斜长直线 + 左上方目标点 + 虚线垂线与直角垂足小方标
  PointLineDistance: [
    { tag: 'circle', role: 'tint', cx: 6.7, cy: 5.8, r: 3.2 },
    { tag: 'polygon', role: 'tint', points: '13,14.2 11.2,11.8 13.6,10 15.4,12.4' },
    { tag: 'line', role: 'secondary', x1: 7.7, y1: 7.1, x2: 13, y2: 14.2, strokeDasharray: '2.2 2' },
    { tag: 'polyline', role: 'secondary', points: '11.2,11.8 13.6,10 15.4,12.4' },
    { tag: 'line', role: 'primary', x1: 4.6, y1: 20.5, x2: 20.6, y2: 8.5 },
    { tag: 'circle', role: 'accent', cx: 6.7, cy: 5.8, r: 1.9 },
    { tag: 'circle', role: 'accent', cx: 13, cy: 14.2, r: 1.2 },
  ],

  // 11. LineLineDistance（线线距离）：上下斜向平行直线 + 垂直法向双向测距箭头与垂足点
  LineLineDistance: [
    { tag: 'polygon', role: 'tint', points: '4.5,12 14.1,4.8 19.5,12 9.9,19.2' },
    { tag: 'path', role: 'secondary', d: 'M4.5 12L9.9 19.2M14.1 4.8L19.5 12', strokeDasharray: '2 2' },
    { tag: 'line', role: 'primary', x1: 3.3, y1: 12.9, x2: 15.3, y2: 3.9 },
    { tag: 'line', role: 'primary', x1: 8.7, y1: 20.1, x2: 20.7, y2: 11.1 },
    { tag: 'path', role: 'primary', d: 'M9.6 8.8L14.4 15.2M9.5 11.4L9.6 8.8l2.5.6M11.9 14.6l2.5.6.1-2.6' },
    { tag: 'circle', role: 'accent', cx: 9.3, cy: 8.4, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 14.7, cy: 15.6, r: 1.3 },
  ],

  // 12. ColorMeasurement（颜色测量）：吸管取样滴管轮廓 + 下方圆形色度取样环与 Lab 色差十字刻度
  ColorMeasurement: [
    { tag: 'circle', role: 'tint', cx: 9.2, cy: 14.8, r: 5.4 },
    { tag: 'path', role: 'tint', d: 'M15.5 6.3L17.3 4.5A1.56 1.56 0 0 1 19.5 6.7L17.7 8.5Z', fillOpacity: 0.22 },
    { tag: 'path', role: 'secondary', d: 'M5.4 14.8H13M9.2 11V18.6' },
    { tag: 'circle', role: 'primary', cx: 9.2, cy: 14.8, r: 5.4 },
    { tag: 'path', role: 'primary', d: 'M13.2 10.8L13.8 8L17.3 4.5A1.56 1.56 0 0 1 19.5 6.7L16 10.2Z' },
    { tag: 'line', role: 'primary', x1: 14.8, y1: 5.6, x2: 18.4, y2: 9.2 },
    { tag: 'circle', role: 'accent', cx: 9.2, cy: 14.8, r: 1.2 },
    { tag: 'circle', role: 'accent', cx: 11.3, cy: 12.7, r: 1 },
  ],

  // 13. GeoMeasurement（几何测量）：微填充三角尺 + 内嵌小圆 + 中心测点与刻度辅线
  GeoMeasurement: [
    { tag: 'polygon', role: 'tint', points: '12,3.5 20.8,19.6 3.2,19.6' },
    { tag: 'line', role: 'secondary', x1: 12, y1: 4.6, x2: 12, y2: 10.2, strokeDasharray: '2 1.8' },
    { tag: 'path', role: 'secondary', d: 'M8.5 19.6v-1.7M12 19.6v-1.7M15.5 19.6v-1.7' },
    { tag: 'polygon', role: 'primary', points: '12,3.5 20.8,19.6 3.2,19.6' },
    { tag: 'circle', role: 'primary', cx: 12, cy: 13.6, r: 3, fillOpacity: 0.14 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 13.6, r: 1.3 },
  ],

  // 14. GeometricFitting（几何拟合）：5 个离散采样实心点 + 穿过它们的光滑拟合主曲线与残差短线
  GeometricFitting: [
    { tag: 'path', role: 'tint', d: 'M4.8 17.2A13.6 13.6 0 0 1 19.2 6V17.2Z' },
    { tag: 'path', role: 'secondary', d: 'M3.7 16L5 16.3M7.9 12.9L6.8 12.2M9 7.9L9.8 8.9M14.2 8L13.8 6.7M18.2 4.7V6' },
    { tag: 'path', role: 'primary', d: 'M4.8 17.2A13.6 13.6 0 0 1 19.2 6' },
    { tag: 'circle', role: 'accent', cx: 3.7, cy: 16, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 7.9, cy: 12.9, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 9, cy: 7.9, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 14.2, cy: 8, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 18.2, cy: 4.7, r: 1.3 },
  ],

  // 15. GeometricTolerance（二维几何公差 GD&T）：工业双格公差框格（左格位置度靶心、右格双虚线公差带）
  GeometricTolerance: [
    { tag: 'path', role: 'tint', d: 'M4.4 6H12V18H4.4A1.4 1.4 0 0 1 3 16.6V7.4A1.4 1.4 0 0 1 4.4 6Z' },
    { tag: 'rect', role: 'tint', x: 13.5, y: 9, width: 6, height: 6 },
    { tag: 'path', role: 'secondary', d: 'M7.5 8.4V15.6M4.2 12H10.8' },
    { tag: 'path', role: 'secondary', d: 'M13.5 9H19.5M13.5 15H19.5', strokeDasharray: '2 1.6' },
    { tag: 'rect', role: 'primary', x: 3, y: 6, width: 18, height: 12, rx: 1.4 },
    { tag: 'line', role: 'primary', x1: 12, y1: 6, x2: 12, y2: 18 },
    { tag: 'circle', role: 'primary', cx: 7.5, cy: 12, r: 2.4 },
    { tag: 'line', role: 'primary', x1: 13.5, y1: 12, x2: 19.5, y2: 12 },
    { tag: 'circle', role: 'accent', cx: 7.5, cy: 12, r: 1 },
  ],

  // 16. MinEnclosingGeometry（最小外接几何体）：内部不规则多边形 + 紧贴最小外接圆虚线边框与 3 切点
  MinEnclosingGeometry: [
    { tag: 'polygon', role: 'tint', points: '8.5,4.6 16.8,8.2 19.7,14.8 11.6,17.6 4.9,16.1' },
    { tag: 'path', role: 'secondary', d: 'M10.4 12h3.2M12 10.4v3.2' },
    { tag: 'circle', role: 'primary', cx: 12, cy: 12, r: 8.2, strokeWidth: 1.45, strokeDasharray: '3 2.2' },
    { tag: 'polygon', role: 'primary', points: '8.5,4.6 16.8,8.2 19.7,14.8 11.6,17.6 4.9,16.1' },
    { tag: 'circle', role: 'accent', cx: 8.5, cy: 4.6, r: 1.4 },
    { tag: 'circle', role: 'accent', cx: 19.7, cy: 14.8, r: 1.4 },
    { tag: 'circle', role: 'accent', cx: 4.9, cy: 16.1, r: 1.4 },
  ],

  // 17. PhaseClosure（相位解缠绕）：底部锯齿折叠包裹相位虚线 + 上方连续单调上升解缠平滑曲线
  PhaseClosure: [
    { tag: 'path', role: 'tint', d: 'M3.5 17.5C6.5 16 7.5 14.2 9.2 13C11.2 11.6 12.8 10.2 14.8 8.6C16.8 7 18.2 5.8 20.5 4.2V15.5H9.2L3.5 19.5Z' },
    { tag: 'path', role: 'secondary', d: 'M3.5 20L9.2 15.5V20L14.8 15.5V20L20.5 15.5', strokeDasharray: '2 1.5' },
    { tag: 'line', role: 'secondary', x1: 14.8, y1: 15.5, x2: 14.8, y2: 9.8, strokeDasharray: '1.6 1.6' },
    { tag: 'path', role: 'primary', d: 'M3.5 17.5C6.5 16 7.5 14.2 9.2 13C11.2 11.6 12.8 10.2 14.8 8.6C16.8 7 18.2 5.8 20.5 4.2' },
    { tag: 'circle', role: 'accent', cx: 9.2, cy: 13, r: 1.2 },
    { tag: 'circle', role: 'accent', cx: 14.8, cy: 8.6, r: 1.2 },
    { tag: 'circle', role: 'accent', cx: 20.5, cy: 4.2, r: 1.3 },
  ],
};
