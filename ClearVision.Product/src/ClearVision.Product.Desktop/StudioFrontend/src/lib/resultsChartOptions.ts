import type { ComposeOption } from 'echarts/core';
import type { BarSeriesOption, LineSeriesOption } from 'echarts/charts';
import type {
  DataZoomComponentOption,
  GridComponentOption,
  LegendComponentOption,
  MarkLineComponentOption,
  TooltipComponentOption,
} from 'echarts/components';
import type {
  DefectDistributionItem,
  ResultsDataSource,
  TrendPointItem,
} from '@/types/results';

export type ResultsChartOption = ComposeOption<
  | BarSeriesOption
  | LineSeriesOption
  | GridComponentOption
  | TooltipComponentOption
  | LegendComponentOption
  | DataZoomComponentOption
  | MarkLineComponentOption
>;

export interface ChartThemePalette {
  fg: string;
  fgMuted: string;
  fgSubtle: string;
  border: string;
  borderStrong: string;
  surface: string;
  surface2: string;
  ok: string;
  okSoft: string;
  ng: string;
  warn: string;
  info: string;
  infoSoft: string;
  brand: string;
  action?: string;
  actionSoft?: string;
  hairline?: string;
  isDark?: boolean;
  isMacOs?: boolean;
  fontSans: string;
  fontMono: string;
}

const CLASSIC_FONT_SANS = '"Inter Variable", "Segoe UI", "Microsoft YaHei UI", sans-serif';
const MACOS_FONT_SANS = '-apple-system, BlinkMacSystemFont, "SF Pro Text", "Inter Variable", "PingFang SC", sans-serif';
const DEFAULT_FONT_MONO = '"JetBrains Mono Variable", Consolas, monospace';

export const DEFAULT_LIGHT_CHART_PALETTE: ChartThemePalette = {
  fg: '#202226', fgMuted: '#5c6068', fgSubtle: '#878b93',
  border: '#dfe2e6', borderStrong: '#cbd0d6', surface: '#ffffff', surface2: '#f1f2f4',
  ok: '#16866f', okSoft: 'rgba(22, 134, 111, 0.14)', ng: '#d12f3f', warn: '#b56a0a',
  info: '#47738f', infoSoft: 'rgba(71, 115, 143, 0.14)', brand: '#b6453c',
  action: '#b6453c', actionSoft: 'rgba(182, 69, 60, 0.1)', hairline: 'rgba(15, 23, 42, 0.08)',
  isDark: false, isMacOs: false, fontSans: CLASSIC_FONT_SANS, fontMono: DEFAULT_FONT_MONO,
};

export const DEFAULT_DARK_CHART_PALETTE: ChartThemePalette = {
  fg: '#eceef1', fgMuted: '#9da3ae', fgSubtle: '#6f7580',
  border: '#2a2d33', borderStrong: '#3a3e47', surface: '#17181b', surface2: '#22252b',
  ok: '#4eac94', okSoft: 'rgba(78, 172, 148, 0.16)', ng: '#f05b6a', warn: '#d29a4a',
  info: '#75a4bf', infoSoft: 'rgba(117, 164, 191, 0.16)', brand: '#e06a5f',
  action: '#e06a5f', actionSoft: 'rgba(224, 106, 95, 0.14)', hairline: 'rgba(255, 255, 255, 0.07)',
  isDark: true, isMacOs: false, fontSans: CLASSIC_FONT_SANS, fontMono: DEFAULT_FONT_MONO,
};

const MACOS_LIGHT_CHART_PALETTE: ChartThemePalette = {
  fg: '#1d1d1f', fgMuted: '#636369', fgSubtle: '#76767c',
  border: 'rgba(0, 0, 0, 0.075)', borderStrong: 'rgba(0, 0, 0, 0.14)', surface: '#ffffff', surface2: 'rgba(118, 118, 128, 0.125)',
  ok: '#248a3d', okSoft: 'rgba(52, 199, 89, 0.13)', ng: '#d70015', warn: '#c96b00',
  info: '#5856d6', infoSoft: 'rgba(88, 86, 214, 0.11)', brand: '#007aff',
  action: '#007aff', actionSoft: 'rgba(0, 122, 255, 0.11)', hairline: 'rgba(0, 0, 0, 0.065)',
  isDark: false, isMacOs: true, fontSans: MACOS_FONT_SANS, fontMono: DEFAULT_FONT_MONO,
};

const MACOS_DARK_CHART_PALETTE: ChartThemePalette = {
  fg: '#f5f5f7', fgMuted: '#aeaeb2', fgSubtle: '#8e8e93',
  border: 'rgba(255, 255, 255, 0.085)', borderStrong: 'rgba(255, 255, 255, 0.16)', surface: '#181a1f', surface2: 'rgba(255, 255, 255, 0.105)',
  ok: '#30d158', okSoft: 'rgba(48, 209, 88, 0.17)', ng: '#ff453a', warn: '#ff9f0a',
  info: '#7d7aff', infoSoft: 'rgba(125, 122, 255, 0.18)', brand: '#0a84ff',
  action: '#0a84ff', actionSoft: 'rgba(10, 132, 255, 0.18)', hairline: 'rgba(255, 255, 255, 0.08)',
  isDark: true, isMacOs: true, fontSans: MACOS_FONT_SANS, fontMono: DEFAULT_FONT_MONO,
};

function defectRankColor(rankIdx: number, isDark: boolean): string {
  const alphas = isDark ? [0.92, 0.72, 0.56, 0.44, 0.34, 0.26, 0.2, 0.15] : [0.88, 0.68, 0.52, 0.4, 0.3, 0.22, 0.16, 0.12];
  const alpha = alphas[Math.min(rankIdx, alphas.length - 1)]!;
  return isDark ? `rgba(10, 132, 255, ${alpha})` : `rgba(0, 122, 255, ${alpha})`;
}

function withAlpha(color: string, alpha: number): string {
  const c = color.trim();
  const hex = c.match(/^#([0-9a-f]{3}|[0-9a-f]{6})$/i);
  if (hex) {
    const raw = hex[1]!;
    const full = raw.length === 3 ? raw.split('').map((ch) => ch + ch).join('') : raw;
    const r = parseInt(full.slice(0, 2), 16);
    const g = parseInt(full.slice(2, 4), 16);
    const b = parseInt(full.slice(4, 6), 16);
    return `rgba(${r}, ${g}, ${b}, ${alpha})`;
  }
  const rgb = c.match(/^rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)/i);
  if (rgb) {
    return `rgba(${rgb[1]}, ${rgb[2]}, ${rgb[3]}, ${alpha})`;
  }
  return c;
}

function resolveIsDark(palette: ChartThemePalette): boolean {
  if (typeof palette.isDark === 'boolean') return palette.isDark;
  const s = palette.surface.trim().toLowerCase();
  return s.startsWith('#0') || s.startsWith('#1') || s.startsWith('#2');
}

function buildTooltipFloatCss(isDark: boolean): string {
  return isDark
    ? 'border-radius:12px;box-shadow:0 14px 36px rgba(0,0,0,0.52),0 0 0 0.5px rgba(255,255,255,0.1);'
    : 'border-radius:12px;box-shadow:0 12px 30px -6px rgba(0,0,0,0.14),0 0 0 0.5px rgba(0,0,0,0.06);';
}

export function escapeChartHtml(raw: unknown): string {
  return String(raw ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

export function readChartThemePalette(root?: Element | null): ChartThemePalette {
  const el = root ?? (typeof document !== 'undefined' ? document.documentElement : null);
  const isDark =
    el?.getAttribute('data-theme') === 'dark' || el?.classList.contains('dark') === true;
  const isMacOs = el?.getAttribute('data-ui-style') === 'macos';
  const fallback = isMacOs
    ? (isDark ? MACOS_DARK_CHART_PALETTE : MACOS_LIGHT_CHART_PALETTE)
    : (isDark ? DEFAULT_DARK_CHART_PALETTE : DEFAULT_LIGHT_CHART_PALETTE);
  if (!el || typeof window === 'undefined' || typeof window.getComputedStyle !== 'function') {
    return { ...fallback, isDark, isMacOs };
  }
  const style = window.getComputedStyle(el);
  const read = (name: string, fb: string): string => {
    const val = style.getPropertyValue(name).trim();
    return val || fb;
  };
  return {
    fg: read('--cv-fg', fallback.fg),
    fgMuted: read('--cv-fg-muted', fallback.fgMuted),
    fgSubtle: read('--cv-fg-subtle', fallback.fgSubtle),
    border: read('--cv-border', fallback.border),
    borderStrong: read('--cv-border-strong', fallback.borderStrong),
    surface: read('--cv-surface', fallback.surface),
    surface2: read('--cv-surface-2', fallback.surface2),
    ok: read('--cv-ok', fallback.ok),
    okSoft: read('--cv-ok-soft', fallback.okSoft),
    ng: read('--cv-ng', fallback.ng),
    warn: read('--cv-warn', fallback.warn),
    info: read('--cv-info', fallback.info),
    infoSoft: read('--cv-info-soft', fallback.infoSoft),
    brand: read('--cv-brand', fallback.brand),
    action: read('--cv-action', fallback.action ?? fallback.brand),
    actionSoft: read('--cv-action-soft', fallback.actionSoft ?? fallback.infoSoft),
    hairline: read('--cv-hairline', fallback.hairline ?? fallback.border),
    isDark,
    isMacOs,
    fontSans: read('--cv-font-sans', fallback.fontSans),
    fontMono: read('--cv-font-mono', fallback.fontMono),
  };
}

export function formatChartShortTime(iso: string): string {
  if (!iso) return '--';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso.slice(0, 16);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

export function hasValidTrendYield(point: TrendPointItem): boolean {
  return point.totalCount > 0 && (point.okCount + point.ngCount > 0 || point.yieldRate > 0);
}

export function buildTrendChartOption(
  trendPoints: TrendPointItem[],
  palette: ChartThemePalette,
  reducedMotion = false
): ResultsChartOption {
  const isDark = resolveIsDark(palette);
  const hairline = palette.hairline || (isDark ? 'rgba(255, 255, 255, 0.08)' : 'rgba(0, 0, 0, 0.065)');
  const barFill = isDark ? 'rgba(10, 132, 255, 0.24)' : 'rgba(0, 122, 255, 0.16)';
  const barHoverFill = isDark ? 'rgba(10, 132, 255, 0.42)' : 'rgba(0, 122, 255, 0.30)';
  const labels = trendPoints.map((p) => formatChartShortTime(p.timestamp));
  const showZoom = trendPoints.length > 12;

  const yieldData = trendPoints.map((p) => {
    if (!hasValidTrendYield(p)) return null;
    const clamped = Math.max(0, Math.min(1, p.yieldRate || 0));
    const pct = Number((clamped * 100).toFixed(1));
    const dotColor = clamped >= 0.95 ? palette.ok : clamped >= 0.8 ? palette.warn : palette.ng;
    return {
      value: pct,
      itemStyle: {
        color: dotColor,
        borderColor: palette.surface,
        borderWidth: 1.5,
      },
    };
  });

  const volumeData = trendPoints.map((p) => Math.max(0, p.totalCount || 0));

  return {
    animation: !reducedMotion,
    animationDuration: 520,
    animationEasing: 'cubicOut',
    animationDurationUpdate: 380,
    animationEasingUpdate: 'cubicOut',
    backgroundColor: 'transparent',
    grid: {
      top: 32,
      right: 44,
      bottom: showZoom ? 44 : 26,
      left: 46,
      containLabel: false,
    },
    legend: {
      top: 0,
      right: 4,
      itemWidth: 12,
      itemHeight: 8,
      itemGap: 14,
      textStyle: {
        color: palette.fgMuted,
        fontSize: 11,
        fontFamily: palette.fontSans,
      },
      data: ['有效良率', '检测总数'],
    },
    tooltip: {
      trigger: 'axis',
      backgroundColor: palette.surface,
      borderColor: 'transparent',
      borderWidth: 0,
      padding: [10, 12],
      extraCssText: buildTooltipFloatCss(isDark),
      textStyle: {
        color: palette.fg,
        fontSize: 12,
        fontFamily: palette.fontSans,
      },
      axisPointer: {
        type: 'line',
        lineStyle: {
          color: palette.borderStrong,
          width: 1,
          type: 'dashed',
        },
      },
      formatter: (params: unknown) => {
        const list = Array.isArray(params) ? params : [params];
        const first = list[0] as { dataIndex?: number } | undefined;
        const idx = typeof first?.dataIndex === 'number' ? first.dataIndex : -1;
        const pt = trendPoints[idx];
        if (!pt) return '';
        const valid = hasValidTrendYield(pt);
        const rateText = valid ? `${(Math.max(0, Math.min(1, pt.yieldRate)) * 100).toFixed(1)}%` : '--';
        const rateColor = !valid
          ? palette.fgSubtle
          : pt.yieldRate >= 0.95
            ? palette.ok
            : pt.yieldRate >= 0.8
              ? palette.warn
              : palette.ng;
        const monoFontAttr = escapeChartHtml(palette.fontMono);
        return [
          `<div style="min-width:176px;font-variant-numeric:tabular-nums">`,
          `<div style="font-weight:600;margin-bottom:5px;color:${palette.fg}">${escapeChartHtml(formatChartShortTime(pt.timestamp))}</div>`,
          `<div style="display:flex;justify-content:space-between;gap:12px;line-height:1.6"><span style="color:${palette.fgMuted}">总检测数</span><span style="font-family:${monoFontAttr};font-weight:600">${pt.totalCount}</span></div>`,
          `<div style="display:flex;justify-content:space-between;gap:12px;line-height:1.6"><span style="color:${palette.fgMuted}">有效良率</span><span style="font-family:${monoFontAttr};font-weight:600;color:${rateColor}">${rateText}</span></div>`,
          `<div style="display:flex;justify-content:space-between;gap:12px;line-height:1.6"><span style="color:${palette.fgMuted}">OK / NG</span><span style="font-family:${monoFontAttr}"><span style="color:${palette.ok}">${pt.okCount}</span> / <span style="color:${palette.ng}">${pt.ngCount}</span></span></div>`,
          `<div style="display:flex;justify-content:space-between;gap:12px;line-height:1.6"><span style="color:${palette.fgMuted}">失败 / 缺陷</span><span style="font-family:${monoFontAttr}">${pt.failureCount} / ${pt.defectCount}</span></div>`,
          `</div>`,
        ].join('');
      },
    },
    xAxis: {
      type: 'category',
      data: labels,
      axisLine: { show: false },
      axisTick: { show: false },
      axisLabel: {
        color: palette.fgSubtle,
        fontSize: 11,
        fontFamily: palette.fontMono,
        hideOverlap: true,
      },
    },
    yAxis: [
      {
        type: 'value',
        min: 0,
        max: 100,
        interval: 25,
        axisLine: { show: false },
        axisTick: { show: false },
        splitLine: {
          lineStyle: { color: hairline, type: 'dashed' },
        },
        axisLabel: {
          color: palette.fgSubtle,
          fontSize: 11,
          fontFamily: palette.fontMono,
          formatter: '{value}%',
        },
      },
      {
        type: 'value',
        min: 0,
        minInterval: 1,
        axisLine: { show: false },
        axisTick: { show: false },
        splitLine: { show: false },
        axisLabel: {
          color: palette.fgSubtle,
          fontSize: 11,
          fontFamily: palette.fontMono,
        },
      },
    ],
    ...(showZoom
      ? {
          dataZoom: [
            { type: 'inside', xAxisIndex: 0 },
            {
              type: 'slider',
              xAxisIndex: 0,
              height: 14,
              bottom: 4,
              borderColor: hairline,
              fillerColor: barFill,
              showDetail: false,
              brushSelect: false,
            },
          ],
        }
      : {}),
    series: [
      {
        name: '检测总数',
        type: 'bar',
        yAxisIndex: 1,
        barMaxWidth: 22,
        data: volumeData,
        itemStyle: {
          color: barFill,
          borderWidth: 0,
          borderRadius: [6, 6, 2, 2],
        },
        emphasis: {
          itemStyle: {
            color: barHoverFill,
          },
        },
      },
      {
        name: '有效良率',
        type: 'line',
        yAxisIndex: 0,
        smooth: 0.3,
        connectNulls: false,
        symbol: 'circle',
        symbolSize: 6.5,
        lineStyle: {
          color: palette.ok,
          width: 2.25,
        },
        itemStyle: {
          color: palette.ok,
        },
        areaStyle: {
          color: {
            type: 'linear',
            x: 0,
            y: 0,
            x2: 0,
            y2: 1,
            colorStops: [
              { offset: 0, color: withAlpha(palette.ok, 0.2) },
              { offset: 1, color: withAlpha(palette.ok, 0) },
            ],
          },
        },
        markLine: {
          silent: true,
          symbol: ['none', 'none'],
          label: {
            show: true,
            position: palette.isMacOs ? 'insideEndTop' : 'insideStartTop',
            distance: palette.isMacOs ? [10, 4] : [2, 2],
            formatter: '95%',
            color: palette.fgSubtle,
            fontSize: 10,
            fontFamily: palette.fontMono,
          },
          lineStyle: {
            color: palette.ok,
            type: 'dashed',
            width: 1,
            opacity: 0.45,
          },
          data: [{ yAxis: 95 }],
        },
        data: yieldData,
      },
    ],
  };
}

export function buildDefectChartOption(
  defectDistribution: DefectDistributionItem[],
  source: ResultsDataSource,
  palette: ChartThemePalette,
  reducedMotion = false
): ResultsChartOption {
  const isDark = resolveIsDark(palette);
  const trackColor = isDark ? 'rgba(255, 255, 255, 0.06)' : 'rgba(118, 118, 128, 0.08)';
  const top = defectDistribution.slice(0, 8);
  const ordered = [...top].reverse();
  const titleLabel = source === 'project' ? '缺陷类型' : '诊断码';

  return {
    animation: !reducedMotion,
    animationDuration: 480,
    animationEasing: 'cubicOut',
    animationDurationUpdate: 360,
    animationEasingUpdate: 'cubicOut',
    backgroundColor: 'transparent',
    grid: {
      top: 8,
      right: 78,
      bottom: 8,
      left: 112,
      containLabel: false,
    },
    tooltip: {
      trigger: 'axis',
      axisPointer: { type: 'none' },
      backgroundColor: palette.surface,
      borderColor: 'transparent',
      borderWidth: 0,
      padding: [8, 12],
      extraCssText: buildTooltipFloatCss(isDark),
      textStyle: {
        color: palette.fg,
        fontSize: 12,
        fontFamily: palette.fontSans,
      },
      formatter: (params: unknown) => {
        const list = Array.isArray(params) ? params : [params];
        const first = list[0] as { dataIndex?: number } | undefined;
        const idx = typeof first?.dataIndex === 'number' ? first.dataIndex : -1;
        const item = ordered[idx];
        if (!item) return '';
        const monoFontAttr = escapeChartHtml(palette.fontMono);
        return [
          `<div style="font-variant-numeric:tabular-nums">`,
          `<div style="font-weight:600;margin-bottom:3px;color:${palette.fg}">${escapeChartHtml(item.label)}</div>`,
          `<div style="color:${palette.fgMuted}">${titleLabel}数量：<strong style="font-family:${monoFontAttr};color:${palette.fg}">${item.count}</strong>（${item.percentage.toFixed(1)}%）</div>`,
          `</div>`,
        ].join('');
      },
    },
    xAxis: {
      type: 'value',
      show: false,
      max: (val) => Math.max(1, val.max),
    },
    yAxis: {
      type: 'category',
      data: ordered.map((item) => item.label),
      axisLine: { show: false },
      axisTick: { show: false },
      axisLabel: {
        color: palette.fg,
        fontSize: 12,
        fontFamily: palette.fontSans,
        width: 98,
        overflow: 'truncate',
      },
    },
    series: [
      {
        name: titleLabel,
        type: 'bar',
        barWidth: 10,
        showBackground: true,
        backgroundStyle: {
          color: trackColor,
          borderRadius: 999,
        },
        label: {
          show: true,
          position: 'right',
          distance: 8,
          color: palette.fgMuted,
          fontSize: 11,
          fontFamily: palette.fontMono,
          formatter: (params) => {
            const item = ordered[params.dataIndex];
            if (!item) return '';
            return `${item.count} (${item.percentage.toFixed(0)}%)`;
          },
        },
        data: ordered.map((item, revIdx) => {
          const rankIdx = top.length - 1 - revIdx;
          return {
            value: item.count,
            itemStyle: {
              color: defectRankColor(rankIdx, isDark),
              borderRadius: 999,
            },
          };
        }),
      },
    ],
  };
}
