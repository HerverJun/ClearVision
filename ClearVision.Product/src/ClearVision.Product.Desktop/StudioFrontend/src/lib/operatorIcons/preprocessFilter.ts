import type { OperatorIconMap } from './types';

/**
 * 采集 + 图像预处理（滤波增强与频域）双层线性 SVG 图标集（共 13 个算子）
 * 画布：viewBox="0 0 24 24"，所有几何坐标严格落在 [2, 22] 安全区内。
 */
export const PREPROCESS_FILTER_ICONS: OperatorIconMap = {
  // 1. 图像采集：工业方体相机机身 + 凸出光学镜头环 + 左上指示灯与右侧输入帧流线
  ImageAcquisition: [
    { tag: 'rect', role: 'tint', x: 3, y: 6, width: 10, height: 12, rx: 1.8, fillOpacity: 0.14 },
    { tag: 'rect', role: 'primary', x: 3, y: 6, width: 10, height: 12, rx: 1.8 },
    { tag: 'path', role: 'primary', d: 'M13 8.5h2.2l1.8-1.3v9.6l-1.8-1.3H13Z', fillOpacity: 0.2 },
    { tag: 'line', role: 'secondary', x1: 5.4, y1: 14.5, x2: 10.4, y2: 14.5 },
    { tag: 'path', role: 'secondary', d: 'M19.2 8.5h2.3M19 12h2.5M19.2 15.5h2.3' },
    { tag: 'circle', role: 'accent', cx: 5.6, cy: 8.6, r: 1.05 },
  ],

  // 2. 滤波/高斯平滑：平滑钟形高斯曲线 + 底部坐标基线 + 峰值顶点锚点
  Filtering: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M3.5 18.5C7.2 18.5 8.5 5.5 12 5.5C15.5 5.5 16.8 18.5 20.5 18.5Z',
      fillOpacity: 0.18,
    },
    { tag: 'line', role: 'secondary', x1: 3, y1: 18.5, x2: 21, y2: 18.5 },
    { tag: 'line', role: 'secondary', x1: 12, y1: 7.6, x2: 12, y2: 18.5, strokeDasharray: '2 2' },
    {
      tag: 'path',
      role: 'primary',
      d: 'M3.5 18.5C7.2 18.5 8.5 5.5 12 5.5C15.5 5.5 16.8 18.5 20.5 18.5',
    },
    { tag: 'circle', role: 'accent', cx: 12, cy: 5.5, r: 1.45 },
  ],

  // 3. 均值滤波/方框核：3×3 卷积方框矩阵网格 + 中心高亮像素格
  MeanFilter: [
    { tag: 'rect', role: 'tint', x: 3, y: 3, width: 18, height: 18, rx: 1.8, fillOpacity: 0.14 },
    { tag: 'path', role: 'secondary', d: 'M9 3v18M15 3v18M3 9h18M3 15h18' },
    { tag: 'rect', role: 'primary', x: 3, y: 3, width: 18, height: 18, rx: 1.8 },
    { tag: 'rect', role: 'primary', x: 9, y: 9, width: 6, height: 6, fillOpacity: 0.22 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1 },
  ],

  // 4. 中值滤波/去椒盐：左上/右下弱化椒盐噪点 + 中间稳健平直中值保护横带
  MedianBlur: [
    { tag: 'rect', role: 'tint', x: 3, y: 9.2, width: 18, height: 5.6, rx: 1.4, fillOpacity: 0.18 },
    { tag: 'path', role: 'secondary', d: 'M3 9.2h18M3 14.8h18' },
    { tag: 'line', role: 'primary', x1: 3, y1: 12, x2: 21, y2: 12 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.3 },
    { tag: 'circle', role: 'secondary', cx: 6.5, cy: 4.5, r: 1.45 },
    { tag: 'line', role: 'secondary', x1: 6.5, y1: 6.2, x2: 6.5, y2: 9.2, strokeDasharray: '1.6 1.4' },
    { tag: 'circle', role: 'accent', cx: 17.5, cy: 19.5, r: 1.35, opacity: 0.45 },
    { tag: 'line', role: 'secondary', x1: 17.5, y1: 14.8, x2: 17.5, y2: 17.8, strokeDasharray: '1.6 1.4' },
  ],

  // 5. 双边滤波/保边平滑：左右平滑阶梯高/低平台 + 中间锐利垂直阶跃保边
  BilateralFilter: [
    { tag: 'path', role: 'tint', d: 'M3 6.5H12V14.5H21V19.5H3Z', fillOpacity: 0.16 },
    { tag: 'line', role: 'secondary', x1: 3, y1: 19.5, x2: 21, y2: 19.5 },
    { tag: 'line', role: 'secondary', x1: 12, y1: 3.5, x2: 12, y2: 19.5, strokeDasharray: '2 2' },
    { tag: 'path', role: 'secondary', d: 'M5 10.5h4.5M14.5 17h4.5' },
    { tag: 'path', role: 'primary', d: 'M3 6.5H12M12 14.5H21' },
    { tag: 'line', role: 'primary', x1: 12, y1: 6.5, x2: 12, y2: 14.5, strokeWidth: 2.1 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 6.5, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 14.5, r: 1.3 },
  ],

  // 6. 拉普拉斯锐化：锐利向上尖峰三角棱锥（左半明暗微填充对比）+ 底部对比增强基准线
  LaplacianSharpen: [
    { tag: 'polygon', role: 'tint', points: '12,4.5 4.2,17.5 12,17.5', fillOpacity: 0.22 },
    { tag: 'line', role: 'secondary', x1: 12, y1: 4.5, x2: 12, y2: 17.5 },
    { tag: 'polygon', role: 'primary', points: '12,4.5 19.8,17.5 4.2,17.5' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 4.5, r: 1.15 },
    { tag: 'line', role: 'secondary', x1: 3, y1: 20, x2: 21, y2: 20 },
    { tag: 'line', role: 'primary', x1: 3, y1: 20, x2: 12, y2: 20, strokeWidth: 1.5 },
  ],

  // 7. 直方图均衡化：底部坐标轴 + 5 根递增铺开直方柱 + 上方平缓累积分布趋势线
  HistogramEqualization: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M3.3 15.5h2.6v4H3.3ZM7 13.5h2.6v6H7ZM10.7 11.5h2.6v8h-2.6ZM14.4 9.5h2.6v10h-2.6ZM18.1 7.5h2.6v12h-2.6Z',
      fillOpacity: 0.2,
    },
    { tag: 'line', role: 'secondary', x1: 3, y1: 19.5, x2: 21, y2: 19.5 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M4.6 19.5V15.5M8.3 19.5V13.5M12 19.5V11.5M15.7 19.5V9.5M19.4 19.5V7.5',
    },
    { tag: 'path', role: 'primary', d: 'M3.8 13.2C8.5 11.5 14.5 7.2 20.2 4.8' },
    { tag: 'circle', role: 'accent', cx: 3.8, cy: 13.2, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 20.2, cy: 4.8, r: 1.25 },
  ],

  // 8. CLAHE 局部对比度增强：2×2 分块局部区域框 + 顶部水平限幅虚线（Clip Limit）+ 局部小直方柱
  ClaheEnhancement: [
    { tag: 'rect', role: 'tint', x: 3.5, y: 7.5, width: 17, height: 13, rx: 1.6, fillOpacity: 0.16 },
    { tag: 'path', role: 'secondary', d: 'M12 7.5v13M3.5 14h17' },
    { tag: 'rect', role: 'primary', x: 3.5, y: 7.5, width: 17, height: 13, rx: 1.6 },
    { tag: 'path', role: 'primary', d: 'M6.3 14v-2.8M9.1 14V9.6M14.9 20.5v-4.4M17.7 20.5v-2.8' },
    { tag: 'line', role: 'secondary', x1: 3.5, y1: 4.5, x2: 20.5, y2: 4.5, strokeDasharray: '2.4 2' },
    { tag: 'circle', role: 'accent', cx: 3.8, cy: 4.5, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 20.2, cy: 4.5, r: 1.05 },
  ],

  // 9. 图像归一化：上下左右 [0, 1] 范围限定虚线轨道 + 居中撑满区间的斜坡映射曲线 + 双端锚点
  ImageNormalize: [
    { tag: 'polygon', role: 'tint', points: '5.5,19.5 18.5,4.5 18.5,19.5', fillOpacity: 0.16 },
    { tag: 'path', role: 'secondary', d: 'M3 4.5h18M3 19.5h18', strokeDasharray: '2.4 2' },
    { tag: 'path', role: 'secondary', d: 'M5.5 4.5v15M18.5 4.5v15', strokeDasharray: '2.4 2' },
    { tag: 'path', role: 'primary', d: 'M3 19.5h2.5l13-15H21' },
    { tag: 'circle', role: 'accent', cx: 5.5, cy: 19.5, r: 1.4 },
    { tag: 'circle', role: 'accent', cx: 18.5, cy: 4.5, r: 1.4 },
  ],

  // 10. 光照校正/平场：上方弯曲弧形不均照度波面 + 向下校正短箭头 + 下方拉平的均匀平场带
  ShadingCorrection: [
    { tag: 'path', role: 'secondary', d: 'M3.5 8Q12 2.2 20.5 8', strokeDasharray: '2.4 2' },
    { tag: 'path', role: 'primary', d: 'M12 7.6v4.8m-2.2-2.2 2.2 2.2 2.2-2.2' },
    { tag: 'rect', role: 'tint', x: 3.5, y: 14.8, width: 17, height: 5.4, rx: 1.5, fillOpacity: 0.18 },
    { tag: 'rect', role: 'primary', x: 3.5, y: 14.8, width: 17, height: 5.4, rx: 1.5 },
    { tag: 'circle', role: 'accent', cx: 7.5, cy: 17.5, r: 0.95 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 17.5, r: 0.95 },
    { tag: 'circle', role: 'accent', cx: 16.5, cy: 17.5, r: 0.95 },
  ],

  // 11. 傅里叶变换 FFT：上半连续正弦时域波形 -> 向下箭头 -> 下半离散频谱尖峰与基座
  FFT1D: [
    { tag: 'path', role: 'secondary', d: 'M3.5 6C5.8 2.4 9.7 2.4 12 6C14.3 9.6 18.2 9.6 20.5 6' },
    { tag: 'path', role: 'secondary', d: 'M12 8.6v4.2m-2-2 2 2 2-2' },
    {
      tag: 'polygon',
      role: 'tint',
      points: '3.5,20.2 5.2,18 8.6,14.5 12,17.2 15.4,14.5 18.8,18 20.5,20.2',
      fillOpacity: 0.18,
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M3.5 20.2h17M5.2 20.2V18M8.6 20.2v-5.7M12 20.2v-3M15.4 20.2v-5.7M18.8 20.2V18',
    },
    { tag: 'circle', role: 'accent', cx: 8.6, cy: 14.5, r: 1.15 },
    { tag: 'circle', role: 'accent', cx: 15.4, cy: 14.5, r: 1.15 },
  ],

  // 12. 逆傅里叶变换 IFFT：上半离散频谱竖线 -> 向下箭头 -> 下半重建出的完整平滑正弦波
  InverseFFT1D: [
    {
      tag: 'path',
      role: 'secondary',
      d: 'M3.5 8.4h17M5.2 8.4v-2M8.6 8.4V3.5M12 8.4V6.2M15.4 8.4V3.5M18.8 8.4v-2',
    },
    { tag: 'path', role: 'secondary', d: 'M12 10.4v3.4m-2-2 2 2 2-2' },
    {
      tag: 'path',
      role: 'tint',
      d: 'M3.5 17.5C5.8 13.8 9.7 13.8 12 17.5C14.3 21.2 18.2 21.2 20.5 17.5Z',
      fillOpacity: 0.18,
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M3.5 17.5C5.8 13.8 9.7 13.8 12 17.5C14.3 21.2 18.2 21.2 20.5 17.5',
    },
    { tag: 'circle', role: 'accent', cx: 7.75, cy: 14.7, r: 1.15 },
    { tag: 'circle', role: 'accent', cx: 16.25, cy: 20.3, r: 1.15 },
  ],

  // 13. 频域滤波/带通：梯形带通滤波窗口 + 窗内通过谱线 + 两侧被虚线抑制的高低频阻带竖线
  FrequencyFilter: [
    { tag: 'polygon', role: 'tint', points: '6.6,19.2 9,6.2 15,6.2 17.4,19.2', fillOpacity: 0.18 },
    { tag: 'path', role: 'secondary', d: 'M4.2 9.2v10M19.8 9.2v10', strokeDasharray: '2.2 2' },
    { tag: 'line', role: 'secondary', x1: 3, y1: 19.2, x2: 21, y2: 19.2 },
    { tag: 'path', role: 'primary', d: 'M3 19.2h3.6L9 6.2h6l2.4 13H21' },
    { tag: 'line', role: 'primary', x1: 12, y1: 9.2, x2: 12, y2: 19.2 },
    { tag: 'circle', role: 'accent', cx: 9, cy: 6.2, r: 1.15 },
    { tag: 'circle', role: 'accent', cx: 15, cy: 6.2, r: 1.15 },
  ],
};
