export type SvgPrimitiveTag =
  | 'path'
  | 'circle'
  | 'rect'
  | 'line'
  | 'polyline'
  | 'polygon'
  | 'ellipse';

/**
 * 双层线性（Duotone-Line）工业视觉 SVG 图层角色：
 * - tint:      底层主题微填充（fill="currentColor", fill-opacity=0.16, stroke="none"）
 * - secondary: 精密辅助参考线/标尺/网格/虚线（stroke="currentColor", stroke-width=1.3, opacity=0.58）
 * - primary:   主视觉轮廓（stroke="currentColor", stroke-width=1.65，可选 fillOpacity 附带柔和微填充）
 * - accent:    精微实心锚点/极值点/关键指示点（fill="currentColor", stroke="none"）
 */
export type SvgLayerRole = 'tint' | 'secondary' | 'primary' | 'accent';

export interface SvgPrimitive {
  tag: SvgPrimitiveTag;
  role?: SvgLayerRole;
  d?: string;
  cx?: number;
  cy?: number;
  r?: number;
  rx?: number;
  ry?: number;
  x?: number;
  y?: number;
  width?: number;
  height?: number;
  x1?: number;
  y1?: number;
  x2?: number;
  y2?: number;
  points?: string;
  strokeWidth?: number;
  strokeDasharray?: string;
  opacity?: number;
  fillOpacity?: number;
  transform?: string;
}

export type OperatorSvgIconDef = readonly SvgPrimitive[];
export type OperatorIconMap = Readonly<Record<string, OperatorSvgIconDef>>;

/**
 * 将单个图元转换为 Vue 渲染属性（统一控制双层线性笔触、透明度与填充层次）。
 */
export function resolveSvgPrimitiveAttrs(el: SvgPrimitive): Record<string, string | number> {
  const role: SvgLayerRole = el.role ?? 'primary';
  const attrs: Record<string, string | number> = {};

  if (el.d !== undefined) attrs.d = el.d;
  if (el.cx !== undefined) attrs.cx = el.cx;
  if (el.cy !== undefined) attrs.cy = el.cy;
  if (el.r !== undefined) attrs.r = el.r;
  if (el.rx !== undefined) attrs.rx = el.rx;
  if (el.ry !== undefined) attrs.ry = el.ry;
  if (el.x !== undefined) attrs.x = el.x;
  if (el.y !== undefined) attrs.y = el.y;
  if (el.width !== undefined) attrs.width = el.width;
  if (el.height !== undefined) attrs.height = el.height;
  if (el.x1 !== undefined) attrs.x1 = el.x1;
  if (el.y1 !== undefined) attrs.y1 = el.y1;
  if (el.x2 !== undefined) attrs.x2 = el.x2;
  if (el.y2 !== undefined) attrs.y2 = el.y2;
  if (el.points !== undefined) attrs.points = el.points;
  if (el.transform !== undefined) attrs.transform = el.transform;

  if (role === 'tint') {
    attrs.fill = 'currentColor';
    attrs['fill-opacity'] = el.fillOpacity ?? 0.16;
    attrs.stroke = 'none';
    if (el.opacity !== undefined) attrs.opacity = el.opacity;
    return attrs;
  }

  if (role === 'accent') {
    attrs.fill = 'currentColor';
    attrs.stroke = 'none';
    if (el.opacity !== undefined) attrs.opacity = el.opacity;
    if (el.fillOpacity !== undefined) attrs['fill-opacity'] = el.fillOpacity;
    return attrs;
  }

  if (role === 'secondary') {
    attrs.fill = el.fillOpacity !== undefined ? 'currentColor' : 'none';
    if (el.fillOpacity !== undefined) attrs['fill-opacity'] = el.fillOpacity;
    attrs.stroke = 'currentColor';
    attrs['stroke-width'] = el.strokeWidth ?? 1.3;
    attrs.opacity = el.opacity ?? 0.58;
    if (el.strokeDasharray !== undefined) attrs['stroke-dasharray'] = el.strokeDasharray;
    return attrs;
  }

  // primary
  attrs.fill = el.fillOpacity !== undefined ? 'currentColor' : 'none';
  if (el.fillOpacity !== undefined) attrs['fill-opacity'] = el.fillOpacity;
  attrs.stroke = 'currentColor';
  attrs['stroke-width'] = el.strokeWidth ?? 1.65;
  if (el.opacity !== undefined) attrs.opacity = el.opacity;
  if (el.strokeDasharray !== undefined) attrs['stroke-dasharray'] = el.strokeDasharray;
  return attrs;
}
