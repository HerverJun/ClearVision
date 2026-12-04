export const OPERATOR_DRAG_MIME = 'application/x-clearvision-operator';

export interface CanvasDropWorldPoint {
  x: number;
  y: number;
}

/**
 * 将浏览器视口坐标 (clientX, clientY) 逆变换为 FlowCanvas 世界坐标。
 * 对应 FlowCanvas.getNodeScreenRect(): screenX = (worldX - offset.x) * scale
 */
export function screenClientPointToWorld(
  clientX: number,
  clientY: number,
  canvasRect: { left: number; top: number },
  offset: { x: number; y: number },
  scale: number,
  nodeHalfSize: { width?: number; height?: number } = {}
): CanvasDropWorldPoint {
  const safeScale = Number.isFinite(scale) && scale > 0 ? scale : 1;
  const halfW = nodeHalfSize.width ?? 0;
  const halfH = nodeHalfSize.height ?? 0;
  const x = offset.x + (clientX - canvasRect.left) / safeScale - halfW;
  const y = offset.y + (clientY - canvasRect.top) / safeScale - halfH;
  return {
    x: Math.round(x),
    y: Math.round(y),
  };
}
