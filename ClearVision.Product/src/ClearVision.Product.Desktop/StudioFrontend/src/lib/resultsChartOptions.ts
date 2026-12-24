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
  fontSans: string;
  fontMono: string;
}

export const DEFAULT_LIGHT_CHART_PALETTE: ChartThemePalette = {
  fg: '#202226',
  fgMuted: '#5c6068',
  fgSubtle: '#878b93',
  border: '#dfe2e6',
  borderStrong: '#cbd0d6',
  surface: '#ffffff',
  surface2: '#f1f2f4',
  ok: '#16866f',
  okSoft: 'rgba(22, 134, 111, 0.14)',
  ng: '#d12f3f',
  warn: '#b56a0a',
  info: '#47738f',
  infoSoft: 'rgba(71, 115, 143, 0.14)',
  brand: '#b6453c',
  fontSans: '"Inter Variable", "Segoe UI", "Microsoft YaHei UI", sans-serif',
  fontMono: '"JetBrains Mono Variable", Consolas, monospace',
};

export const DEFAULT_DARK_CHART_PALETTE: ChartThemePalette = {
  fg: '#eceef1',
  fgMuted: '#9da3ae',
  fgSubtle: '#6f7580',
  border: '#2a2d33',
  borderStrong: '#3a3e47',
  surface: '#17181b',
  surface2: '#22252b',
  ok: '#4eac94',
  okSoft: 'rgba(78, 172, 148, 0.16)',
  ng: '#f05b6a',
  warn: '#d29a4a',
  info: '#75a4bf',
  infoSoft: 'rgba(117, 164, 191, 0.16)',
  brand: '#e06a5f',
  fontSans: '"Inter Variable", "Segoe UI", "Microsoft YaHei UI", sans-serif',
  fontMono: '"JetBrains Mono Variable", Consolas, monospace',
};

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
  const fallback = isDark ? DEFAULT_DARK_CHART_PALETTE : DEFAULT_LIGHT_CHART_PALETTE;
  if (!el || typeof window === 'undefined' || typeof window.getComputedStyle !== 'function') {
    return { ...fallback };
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
      borderColor: palette.borderStrong,
      borderWidth: 1,
      padding: [8, 10],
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
      axisLine: { lineStyle: { color: palette.border } },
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
          lineStyle: { color: palette.border, type: 'dashed' },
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
              borderColor: palette.border,
              fillerColor: palette.infoSoft,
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
        barMaxWidth: 24,
        data: volumeData,
        itemStyle: {
          color: palette.infoSoft,
          borderColor: palette.info,
          borderWidth: 1,
          borderRadius: [3, 3, 0, 0],
        },
      },
      {
        name: '有效良率',
        type: 'line',
        yAxisIndex: 0,
        connectNulls: false,
        symbol: 'circle',
        symbolSize: 6.5,
        lineStyle: {
          color: palette.ok,
          width: 2,
        },
        itemStyle: {
          color: palette.ok,
        },
        areaStyle: {
          color: palette.okSoft,
        },
        markLine: {
          silent: true,
          symbol: ['none', 'none'],
          label: {
            show: true,
            position: 'insideStartTop',
            distance: [2, 2],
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
  const paletteCycle = [palette.ng, palette.warn, palette.brand, palette.info, palette.ok];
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
      borderColor: palette.borderStrong,
      borderWidth: 1,
      padding: [6, 10],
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
        barWidth: 12,
        showBackground: true,
        backgroundStyle: {
          color: palette.surface2,
          borderRadius: 4,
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
              color: paletteCycle[rankIdx % paletteCycle.length]!,
              borderRadius: [0, 4, 4, 0],
            },
          };
        }),
      },
    ],
  };
}
