import type { OperatorIconMap } from './types';

/**
 * 数据处理类算子双层线性（Duotone-Line）SVG 图标（18 个，viewBox 0 0 24 24）
 */
export const DATA_PROCESSING_ICONS: OperatorIconMap = {
  // 1. Aggregator（数据聚合）：左侧 3 路分支源点汇流合并入右侧微填充汇总方块
  Aggregator: [
    { tag: 'rect', role: 'tint', x: 14.2, y: 7.2, width: 6.3, height: 9.6, rx: 1.6 },
    { tag: 'rect', role: 'primary', x: 14.2, y: 7.2, width: 6.3, height: 9.6, rx: 1.6 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M5.5 5.5H6.8C8.4 5.5 8.4 12 10 12H13.6M5.5 12H13.6M5.5 18.5H6.8C8.4 18.5 8.4 12 10 12M11.8 10.2 13.6 12l-1.8 1.8',
    },
    { tag: 'path', role: 'secondary', d: 'M16 10.4h2.7M16 13.6h2.7' },
    { tag: 'circle', role: 'accent', cx: 4.2, cy: 5.5, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 4.2, cy: 12, r: 1.3 },
    { tag: 'circle', role: 'accent', cx: 4.2, cy: 18.5, r: 1.3 },
  ],

  // 2. ArrayIndexer（数组索引器）：方括号 [ ] + 3 格数组条（第 2 格高亮）+ 底部向上索引指针
  ArrayIndexer: [
    { tag: 'rect', role: 'tint', x: 10.1, y: 7.2, width: 3.8, height: 6.1, fillOpacity: 0.28 },
    { tag: 'path', role: 'primary', d: 'M5.2 5H3.2V15.5H5.2M18.8 5H20.8V15.5H18.8' },
    { tag: 'rect', role: 'primary', x: 6.3, y: 7.2, width: 11.4, height: 6.1, rx: 1.2 },
    { tag: 'path', role: 'secondary', d: 'M10.1 7.2v6.1M13.9 7.2v6.1' },
    { tag: 'polygon', role: 'primary', points: '12,15.6 9.6,19.6 14.4,19.6', fillOpacity: 0.22 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 10.25, r: 1 },
  ],

  // 3. BoxFilter（候选框筛选）：微填充漏斗筛选器 + 上方大小不一候选框 + 下方唯一达标框
  BoxFilter: [
    { tag: 'polygon', role: 'tint', points: '4.5,8.4 19.5,8.4 13.8,13.4 13.8,15.4 10.2,15.4 10.2,13.4' },
    { tag: 'polygon', role: 'primary', points: '4.5,8.4 19.5,8.4 13.8,13.4 13.8,15.4 10.2,15.4 10.2,13.4' },
    { tag: 'line', role: 'secondary', x1: 7.4, y1: 10.8, x2: 16.6, y2: 10.8, strokeDasharray: '2 2' },
    { tag: 'rect', role: 'secondary', x: 4.8, y: 3.6, width: 2.6, height: 2.6, rx: 0.5 },
    { tag: 'rect', role: 'primary', x: 9.9, y: 2.8, width: 3.8, height: 3.6, rx: 0.7, fillOpacity: 0.16 },
    { tag: 'rect', role: 'secondary', x: 16, y: 3.8, width: 3.4, height: 2.4, rx: 0.5 },
    { tag: 'rect', role: 'primary', x: 10.1, y: 17.4, width: 3.8, height: 3.8, rx: 0.7, fillOpacity: 0.24 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 19.3, r: 0.9 },
  ],

  // 4. BoxNms（候选框抑制 NMS）：3 个重叠检测框（后 2 个虚线抑制）+ 前置粗描边最优框与顶部锁定点
  BoxNms: [
    { tag: 'rect', role: 'secondary', x: 9.5, y: 9.5, width: 11, height: 10.5, rx: 1.4, strokeDasharray: '2.2 2' },
    { tag: 'rect', role: 'secondary', x: 6.5, y: 6.8, width: 11, height: 10.5, rx: 1.4, strokeDasharray: '2.2 2' },
    { tag: 'rect', role: 'tint', x: 3.5, y: 4.2, width: 11, height: 10.5, rx: 1.4, fillOpacity: 0.22 },
    { tag: 'rect', role: 'primary', x: 3.5, y: 4.2, width: 11, height: 10.5, rx: 1.4, strokeWidth: 1.9 },
    { tag: 'path', role: 'secondary', d: 'M7.5 9.5h3M9 8v3' },
    { tag: 'circle', role: 'accent', cx: 9, cy: 4.2, r: 1.5 },
  ],

  // 5. Comparator（数值比较）：上下长短数值对比条 + 居中 <> 比较符 + 布尔输出指示点
  Comparator: [
    { tag: 'rect', role: 'tint', x: 3.2, y: 4, width: 13.6, height: 3.2, rx: 1.1 },
    { tag: 'rect', role: 'primary', x: 3.2, y: 4, width: 13.6, height: 3.2, rx: 1.1 },
    { tag: 'rect', role: 'tint', x: 3.2, y: 16.8, width: 8.6, height: 3.2, rx: 1.1 },
    { tag: 'rect', role: 'primary', x: 3.2, y: 16.8, width: 8.6, height: 3.2, rx: 1.1 },
    { tag: 'line', role: 'secondary', x1: 12.8, y1: 18.4, x2: 16.8, y2: 18.4, strokeDasharray: '2 1.8' },
    { tag: 'path', role: 'primary', d: 'M8.2 9.7 5.2 12l3 2.3M11.6 9.7 14.6 12l-3 2.3' },
    { tag: 'circle', role: 'secondary', cx: 19, cy: 12, r: 2.2 },
    { tag: 'circle', role: 'accent', cx: 19, cy: 12, r: 1.1 },
  ],

  // 6. JsonExtractor（JSON 提取器）：对称花括号 { } + 微填充键值对短条 + 向右提取小箭头
  JsonExtractor: [
    { tag: 'rect', role: 'tint', x: 5.8, y: 6.8, width: 6.4, height: 10.4, rx: 1.4 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M4.8 4.5C3.8 4.5 3.6 5.3 3.6 6.8V9.6C3.6 11 3.1 11.6 2.5 12C3.1 12.4 3.6 13 3.6 14.4V17.2C3.6 18.7 3.8 19.5 4.8 19.5M13.2 4.5C14.2 4.5 14.4 5.3 14.4 6.8V9.6C14.4 11 14.9 11.6 15.5 12C14.9 12.4 14.4 13 14.4 14.4V17.2C14.4 18.7 14.2 19.5 13.2 19.5',
    },
    { tag: 'path', role: 'secondary', d: 'M7.2 9.3h3.8M7.2 14.7h2.8' },
    { tag: 'line', role: 'primary', x1: 9.6, y1: 12, x2: 11.8, y2: 12 },
    { tag: 'path', role: 'primary', d: 'M17.2 12h4.1m-2-2.1 2 2.1-2 2.1' },
    { tag: 'circle', role: 'accent', cx: 7.5, cy: 12, r: 1 },
  ],

  // 7. LogicGate（逻辑门）：经典 D 形工业逻辑门体 + 左侧双输入脚与右侧单输出脚
  LogicGate: [
    { tag: 'path', role: 'tint', d: 'M7.5 6H11.5A6 6 0 0 1 11.5 18H7.5Z' },
    { tag: 'path', role: 'primary', d: 'M7.5 6H11.5A6 6 0 0 1 11.5 18H7.5Z' },
    { tag: 'path', role: 'primary', d: 'M4.2 8.5h3.3M4.2 15.5h3.3M17.5 12h2.6' },
    { tag: 'path', role: 'secondary', d: 'M9.8 9.5H11.5A2.5 2.5 0 0 1 11.5 14.5H9.8' },
    { tag: 'circle', role: 'accent', cx: 3.4, cy: 8.5, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 3.4, cy: 15.5, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 20.6, cy: 12, r: 1.2 },
  ],

  // 8. MathOperation（数值计算）：四象限运算面板（+ / − / × / =）
  MathOperation: [
    { tag: 'rect', role: 'tint', x: 3.2, y: 3.2, width: 17.6, height: 17.6, rx: 2.6, fillOpacity: 0.12 },
    { tag: 'path', role: 'tint', d: 'M12 12h8.8v6.2a2.6 2.6 0 0 1-2.6 2.6H12V12Z', fillOpacity: 0.22 },
    { tag: 'rect', role: 'primary', x: 3.2, y: 3.2, width: 17.6, height: 17.6, rx: 2.6 },
    { tag: 'path', role: 'secondary', d: 'M12 3.2V20.8M3.2 12H20.8' },
    {
      tag: 'path',
      role: 'primary',
      d: 'M5.6 7.6h4M7.6 5.6v4M14.4 7.6h4M6 14.8l3.2 3.2M9.2 14.8 6 18M14.4 15.2h4M14.4 17.6h4',
    },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 0.9 },
  ],

  // 9. PointSetTool（点集工具）：6 个二维离散点构成的凸包多边形外壳 + 外顶点实心锚点与内部点
  PointSetTool: [
    { tag: 'polygon', role: 'tint', points: '9.5,4.2 18.5,6.8 19.5,14.5 11.5,19.6 4.5,12.2' },
    { tag: 'polygon', role: 'primary', points: '9.5,4.2 18.5,6.8 19.5,14.5 11.5,19.6 4.5,12.2' },
    {
      tag: 'path',
      role: 'secondary',
      d: 'M12 11.8 9.5 4.2M12 11.8l7.5 2.7M12 11.8l-7.5.4',
      strokeDasharray: '2 2',
    },
    { tag: 'circle', role: 'accent', cx: 9.5, cy: 4.2, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 18.5, cy: 6.8, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 19.5, cy: 14.5, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 11.5, cy: 19.6, r: 1.45 },
    { tag: 'circle', role: 'accent', cx: 4.5, cy: 12.2, r: 1.45 },
    { tag: 'circle', role: 'primary', cx: 12, cy: 11.8, r: 1.5, fillOpacity: 0.25 },
  ],

  // 10. ScriptOperator（脚本算子）：代码终端窗框 + 内部锐利 </> 代码符号
  ScriptOperator: [
    { tag: 'rect', role: 'tint', x: 3, y: 4, width: 18, height: 16, rx: 2.2 },
    { tag: 'rect', role: 'primary', x: 3, y: 4, width: 18, height: 16, rx: 2.2 },
    { tag: 'line', role: 'secondary', x1: 3, y1: 8.4, x2: 21, y2: 8.4 },
    { tag: 'circle', role: 'accent', cx: 5.8, cy: 6.2, r: 0.85 },
    { tag: 'circle', role: 'accent', cx: 8.4, cy: 6.2, r: 0.85 },
    { tag: 'path', role: 'primary', d: 'M8.4 11.4 5.8 14.2l2.6 2.8M13.2 10.8 10.8 17.6M15.6 11.4 18.2 14.2l-2.6 2.8' },
  ],

  // 11. Statistics（统计分析·Cpk/均值）：正态钟形分布曲线 + 中心均值虚线 + LSL/USL 规格上下限竖线
  Statistics: [
    { tag: 'path', role: 'tint', d: 'M3.4 19C6.8 19 8.2 5.2 12 5.2C15.8 5.2 17.2 19 20.6 19Z' },
    { tag: 'path', role: 'primary', d: 'M3.4 19C6.8 19 8.2 5.2 12 5.2C15.8 5.2 17.2 19 20.6 19' },
    { tag: 'line', role: 'secondary', x1: 2.8, y1: 19, x2: 21.2, y2: 19 },
    { tag: 'line', role: 'secondary', x1: 12, y1: 5.2, x2: 12, y2: 19, strokeDasharray: '2 2' },
    { tag: 'path', role: 'primary', d: 'M5.2 7v12M4 7h2.4M18.8 7v12M17.6 7h2.4', strokeWidth: 1.35 },
    { tag: 'circle', role: 'accent', cx: 12, cy: 5.2, r: 1.3 },
  ],

  // 12. StringFormat（字符串格式化）：几何双引号模板卡片 + 微填充占位符胶囊块与文本行
  StringFormat: [
    {
      tag: 'path',
      role: 'tint',
      d: 'M11.4 6.4H18.8A2 2 0 0 1 20.8 8.4V17.6A2 2 0 0 1 18.8 19.6H5.2A2 2 0 0 1 3.2 17.6V10.8H11.4Z',
      fillOpacity: 0.12,
    },
    {
      tag: 'path',
      role: 'primary',
      d: 'M11.4 6.4H18.8A2 2 0 0 1 20.8 8.4V17.6A2 2 0 0 1 18.8 19.6H5.2A2 2 0 0 1 3.2 17.6V10.8',
    },
    { tag: 'path', role: 'primary', d: 'M6 4C4.7 4.7 4.3 5.8 4.3 7.3M9.6 4C8.3 4.7 7.9 5.8 7.9 7.3' },
    { tag: 'circle', role: 'accent', cx: 4.8, cy: 7.4, r: 1.05 },
    { tag: 'circle', role: 'accent', cx: 8.4, cy: 7.4, r: 1.05 },
    { tag: 'rect', role: 'primary', x: 6, y: 10.4, width: 6.8, height: 3.6, rx: 1.8, fillOpacity: 0.24 },
    { tag: 'path', role: 'secondary', d: 'M14.8 12.2h3.2M6 16.5h11.2' },
  ],

  // 13. TimerStatistics（计时统计）：工业秒表表盘 + 顶部按柄 + 指针与右下角迷你计时柱状条
  TimerStatistics: [
    { tag: 'path', role: 'tint', d: 'M11.4 19.2A6.8 6.8 0 1 1 16.8 11.1V12.5H11.4V19.2Z' },
    { tag: 'path', role: 'primary', d: 'M11.4 19.2A6.8 6.8 0 1 1 16.8 11.1M8 3.2h4.4M10.2 3.2v2.5' },
    { tag: 'path', role: 'secondary', d: 'M5.2 12.5h1.2M10.2 7.5v1.2M15.2 7.5l1.3-1.3' },
    { tag: 'line', role: 'primary', x1: 10.2, y1: 12.5, x2: 13, y2: 9.7 },
    { tag: 'circle', role: 'accent', cx: 10.2, cy: 12.5, r: 1.2 },
    { tag: 'line', role: 'secondary', x1: 13.6, y1: 20.2, x2: 21.2, y2: 20.2 },
    { tag: 'path', role: 'primary', d: 'M15 20.2v-3.4M17.6 20.2v-6.2M20.2 20.2v-4.6', strokeWidth: 1.85 },
  ],

  // 14. TypeConvert（类型转换）：左上圆形数据态与右下方形数据态之间的成对弧形双向转换箭头
  TypeConvert: [
    { tag: 'circle', role: 'tint', cx: 7.2, cy: 7.2, r: 3.7 },
    { tag: 'circle', role: 'primary', cx: 7.2, cy: 7.2, r: 3.7 },
    { tag: 'rect', role: 'tint', x: 13.3, y: 13.3, width: 7.2, height: 7.2, rx: 1.4 },
    { tag: 'rect', role: 'primary', x: 13.3, y: 13.3, width: 7.2, height: 7.2, rx: 1.4 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M13.2 5.4A5.6 5.6 0 0 1 18.6 10.8M16.8 9.2 18.6 10.8 20.2 9M10.8 18.6A5.6 5.6 0 0 1 5.4 13.2M3.8 15 5.4 13.2 7.2 14.8',
    },
    { tag: 'line', role: 'secondary', x1: 10.4, y1: 10.4, x2: 13.5, y2: 13.5, strokeDasharray: '1.8 1.6' },
    { tag: 'circle', role: 'accent', cx: 7.2, cy: 7.2, r: 1.1 },
    { tag: 'circle', role: 'accent', cx: 16.9, cy: 16.9, r: 1.1 },
  ],

  // 15. UnitConvert（单位换算）：上下两把上密下疏双标尺 + 中间双向换算箭头
  UnitConvert: [
    { tag: 'rect', role: 'tint', x: 3.2, y: 3.4, width: 17.6, height: 4.6, rx: 1.1 },
    { tag: 'rect', role: 'primary', x: 3.2, y: 3.4, width: 17.6, height: 4.6, rx: 1.1 },
    { tag: 'rect', role: 'tint', x: 3.2, y: 16, width: 17.6, height: 4.6, rx: 1.1 },
    { tag: 'rect', role: 'primary', x: 3.2, y: 16, width: 17.6, height: 4.6, rx: 1.1 },
    { tag: 'path', role: 'secondary', d: 'M6.4 8V6.2M9.2 8V5.5M12 8V6.2M14.8 8V5.5M17.6 8V6.2M8.8 16v2.6M15.2 16v2.6' },
    { tag: 'path', role: 'primary', d: 'M9.2 10v4m-1.6-1.6 1.6 1.6 1.6-1.6M14.8 14v-4m-1.6 1.6 1.6-1.6 1.6 1.6' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12, r: 0.9 },
  ],

  // 16. VariableIncrement（变量递增）：变量芯片胶囊框 + 右上角醒目 + 与向上递进箭头
  VariableIncrement: [
    { tag: 'rect', role: 'tint', x: 3.4, y: 9.2, width: 11.6, height: 10, rx: 2.4 },
    { tag: 'rect', role: 'primary', x: 3.4, y: 9.2, width: 11.6, height: 10, rx: 2.4 },
    { tag: 'path', role: 'secondary', d: 'M6.2 15.8h2.4v-3.2h3.4M7.2 19.2v1.6M11.2 19.2v1.6' },
    { tag: 'circle', role: 'accent', cx: 12, cy: 12.6, r: 1.1 },
    { tag: 'path', role: 'primary', d: 'M10.6 5.2h4M12.6 3.2v4' },
    { tag: 'path', role: 'primary', d: 'M19.2 12.2V3.6m-2.1 2.2L19.2 3.6l2.1 2.2' },
  ],

  // 17. VariableRead（变量读取）：变量存储容器盒 + 内部向外射出的向右读取箭头与数据源点
  VariableRead: [
    { tag: 'rect', role: 'tint', x: 3.2, y: 4.5, width: 11.2, height: 15, rx: 2 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M14.4 9V6.5a2 2 0 0 0-2-2H5.2a2 2 0 0 0-2 2v11a2 2 0 0 0 2 2h7.2a2 2 0 0 0 2-2V15',
    },
    { tag: 'path', role: 'secondary', d: 'M5.8 7.4h5.6M5.8 16.6h5.6' },
    { tag: 'circle', role: 'accent', cx: 7.2, cy: 12, r: 1.4 },
    { tag: 'path', role: 'primary', d: 'M9.6 12H20.8M18.1 9.5 20.8 12l-2.7 2.5' },
  ],

  // 18. VariableWrite（变量写入）：变量存储容器盒 + 外部向内注入的向左写入箭头与落点锚点
  VariableWrite: [
    { tag: 'rect', role: 'tint', x: 3.2, y: 4.5, width: 11.2, height: 15, rx: 2 },
    {
      tag: 'path',
      role: 'primary',
      d: 'M14.4 9V6.5a2 2 0 0 0-2-2H5.2a2 2 0 0 0-2 2v11a2 2 0 0 0 2 2h7.2a2 2 0 0 0 2-2V15',
    },
    { tag: 'path', role: 'secondary', d: 'M5.8 7.4h5.6M5.8 16.6h5.6' },
    { tag: 'line', role: 'secondary', x1: 20.8, y1: 10.4, x2: 20.8, y2: 13.6 },
    { tag: 'path', role: 'primary', d: 'M20.8 12H9.6M12.3 9.5 9.6 12l2.7 2.5' },
    { tag: 'circle', role: 'accent', cx: 6.4, cy: 12, r: 1.4 },
  ],
};
