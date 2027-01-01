import type { OperatorIconMap } from './types';

/**
 * 流程控制（8）+ 通信（7）+ 输出与辅助（5）共 20 个算子双层线性 SVG 图标（viewBox 0 0 24 24）
 */
export const CONTROL_COMM_OUTPUT_ICONS: OperatorIconMap = {
  // =========================================================================
  // 流程控制（8）
  // =========================================================================

  // 1. 条件分支：顶部判断菱形 + 左 True 实线/对勾与右 False 虚线/短横
  ConditionalBranch: [
    { tag: 'polygon', role: 'tint', points: '12,3 16,6.8 12,10.6 8,6.8' },
    { tag: 'polygon', role: 'primary', points: '12,3 16,6.8 12,10.6 8,6.8' },
    { tag: 'path', role: 'primary', d: 'M8 6.8H6.9a1.4 1.4 0 0 0-1.4 1.4v5.6' },
    { tag: 'path', role: 'primary', d: 'M3.4 18.2l1.8 1.9 3.6-3.7' },
    { tag: 'path', role: 'secondary', d: 'M16 6.8h1.1a1.4 1.4 0 0 1 1.4 1.4v6.8', strokeDasharray: '2 2' },
    { tag: 'line', role: 'secondary', x1: 15.5, y1: 18.3, x2: 20.6, y2: 18.3, strokeWidth: 1.65, opacity: 0.72 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 6.8, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 5.5, cy: 13.8, r: 1.15 },
  ],

  // 2. 循环计数器：顺时针循环箭头环 + 中心微填充计数徽章圆与刻度指针
  CycleCounter: [
    { tag: 'circle', role: 'tint', cx: 12, cy: 12, r: 4.8, fillOpacity: 0.18 },
    { tag: 'circle', role: 'secondary', cx: 12, cy: 12, r: 4.8 },
    { tag: 'path', role: 'secondary', d: 'M12 7.3v1.4M12 15.3v1.4' },
    { tag: 'path', role: 'primary', d: 'M19.1 16.1A8.2 8.2 0 1 1 18.8 7.4' },
    { tag: 'path', role: 'primary', d: 'M19.4 4.3 18.8 7.4l-3.1-.3' },
    { tag: 'line', role: 'primary', x1: 12, y1: 12, x2: 14.6, y2: 9.7 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.25 },
  ],

  // 3. 延时：上下三角沙漏玻璃腔 + 下半部堆积沙粒微填充 + 中心细流点
  Delay: [
    { tag: 'polygon', role: 'tint', points: '8.6,7.5 15.4,7.5 12,11.4', fillOpacity: 0.12 },
    { tag: 'polygon', role: 'tint', points: '12,15.5 16.6,20.3 7.4,20.3', fillOpacity: 0.24 },
    { tag: 'line', role: 'secondary', x1: 8.6, y1: 7.5, x2: 15.4, y2: 7.5 },
    { tag: 'polyline', role: 'secondary', points: '8.2,19.8 12,16.2 15.8,19.8' },
    { tag: 'path', role: 'primary', d: 'M5.5 3.5h13M5.5 20.5h13' },
    { tag: 'path', role: 'primary', d: 'M7 3.5v2.2c0 2.5 2.4 4.7 5 6.3-2.6 1.6-5 3.8-5 6.3v2.2' },
    { tag: 'path', role: 'primary', d: 'M17 3.5v2.2c0 2.5-2.4 4.7-5 6.3 2.6 1.6 5 3.8 5 6.3v2.2' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 14, r: 1.05 },
  ],

  // 4. ForEach 循环：首尾相接双圆角矩形循环箭头 + 内部 3 个依次排列元素点
  ForEach: [
    { tag: 'rect', role: 'tint', x: 5.5, y: 9.2, width: 13, height: 5.6, rx: 2.8 },
    { tag: 'line', role: 'secondary', x1: 7.6, y1: 12, x2: 16.4, y2: 12, strokeDasharray: '1.8 1.8' },
    { tag: 'path', role: 'primary', d: 'M3.5 11.2V8.5a3 3 0 0 1 3-3h12.2' },
    { tag: 'path', role: 'primary', d: 'M16.4 3.4 18.8 5.5l-2.4 2.1' },
    { tag: 'path', role: 'primary', d: 'M20.5 12.8v2.7a3 3 0 0 1-3 3H5.3' },
    { tag: 'path', role: 'primary', d: 'M7.6 16.4 5.2 18.5l2.4 2.1' },
    { tag: 'circle', role: 'accent', cx: 7.6, cy: 12, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 16.4, cy: 12, r: 1.3 },
  ],

  // 5. 帧变化触发：后帧虚线方框 + 前帧微填充方框 + 右下角瞬间触发闪电
  FrameChangeTrigger: [
    { tag: 'rect', role: 'tint', x: 7.5, y: 7.5, width: 12, height: 10.5, rx: 1.8 },
    { tag: 'rect', role: 'secondary', x: 3.5, y: 3.5, width: 11.5, height: 10.5, rx: 1.8, strokeDasharray: '2.4 2' },
    { tag: 'polyline', role: 'secondary', points: '9.5,15.5 11.6,13.2 13.4,14.6' },
    { tag: 'path', role: 'primary', d: 'M19.5 11V9.3a1.8 1.8 0 0 0-1.8-1.8H9.3a1.8 1.8 0 0 0-1.8 1.8v6.9a1.8 1.8 0 0 0 1.8 1.8h4' },
    { tag: 'polyline', role: 'primary', points: '20.2,12 16.5,16.4 19.5,16.4 17.4,20.8' },
    { tag: 'circle', role: 'accent', cx: 11.2, cy: 10.5, r: 1 },
  ],

  // 6. 结果判定：工业判定徽章盾牌（微填充）+ OK 对勾 + 底部判定横栏
  ResultJudgment: [
    { tag: 'path', role: 'tint', d: 'M12 3 18.5 5.2v4.9c0 3.5-2.7 5.7-6.5 7.1-3.8-1.4-6.5-3.6-6.5-7.1V5.2L12 3Z' },
    { tag: 'path', role: 'primary', d: 'M12 3 18.5 5.2v4.9c0 3.5-2.7 5.7-6.5 7.1-3.8-1.4-6.5-3.6-6.5-7.1V5.2L12 3Z' },
    { tag: 'polyline', role: 'primary', points: '8.8,10.3 11,12.5 15.4,8' },
    { tag: 'path', role: 'secondary', d: 'M5.5 20.4h4M14.5 20.4h4' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 20.4, r: 1.25 },
  ],

  // 7. 触发模块：陡峭方波上升沿脉冲 + 向上脉冲箭 + 高亮触发点与微填充
  TriggerModule: [
    { tag: 'rect', role: 'tint', x: 10.5, y: 6.5, width: 10, height: 10.7 },
    { tag: 'line', role: 'secondary', x1: 3.5, y1: 6.5, x2: 8.2, y2: 6.5, strokeDasharray: '2 2' },
    { tag: 'line', role: 'secondary', x1: 3.5, y1: 19.8, x2: 20.5, y2: 19.8 },
    { tag: 'polyline', role: 'primary', points: '3.5,17.2 10.5,17.2 10.5,6.5 20.5,6.5' },
    { tag: 'polyline', role: 'primary', points: '8.1,12.5 10.5,9.8 12.9,12.5' },
    { tag: 'circle', role: 'accent', cx: 10.5, cy: 6.5, r: 1.5 },
  ],

  // 8. Try 分支透传：左侧保护护盾（微填充）+ 安全透传直箭头 + 右下备用旁路虚线弧
  TryCatch: [
    { tag: 'path', role: 'tint', d: 'M9.6 3.5 15.4 5.7v4.8c0 3.6-2.4 6.2-5.8 7.8-3.4-1.6-5.8-4.2-5.8-7.8V5.7L9.6 3.5Z' },
    { tag: 'path', role: 'primary', d: 'M9.6 3.5 15.4 5.7v4.8c0 3.6-2.4 6.2-5.8 7.8-3.4-1.6-5.8-4.2-5.8-7.8V5.7L9.6 3.5Z' },
    { tag: 'path', role: 'secondary', d: 'M11.5 10.5c0 4.6 3.2 7.8 8.3 7.8', strokeDasharray: '2.2 2' },
    { tag: 'path', role: 'primary', d: 'M6.6 10.5h13.7m-2.7-2.6 2.7 2.6-2.7 2.6' },
    { tag: 'circle', role: 'accent', cx: 19.8, cy: 18.3, r: 1.2 },
    { tag: 'circle', role: 'accent', cx: 6.6, cy: 10.5, r: 1.05 },
  ],

  // =========================================================================
  // 通信（7）
  // =========================================================================

  // 9. HTTP 请求：极简地球仪网格圆（微填充）+ 右上/左下穿过地球的双向 API 箭头
  HttpRequest: [
    { tag: 'circle', role: 'tint', cx: 12, cy: 12, r: 7.2 },
    { tag: 'ellipse', role: 'secondary', cx: 12, cy: 12, rx: 3.3, ry: 7.2 },
    { tag: 'line', role: 'secondary', x1: 4.8, y1: 12, x2: 19.2, y2: 12 },
    { tag: 'circle', role: 'primary', cx: 12, cy: 12, r: 7.2 },
    { tag: 'path', role: 'primary', d: 'M14.2 9.8 20.6 3.4M17.2 3.4h3.4v3.4' },
    { tag: 'path', role: 'primary', d: 'M9.8 14.2 3.4 20.6M6.8 20.6H3.4v-3.4' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 1.15 },
  ],

  // 10. TCP 通信：双端 Socket 节点圆 + 顶部右向 SYN / 底部左向 ACK 握手双箭头
  TcpCommunication: [
    { tag: 'rect', role: 'tint', x: 7.4, y: 7.4, width: 9.2, height: 9.2, rx: 1.8 },
    { tag: 'line', role: 'secondary', x1: 8.8, y1: 12, x2: 15.2, y2: 12, strokeDasharray: '2 1.8' },
    { tag: 'circle', role: 'primary', cx: 5.8, cy: 12, r: 2.8, fillOpacity: 0.14 },
    { tag: 'circle', role: 'primary', cx: 18.2, cy: 12, r: 2.8, fillOpacity: 0.14 },
    { tag: 'path', role: 'primary', d: 'M7 6.2h10.2m-2.4-2.3 2.4 2.3-2.4 2.3' },
    { tag: 'path', role: 'primary', d: 'M17 17.8H6.8m2.4-2.3-2.4 2.3 2.4 2.3' },
    { tag: 'circle', role: 'accent', cx: 5.8, cy: 12, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 18.2, cy: 12, r: 1.05 },
  ],

  // 11. 串口通信（RS-232/485）：工业经典 DB9 梯形接插件外框 + 上 3 下 2 实心插针点
  SerialCommunication: [
    { tag: 'path', role: 'tint', d: 'M5.4 6.2h13.2a2 2 0 0 1 1.9 2.4l-1.4 7.4a2.2 2.2 0 0 1-2.1 1.8H7a2.2 2.2 0 0 1-2.1-1.8L3.5 8.6a2 2 0 0 1 1.9-2.4Z' },
    { tag: 'path', role: 'primary', d: 'M5.4 6.2h13.2a2 2 0 0 1 1.9 2.4l-1.4 7.4a2.2 2.2 0 0 1-2.1 1.8H7a2.2 2.2 0 0 1-2.1-1.8L3.5 8.6a2 2 0 0 1 1.9-2.4Z' },
    { tag: 'path', role: 'secondary', d: 'M8.5 3.6h7M9.5 20.4h5' },
    { tag: 'circle', role: 'accent', cx: 7.8, cy: 9.9, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 9.9, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 16.2, cy: 9.9, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 9.9, cy: 14.2, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 14.1, cy: 14.2, r: 1.05 },
  ],

  // 12. Modbus TCP 通信：一主多从总线拓扑（顶部主站宽矩形 + 底部 3 个从站方块）
  ModbusCommunication: [
    { tag: 'rect', role: 'tint', x: 6, y: 3.5, width: 12, height: 5.4, rx: 1.5 },
    { tag: 'rect', role: 'primary', x: 6, y: 3.5, width: 12, height: 5.4, rx: 1.5 },
    { tag: 'line', role: 'secondary', x1: 11.2, y1: 6.2, x2: 15.6, y2: 6.2 },
    { tag: 'path', role: 'primary', d: 'M12 8.9v6.7M5.2 15.6v-3h13.6v3' },
    { tag: 'rect', role: 'primary', x: 3.1, y: 15.6, width: 4.2, height: 4.6, rx: 1, fillOpacity: 0.14 },
    { tag: 'rect', role: 'primary', x: 9.9, y: 15.6, width: 4.2, height: 4.6, rx: 1, fillOpacity: 0.14 },
    { tag: 'rect', role: 'primary', x: 16.7, y: 15.6, width: 4.2, height: 4.6, rx: 1, fillOpacity: 0.14 },
    { tag: 'circle', role: 'accent', cx: 8.6, cy: 6.2, r: 1 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12.6, r: 1.1 },
  ],

  // 13. 西门子 S7 PLC：立式导轨 PLC 机架 + 状态灯 + 7 字折线数据块 + 底部 I/O 端子排
  SiemensS7Communication: [
    { tag: 'rect', role: 'tint', x: 6, y: 3.2, width: 12, height: 17.6, rx: 1.6 },
    { tag: 'path', role: 'secondary', d: 'M3 10.2h3M18 10.2h3M3 13.8h3M18 13.8h3' },
    { tag: 'line', role: 'secondary', x1: 11.8, y1: 5.8, x2: 15.2, y2: 5.8 },
    { tag: 'path', role: 'secondary', d: 'M6 17.4h12M9.5 17.4v3.4M12 17.4v3.4M14.5 17.4v3.4' },
    { tag: 'rect', role: 'primary', x: 6, y: 3.2, width: 12, height: 17.6, rx: 1.6 },
    { tag: 'polyline', role: 'primary', points: '9.2,9.4 14.8,9.4 10.8,15' },
    { tag: 'circle', role: 'accent', cx: 8.8, cy: 5.8, r: 1.05 },
  ],

  // 14. 三菱 MC PLC：三叶对称菱形星簇母题 + 底部通信总线双端点
  MitsubishiMcCommunication: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M12 11.4 9.7 7.5 12 3.6l2.3 3.9-2.3 3.9ZM12 11.4h4.5l2.3 3.9h-4.5l-2.3-3.9ZM12 11.4H7.5l-2.3 3.9h4.5l2.3-3.9Z',
      fillOpacity: 0.22,
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M12 11.4 9.7 7.5 12 3.6l2.3 3.9-2.3 3.9ZM12 11.4h4.5l2.3 3.9h-4.5l-2.3-3.9ZM12 11.4H7.5l-2.3 3.9h4.5l2.3-3.9Z',
    },
    { tag: 'line', role: 'secondary', x1: 12, y1: 14.6, x2: 12, y2: 19.6, strokeDasharray: '1.8 1.5' },
    { tag: 'line', role: 'primary', x1: 6.5, y1: 19.6, x2: 17.5, y2: 19.6 },
    { tag: 'circle', role: 'accent', cx: 5.2, cy: 19.6, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 18.8, cy: 19.6, r: 1.35 },
  ],

  // 15. 欧姆龙 FINS PLC：精密双同心圆环（外环微填充）+ 穿透环形的高速双向报文波束
  OmronFinsCommunication: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M12 4.6a7.4 7.4 0 1 1 0 14.8 7.4 7.4 0 1 1 0-14.8ZM12 7.8a4.2 4.2 0 1 0 0 8.4 4.2 4.2 0 1 0 0-8.4Z',
      fillOpacity: 0.2,
    },
    { tag: 'circle', role: 'secondary', cx: 12, cy: 12, r: 4.2 },
    { tag: 'circle', role: 'primary', cx: 12, cy: 12, r: 7.4 },
    { tag: 'path', role: 'primary', d: 'M9.6 9.8H21m-2.4-2.2L21 9.8 18.6 12' },
    { tag: 'path', role: 'primary', d: 'M14.4 14.2H3m2.4-2.2L3 14.2l2.4 2.2' },
    { tag: 'circle', role: 'accent', cx: 9.6, cy: 9.8, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 14.4, cy: 14.2, r: 1.05 },
  ],

  // =========================================================================
  // 输出与辅助（5）
  // =========================================================================

  // 16. 注释：圆角气泡便签注释框（微填充）+ 内部两行说明短横线
  Comment: [
    { tag: 'path', role: 'tint', d: 'M5.7 4h12.6a2.2 2.2 0 0 1 2.2 2.2v8.4a2.2 2.2 0 0 1-2.2 2.2H9.4l-4 3.4v-3.4a1.9 1.9 0 0 1-1.9-1.9V6.2A2.2 2.2 0 0 1 5.7 4Z' },
    { tag: 'path', role: 'primary', d: 'M5.7 4h12.6a2.2 2.2 0 0 1 2.2 2.2v8.4a2.2 2.2 0 0 1-2.2 2.2H9.4l-4 3.4v-3.4a1.9 1.9 0 0 1-1.9-1.9V6.2A2.2 2.2 0 0 1 5.7 4Z' },
    { tag: 'line', role: 'primary', x1: 7.4, y1: 8.6, x2: 16.6, y2: 8.6 },
    { tag: 'line', role: 'secondary', x1: 7.4, y1: 12.2, x2: 13.6, y2: 12.2 },
    { tag: 'circle', role: 'accent', cx: 16.2, cy: 12.2, r: 0.95 },
  ],

  // 17. 数据库写入：三层圆柱形数据库桶（顶椭圆与柱身微填充）+ 右下角向内写入小箭头
  DatabaseWrite: [
    { tag: 'path', role: 'tint', d: 'M4 6a6.6 2.4 0 0 1 13.2 0v6h-4.6v7.7A6.6 2.4 0 0 1 4 17.4V6Z' },
    { tag: 'ellipse', role: 'primary', cx: 10.6, cy: 6, rx: 6.6, ry: 2.4, fillOpacity: 0.14 },
    { tag: 'path', role: 'secondary', d: 'M4 11.7A6.6 2.4 0 0 0 13.6 13.8' },
    { tag: 'path', role: 'primary', d: 'M4 6v11.4A6.6 2.4 0 0 0 12.6 19.7M17.2 6v5.8' },
    { tag: 'path', role: 'primary', d: 'M20.8 16.8h-6.2m2.4-2.4-2.4 2.4 2.4 2.4' },
    { tag: 'circle', role: 'accent', cx: 19.8, cy: 13.8, r: 1 },
  ],

  // 18. 图像保存：带山峰与太阳的相片画框（微填充）+ 右下角向下落盘箭头与托槽
  ImageSave: [
    { tag: 'path', role: 'tint', d: 'M18.5 11.2V5.5a2 2 0 0 0-2-2h-11a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h6.3v-6.3h5.7Z' },
    { tag: 'polyline', role: 'secondary', points: '4.2,15.6 7.6,12.4 9.6,14.2 12.6,10.6 14.6,12.8' },
    { tag: 'path', role: 'primary', d: 'M18.5 11.2V5.5a2 2 0 0 0-2-2h-11a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h6.3' },
    { tag: 'path', role: 'primary', d: 'M17.6 12.4v5.8m-2.3-2.2 2.3 2.2 2.3-2.2' },
    { tag: 'path', role: 'primary', d: 'M14.4 19.6v.6a.8.8 0 0 0 .8.8h4.8a.8.8 0 0 0 .8-.8v-.6' },
    { tag: 'circle', role: 'accent', cx: 7.6, cy: 7.6, r: 1.3 },
  ],

  // 19. 结果输出：终端输出卡片（微填充）+ 左侧结果条纹 + 右侧向外导出发射箭头
  ResultOutput: [
    { tag: 'rect', role: 'tint', x: 3.5, y: 4.5, width: 13, height: 15, rx: 2 },
    { tag: 'path', role: 'secondary', d: 'M6.4 8.4h6.4M6.4 12h2.8M6.4 15.6h6.4' },
    { tag: 'path', role: 'primary', d: 'M16.5 9V6.5a2 2 0 0 0-2-2h-9a2 2 0 0 0-2 2v11a2 2 0 0 0 2 2h9a2 2 0 0 0 2-2V15' },
    { tag: 'path', role: 'primary', d: 'M12.6 12h8.2m-2.7-2.7L20.8 12l-2.7 2.7' },
    { tag: 'circle', role: 'accent', cx: 12.6, cy: 12, r: 1.15 },
  ],

  // 20. 文本保存：折角文档纸页（微填充）+ 内部两行文本线 + 底部向下保存箭头
  TextSave: [
    { tag: 'path', role: 'tint', d: 'M6.4 3.2h9.2L19.4 7v9.4a1.8 1.8 0 0 1-1.8 1.8H6.4a1.8 1.8 0 0 1-1.8-1.8V5a1.8 1.8 0 0 1 1.8-1.8Z' },
    { tag: 'path', role: 'secondary', d: 'M15.6 3.2V7h3.8' },
    { tag: 'path', role: 'secondary', d: 'M8 9.6h8M8 12.4h5.6' },
    { tag: 'path', role: 'primary', d: 'M7.8 18.2H6.4a1.8 1.8 0 0 1-1.8-1.8V5a1.8 1.8 0 0 1 1.8-1.8h9.2L19.4 7v9.4a1.8 1.8 0 0 1-1.8 1.8h-1.4' },
    { tag: 'path', role: 'primary', d: 'M12 14.6v6.2m-2.2-2.2L12 20.8l2.2-2.2' },
    { tag: 'circle', role: 'accent', cx: 8.2, cy: 6.4, r: 0.95 },
  ],

  // 21. 机器人位姿格式化：左侧三维坐标轴 + 右侧多字段格式化报文卡（微填充）
  RobotPoseFormat: [
    { tag: 'rect', role: 'tint', x: 10.6, y: 4.4, width: 10, height: 15.2, rx: 2 },
    { tag: 'rect', role: 'primary', x: 10.6, y: 4.4, width: 10, height: 15.2, rx: 2 },
    { tag: 'path', role: 'secondary', d: 'M13 8.4h5.2M13 12h5.2M13 15.6h3.4' },
    { tag: 'path', role: 'primary', d: 'M4.4 6.8v7.6h5.4m-6.6-6.4 1.2-1.2 1.2 1.2' },
    { tag: 'circle', role: 'accent', cx: 4.4, cy: 14.4, r: 1.35 },
    { tag: 'circle', role: 'accent', cx: 17.8, cy: 15.6, r: 1.05 },
  ],
};
