import type { OperatorIconMap } from './types';

/**
 * 标定与坐标（12）+ 3D 点云（6）共 18 个工业视觉算子双层线性 SVG 图标（viewBox 0 0 24 24）
 */
export const CALIBRATION_3D_ICONS: OperatorIconMap = {
  // ==================== 标定与坐标（12） ====================

  // 1. 相机标定：标准 3×3 棋盘格标定板（交错方格微填充）+ 右下角微型相机镜头准星
  CameraCalibration: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M3 3h4v4H3ZM11 3h4v4h-4ZM7 7h4v4H7ZM3 11h4v4H3Z',
      fillOpacity: 0.24,
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M11.8 15H4.2A1.2 1.2 0 0 1 3 13.8V4.2A1.2 1.2 0 0 1 4.2 3h9.6A1.2 1.2 0 0 1 15 4.2v7.6',
    },
    { tag: 'path', role: 'secondary', d: 'M7 3v12M11 3v9.2M3 7h12M3 11h9.2' },
    { tag: 'circle', role: 'primary', cx: 17, cy: 17, r: 3.8, fillOpacity: 0.16 },
    { tag: 'path', role: 'secondary', d: 'M17 12.2v1.8M17 20v1.8M12.2 17h1.8M20 17h1.8' },
    { tag: 'circle', role: 'accent', cx: 17, cy: 17, r: 1.2 },
  ],

  // 2. N 点标定：3×3 精密标定圆点阵（四角与中心突出实心）+ 对角映射参考线
  NPointCalibration: [
    { tag: 'rect', role: 'tint', x: 3.5, y: 3.5, width: 17, height: 17, rx: 2.2 },
    { tag: 'path', role: 'secondary', d: 'M5 5 19 19M19 5 5 19', strokeDasharray: '2.2 2' },
    { tag: 'path', role: 'secondary', d: 'M5 5h14v14H5Z', opacity: 0.35 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M10.5 5a1.5 1.5 0 1 0 3 0a1.5 1.5 0 1 0 -3 0M10.5 19a1.5 1.5 0 1 0 3 0a1.5 1.5 0 1 0 -3 0M3.5 12a1.5 1.5 0 1 0 3 0a1.5 1.5 0 1 0 -3 0M17.5 12a1.5 1.5 0 1 0 3 0a1.5 1.5 0 1 0 -3 0',
      fillOpacity: 0.14,
    },
    {
      tag: 'path',
      role: 'accent',
      d: 'M3.3 5a1.7 1.7 0 1 0 3.4 0a1.7 1.7 0 1 0 -3.4 0M17.3 5a1.7 1.7 0 1 0 3.4 0a1.7 1.7 0 1 0 -3.4 0M3.3 19a1.7 1.7 0 1 0 3.4 0a1.7 1.7 0 1 0 -3.4 0M17.3 19a1.7 1.7 0 1 0 3.4 0a1.7 1.7 0 1 0 -3.4 0',
    },
    { tag: 'circle', role: 'primary', cx: 12, cy: 12, r: 3.4, strokeWidth: 1.3 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 2 },
  ],

  // 3. 手眼标定：工业机械臂两段关节折臂（底座+关节圆+末端执行器）配合上方光学相机眼睛视锥
  HandEyeCalibration: [
    { tag: 'polygon', role: 'tint', points: '15.2,8.4 18.4,8.4 20.8,18.2 11.8,18.2' },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M15.2 8.4 11.8 18.2M18.4 8.4 20.8 18.2',
      strokeDasharray: '2 2',
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M12.2 6.2c1.8-2.3 7.4-2.3 9.2 0-1.8 2.3-7.4 2.3-9.2 0Z',
      fillOpacity: 0.14,
    },
    { tag: 'circle', role: 'accent', cx: 16.8, cy: 6.2, r: 1.35 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M3 20.5h7.6M4.8 20.5l1-2.4h2l1 2.4M6.8 16.4 5 10.2 11.4 12.8',
    },
    { tag: 'path', role: 'primary', d: 'M14.8 11.4 12.6 13l2.2 1.8' },
    { tag: 'circle', role: 'accent', cx: 5, cy: 10.2, r: 1.55 },
    { tag: 'circle', role: 'accent', cx: 6.8, cy: 16.8, r: 1.45 },
    { tag: 'circle', role: 'primary', cx: 12, cy: 13, r: 1.3, fillOpacity: 0.25 },
  ],

  // 4. 手眼标定验证：标定验证盾牌外框（微填充）+ 内部对勾与小坐标轴校验点
  HandEyeCalibrationValidator: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M12 3 19.5 5.8v5.5c0 4.6-3.1 7.9-7.5 9.7-4.4-1.8-7.5-5.1-7.5-9.7V5.8L12 3Z',
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M12 3 19.5 5.8v5.5c0 4.6-3.1 7.9-7.5 9.7-4.4-1.8-7.5-5.1-7.5-9.7V5.8L12 3Z',
    },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M8.5 8v6.8h7M7.4 9.2 8.5 8l1.1 1.2M14.3 13.7l1.2 1.1-1.2 1.1',
    },
    { tag: 'polyline', role: 'primary', points: '10.6,10.9 12.4,12.7 15.8,8.6' },
    { tag: 'circle', role: 'accent', cx: 8.5, cy: 14.8, r: 1.25 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 5.5, r: 0.9 },
  ],

  // 5. 鱼眼标定：圆形球面鱼眼视场（微填充）+ 内部强烈鼓包弯曲的经纬球面网格线
  FisheyeCalibration: [
    { tag: 'circle', role: 'tint', cx: 12, cy: 12, r: 8.5 },
    { tag: 'circle', role: 'primary', cx: 12, cy: 12, r: 8.5 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M12 3.5A5.4 8.5 0 0 0 12 20.5M12 3.5A5.4 8.5 0 0 1 12 20.5',
      strokeWidth: 1.4,
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M3.5 12A8.5 5.4 0 0 1 20.5 12M3.5 12A8.5 5.4 0 0 0 20.5 12',
      strokeWidth: 1.4,
    },
    { tag: 'path', role: 'secondary', d: 'M3.5 12h17M12 3.5v17', strokeDasharray: '2 2' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.5 },
  ],

  // 6. 鱼眼去畸变：左半边弯曲鱼眼弧格（虚线）→ 过渡展平为右半边笔直规整的方正网格
  FisheyeUndistort: [
    { tag: 'rect', role: 'tint', x: 12, y: 4, width: 8.5, height: 16 },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M12 4C4.2 4 3.5 8 3.5 12c0 4 0.7 8 8.5 8M12 4C7.6 5.6 7.4 8.8 7.4 12c0 3.2 0.2 6.4 4.6 8',
      strokeDasharray: '2 1.8',
    },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M4.1 8.8Q8 7.4 12 9.3M4.1 15.2Q8 16.6 12 14.7',
      strokeDasharray: '2 1.8',
    },
    { tag: 'path', role: 'primary', d: 'M12 4h8.5v16H12' },
    { tag: 'path', role: 'primary', d: 'M16.2 4v16M12 9.3h8.5M12 14.7h8.5', strokeWidth: 1.35 },
    { tag: 'line', role: 'primary', x1: 12, y1: 2.8, x2: 12, y2: 21.2 },
    { tag: 'polygon', role: 'accent', points: '10.5,10.4 14,12 10.5,13.6' },
  ],

  // 7. 双目标定：左右并排双目相机镜头圆环（微填充）+ 底部极线对齐虚线与前方交汇视锥点
  StereoCalibration: [
    { tag: 'polygon', role: 'tint', points: '7.2,11.8 16.8,11.8 12,19.2', fillOpacity: 0.14 },
    { tag: 'circle', role: 'primary', cx: 7.2, cy: 8.2, r: 3.6, fillOpacity: 0.16 },
    { tag: 'circle', role: 'primary', cx: 16.8, cy: 8.2, r: 3.6, fillOpacity: 0.16 },
    { tag: 'line', role: 'primary', x1: 10.8, y1: 8.2, x2: 13.2, y2: 8.2 },
    { tag: 'path', role: 'secondary', d: 'M7.8 11.7 12 19.2M16.2 11.7 12 19.2' },
    { tag: 'path', role: 'secondary', d: 'M3.5 15.6h17M5 19.2h14', strokeDasharray: '2 2' },
    { tag: 'circle', role: 'accent', cx: 7.2, cy: 8.2, r: 1.15 },
    { tag: 'circle', role: 'accent', cx: 16.8, cy: 8.2, r: 1.15 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 19.2, r: 1.55 },
  ],

  // 8. 畸变校正：外圈向外桶形弯曲的畸变虚线框 + 内部校正后笔直方正的微填充矩形框
  Undistort: [
    { tag: 'rect', role: 'tint', x: 6.8, y: 6.8, width: 10.4, height: 10.4, rx: 0.8 },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M4.8 4.8Q12 2.2 19.2 4.8Q21.8 12 19.2 19.2Q12 21.8 4.8 19.2Q2.2 12 4.8 4.8Z',
      strokeDasharray: '2.2 1.8',
    },
    { tag: 'rect', role: 'primary', x: 6.8, y: 6.8, width: 10.4, height: 10.4, rx: 0.8 },
    { tag: 'path', role: 'secondary', d: 'M12 6.8v10.4M6.8 12h10.4' },
    {
      tag: 'path',
      role: 'accent',
      d: 'M5.65 6.8a1.15 1.15 0 1 0 2.3 0a1.15 1.15 0 1 0 -2.3 0M16.05 6.8a1.15 1.15 0 1 0 2.3 0a1.15 1.15 0 1 0 -2.3 0M5.65 17.2a1.15 1.15 0 1 0 2.3 0a1.15 1.15 0 1 0 -2.3 0M16.05 17.2a1.15 1.15 0 1 0 2.3 0a1.15 1.15 0 1 0 -2.3 0',
    },
  ],

  // 9. 像素到物理坐标（单点）：左下/右上两套正交 XY 坐标系（一虚一实）+ 单点映射箭头
  CoordinateTransform: [
    { tag: 'rect', role: 'tint', x: 3.5, y: 13, width: 7.5, height: 7.5, fillOpacity: 0.14 },
    { tag: 'rect', role: 'tint', x: 12.5, y: 3.5, width: 8, height: 8, fillOpacity: 0.16 },
    { tag: 'path', role: 'secondary', d: 'M3.5 12.5v8h8', strokeDasharray: '2 1.8' },
    {
      tag: 'path',
      role: 'primary',
      d: 'M12.5 3.5v8h8M11.3 4.8 12.5 3.5l1.2 1.3M19.2 10.3l1.3 1.2-1.3 1.2',
    },
    { tag: 'circle', role: 'primary', cx: 7.2, cy: 16.8, r: 1.5, fillOpacity: 0.2 },
    { tag: 'path', role: 'primary', d: 'M7.5 14.8Q8.2 7.5 15.5 6.8M13.6 5.4l2.1 1.4-1.8 1.7' },
    { tag: 'circle', role: 'accent', cx: 17.8, cy: 6.8, r: 1.65 },
  ],

  // 10. 像素世界映射：左侧 2D 像素方格小块 → 箭头 → 右侧带经纬弧线的 3D 物理世界球
  PixelToWorldTransform: [
    { tag: 'rect', role: 'tint', x: 3, y: 3.5, width: 6.4, height: 6.4, rx: 0.9 },
    { tag: 'rect', role: 'primary', x: 3, y: 3.5, width: 6.4, height: 6.4, rx: 0.9 },
    { tag: 'path', role: 'secondary', d: 'M6.2 3.5v6.4M3 6.7h6.4' },
    { tag: 'rect', role: 'accent', x: 3.7, y: 4.2, width: 1.9, height: 1.9, rx: 0.3 },
    { tag: 'path', role: 'primary', d: 'M11.2 6.2c2.8 0 4.6 1 4.8 2.8m-1.6-1.4 1.6 1.6 1.5-1.7' },
    { tag: 'circle', role: 'tint', cx: 15.8, cy: 15.4, r: 5.4 },
    { tag: 'circle', role: 'primary', cx: 15.8, cy: 15.4, r: 5.4 },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M15.8 10a2.6 5.4 0 0 0 0 10.8M15.8 10a2.6 5.4 0 0 1 0 10.8M10.4 15.4h10.8',
    },
    { tag: 'circle', role: 'accent', cx: 15.8, cy: 15.4, r: 1.25 },
  ],

  // 11. 平移旋转标定：正交坐标轴上的微填充刚体矩形 + 平移直箭头与绕原点旋转圆弧箭头
  TranslationRotationCalibration: [
    { tag: 'rect', role: 'tint', x: 8.2, y: 10.2, width: 5.6, height: 5.6, rx: 1 },
    { tag: 'path', role: 'secondary', d: 'M5.5 4v14.5H20' },
    { tag: 'rect', role: 'primary', x: 8.2, y: 10.2, width: 5.6, height: 5.6, rx: 1 },
    { tag: 'path', role: 'primary', d: 'M15.2 13h5m-1.8-1.8 1.8 1.8-1.8 1.8' },
    { tag: 'path', role: 'primary', d: 'M9 5A9.5 9.5 0 0 1 17.4 8.6M15.1 8.6h2.4V6.2' },
    { tag: 'circle', role: 'accent', cx: 5.5, cy: 18.5, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 11, cy: 13, r: 1.15 },
  ],

  // 12. 标定加载：标定数据折叠文件外框（微填充）+ 内部微型 2×2 棋盘标识 + 向右导入箭头
  CalibrationLoader: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M8 4.5A1.5 1.5 0 0 1 9.5 3h6L20 7.5V19a1.5 1.5 0 0 1-1.5 1.5h-9A1.5 1.5 0 0 1 8 19V4.5Z',
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M8 10V4.5A1.5 1.5 0 0 1 9.5 3h6L20 7.5V19a1.5 1.5 0 0 1-1.5 1.5h-9A1.5 1.5 0 0 1 8 19v-2',
    },
    { tag: 'path', role: 'secondary', d: 'M15.5 3v4.5H20' },
    { tag: 'rect', role: 'secondary', x: 12, y: 10.7, width: 5.6, height: 5.6, rx: 0.4 },
    {
      tag: 'path',
      role: 'accent',
      d: 'M12 10.7h2.8v2.8H12ZM14.8 13.5h2.8v2.8h-2.8Z',
      fillOpacity: 0.85,
    },
    { tag: 'path', role: 'primary', d: 'M3.2 13.5h6.6M7.6 11.3l2.2 2.2-2.2 2.2' },
  ],

  // ==================== 3D 点云（6） ====================

  // 13. 体素下采样：等轴 2×2×2 体素小立方体堆叠（前中核心体素微填充高亮）
  VoxelDownsample: [
    {
      tag: 'polygon',
      role: 'tint',
      points: '12,3 19.8,7.5 19.8,16.5 12,21 4.2,16.5 4.2,7.5',
      fillOpacity: 0.1,
    },
    {
      tag: 'polygon',
      role: 'tint',
      points: '12,7.5 15.9,9.75 15.9,14.25 12,16.5 8.1,14.25 8.1,9.75',
      fillOpacity: 0.28,
    },
    { tag: 'polygon', role: 'primary', points: '12,3 19.8,7.5 19.8,16.5 12,21 4.2,16.5 4.2,7.5' },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M4.2 7.5 8.1 9.75M19.8 7.5 15.9 9.75M12 16.5V21M8.1 5.25 15.9 9.75M15.9 5.25 8.1 9.75M4.2 12 8.1 14.25M19.8 12 15.9 14.25M8.1 14.25v4.5M15.9 14.25v4.5',
    },
    {
      tag: 'polygon',
      role: 'primary',
      points: '12,7.5 15.9,9.75 15.9,14.25 12,16.5 8.1,14.25 8.1,9.75',
      strokeWidth: 1.55,
    },
    { tag: 'path', role: 'primary', d: 'M8.1 9.75 12 12l3.9-2.25M12 12v4.5', strokeWidth: 1.35 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.3 },
  ],

  // 14. 点云统计离群点去除（SOR）：左侧 6 个内点云团（微填充椭圆包络）+ 右上角被叉号剔除离群点
  StatisticalOutlierRemoval: [
    { tag: 'ellipse', role: 'tint', cx: 9.2, cy: 13.8, rx: 6.2, ry: 5.8 },
    { tag: 'ellipse', role: 'primary', cx: 9.2, cy: 13.8, rx: 6.2, ry: 5.8 },
    {
      tag: 'path',
      role: 'accent',
      d: 'M6.1 11a1.1 1.1 0 1 0 2.2 0a1.1 1.1 0 1 0 -2.2 0M10.1 11a1.1 1.1 0 1 0 2.2 0a1.1 1.1 0 1 0 -2.2 0M4.6 14a1.1 1.1 0 1 0 2.2 0a1.1 1.1 0 1 0 -2.2 0M8.1 13.8a1.1 1.1 0 1 0 2.2 0a1.1 1.1 0 1 0 -2.2 0M11.6 14a1.1 1.1 0 1 0 2.2 0a1.1 1.1 0 1 0 -2.2 0M8.1 17.1a1.1 1.1 0 1 0 2.2 0a1.1 1.1 0 1 0 -2.2 0',
    },
    {
      tag: 'line',
      role: 'secondary',
      x1: 13.8,
      y1: 9.8,
      x2: 16.2,
      y2: 7.8,
      strokeDasharray: '1.8 1.8',
    },
    { tag: 'circle', role: 'secondary', cx: 18.6, cy: 5.8, r: 1.35, fillOpacity: 0.3 },
    { tag: 'path', role: 'primary', d: 'M16.5 3.7 20.7 7.9M20.7 3.7 16.5 7.9' },
  ],

  // 15. RANSAC 平面分割：倾斜 3D 菱形拟合平面（微填充）+ 平面内点与上方 2 个离群外点
  RansacPlaneSegmentation: [
    {
      tag: 'polygon',
      role: 'tint',
      points: '3,15.5 10.5,10 21,13 13.5,18.5',
      fillOpacity: 0.2,
    },
    { tag: 'polygon', role: 'primary', points: '3,15.5 10.5,10 21,13 13.5,18.5' },
    { tag: 'path', role: 'secondary', d: 'M6.8 12.8 17.2 15.8M15.8 11.5 8.2 17', opacity: 0.42 },
    {
      tag: 'path',
      role: 'accent',
      d: 'M7.65 14.4a1.15 1.15 0 1 0 2.3 0a1.15 1.15 0 1 0 -2.3 0M11.05 12.6a1.15 1.15 0 1 0 2.3 0a1.15 1.15 0 1 0 -2.3 0M14.45 13.9a1.15 1.15 0 1 0 2.3 0a1.15 1.15 0 1 0 -2.3 0M11.05 16a1.15 1.15 0 1 0 2.3 0a1.15 1.15 0 1 0 -2.3 0',
    },
    { tag: 'path', role: 'secondary', d: 'M8 7.6v3.2M16.2 7v3.4', strokeDasharray: '1.6 1.6' },
    { tag: 'circle', role: 'primary', cx: 8, cy: 5.6, r: 1.45 },
    { tag: 'circle', role: 'primary', cx: 16.2, cy: 5, r: 1.45 },
  ],

  // 16. 欧氏聚类分割：三个相互保持距离的三维点云簇，各自被虚实微填充圆形包络圈分组框出
  EuclideanClusterExtraction: [
    {
      tag: 'polygon',
      role: 'secondary',
      points: '7.2,7.6 17,8.8 11.6,17',
      strokeDasharray: '2 2',
      opacity: 0.38,
    },
    { tag: 'circle', role: 'primary', cx: 7.2, cy: 7.6, r: 4, fillOpacity: 0.18 },
    {
      tag: 'circle',
      role: 'primary',
      cx: 17,
      cy: 8.8,
      r: 3.7,
      strokeDasharray: '2.4 1.8',
      fillOpacity: 0.14,
    },
    { tag: 'circle', role: 'primary', cx: 11.6, cy: 17, r: 3.9, fillOpacity: 0.16 },
    {
      tag: 'path',
      role: 'accent',
      d: 'M5.15 6.4a0.95 0.95 0 1 0 1.9 0a0.95 0.95 0 1 0 -1.9 0M7.65 7a0.95 0.95 0 1 0 1.9 0a0.95 0.95 0 1 0 -1.9 0M5.85 9a0.95 0.95 0 1 0 1.9 0a0.95 0.95 0 1 0 -1.9 0',
    },
    {
      tag: 'path',
      role: 'accent',
      d: 'M15.05 7.6a0.95 0.95 0 1 0 1.9 0a0.95 0.95 0 1 0 -1.9 0M17.35 8.4a0.95 0.95 0 1 0 1.9 0a0.95 0.95 0 1 0 -1.9 0M15.65 10.1a0.95 0.95 0 1 0 1.9 0a0.95 0.95 0 1 0 -1.9 0',
    },
    {
      tag: 'path',
      role: 'accent',
      d: 'M9.35 16a0.95 0.95 0 1 0 1.9 0a0.95 0.95 0 1 0 -1.9 0M12.05 16.2a0.95 0.95 0 1 0 1.9 0a0.95 0.95 0 1 0 -1.9 0M10.65 18.4a0.95 0.95 0 1 0 1.9 0a0.95 0.95 0 1 0 -1.9 0',
    },
  ],

  // 17. PPF 点对特征：三维空间两特征点（带法向量箭头）+ 距离虚线与夹角特征弧
  PPFEstimation: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M5.5 17.5L6.2 13A4.6 4.6 0 0 1 10 16.8ZM18.5 15.5L14.2 16.2A4.4 4.4 0 0 1 17.2 11.3Z',
      fillOpacity: 0.22,
    },
    {
      tag: 'line',
      role: 'secondary',
      x1: 5.5,
      y1: 17.5,
      x2: 18.5,
      y2: 15.5,
      strokeDasharray: '2.2 1.8',
    },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M6.2 13A4.6 4.6 0 0 1 10 16.8M14.2 16.2A4.4 4.4 0 0 1 17.2 11.3',
      opacity: 0.85,
    },
    { tag: 'path', role: 'primary', d: 'M5.5 17.5 7.2 6.2M5 8.2 7.2 6.2l1.6 2.4' },
    { tag: 'path', role: 'primary', d: 'M18.5 15.5 15.2 5.2M14 7.7 15.2 5.2l2.4 1.6' },
    { tag: 'circle', role: 'accent', cx: 5.5, cy: 17.5, r: 1.8 },
    { tag: 'circle', role: 'accent', cx: 18.5, cy: 15.5, r: 1.8 },
  ],

  // 18. PPF 点云粗匹配：两组叠加对齐的 3D 点云骨架（模型虚线对齐场景实线微填充）+ 居中锁定对勾
  PPFMatch: [
    { tag: 'polygon', role: 'tint', points: '12,3.6 20.2,18.4 3.8,18.4' },
    {
      tag: 'polygon',
      role: 'secondary',
      points: '9.4,4.1 20.6,15.6 5.8,19.6',
      strokeDasharray: '2.2 1.8',
    },
    { tag: 'polygon', role: 'primary', points: '12,3.6 20.2,18.4 3.8,18.4' },
    { tag: 'polyline', role: 'primary', points: '9.6,13.3 11.5,15.2 14.7,11.6' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 3.6, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 20.2, cy: 18.4, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 3.8, cy: 18.4, r: 1.35 },
  ],

  // 19. 手眼坐标变换：光学像素坐标方框（微填充）经映射弧指向机械臂基座坐标系
  HandEyeTransform: [
    { tag: 'rect', role: 'tint', x: 3.2, y: 4.2, width: 7.4, height: 7.4, rx: 1.8 },
    { tag: 'path', role: 'secondary', d: 'M6.9 4.2v7.4M3.2 7.9h7.4', strokeDasharray: '1.6 1.6' },
    { tag: 'path', role: 'primary', d: 'M12.4 7.2c3.2 0 5.4 1.6 6.2 4.6m-2.1-.6 2.1.8.8-2.1' },
    { tag: 'path', role: 'primary', d: 'M14 14.2v6.6h6.6m-7.9-5.3 1.3-1.3 1.3 1.3m4 4 1.3 1.3-1.3 1.3' },
    { tag: 'circle', role: 'accent', cx: 6.9, cy: 7.9, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 14, cy: 20.8, r: 1.25 },
  ],

  // 20. 姿态表示转换：正交双旋转球面轨道（中心微填充）与三轴矢量化转换指示
  PoseConvert: [
    { tag: 'circle', role: 'tint', cx: 12, cy: 12, r: 6.4, fillOpacity: 0.16 },
    { tag: 'ellipse', role: 'secondary', cx: 12, cy: 12, rx: 8.6, ry: 3.2 },
    { tag: 'ellipse', role: 'primary', cx: 12, cy: 12, rx: 3.2, ry: 8.6 },
    { tag: 'path', role: 'primary', d: 'M12 12V6.2m-1.4 1.6L12 6.2l1.4 1.6M12 12l4.8 2.8m-2.2.2 2.2-.2-.6-2.1' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 18.2, cy: 7.2, r: 1.15 },
  ],
};
