import { mount } from '@vue/test-utils';
import { describe, expect, it } from 'vitest';
import ProjectRowActions from '@/components/projects/ProjectRowActions.vue';
import RunControlBar from '@/components/inspection/RunControlBar.vue';
import { resolveUnavailabilityBanner } from '@/lib/agentV2Format';
import { buildTrendChartOption } from '@/lib/resultsChartOptions';

describe('Batch 5 polish contracts', () => {
  it('cleans protocol jargon from AI model unavailability banners', () => {
    const noV2 = resolveUnavailabilityBanner('no-v2-models', null);
    expect(noV2?.title).not.toContain('Agent V2');
    expect(noV2?.detail).not.toMatch(/Responses|Chat Completions/);

    const noModels = resolveUnavailabilityBanner('no-models', null);
    expect(noModels?.detail).not.toContain('OpenAI');
  });

  it('replaces raw SSE prefix with unified sync labels in RunControlBar', () => {
    const wrapper = mount(RunControlBar, {
      props: {
        projects: [],
        selectedProjectId: null,
        runMode: 'camera',
        selectedCameraId: '',
        runtimeState: { projectId: '', status: 'Idle', isBusy: false, sessionId: null, startedAt: null, stoppedAt: null, errorMessage: null },
        streamState: 'reconnecting',
        executingSingle: false,
        startingRealtime: false,
        stoppingRealtime: false,
      },
    });
    const badge = wrapper.get('[data-testid="inspection-stream-badge"]').text();
    expect(badge).toBe('重连中');
    expect(badge).not.toContain('SSE');
  });

  it('keeps project smoke selectors accessible while downgrading open button from primary', () => {
    const wrapper = mount(ProjectRowActions, {
      props: {
        project: { id: 'p-1', name: 'Demo' },
        canEdit: true,
        canExportRuntime: true,
      },
    });
    expect(wrapper.find('[data-testid="delete-project-p-1"]').exists()).toBe(true);
    const openBtn = wrapper.get('[data-testid="open-project-p-1"]');
    expect(openBtn.classes()).not.toContain('bg-action');
  });

  it('positions 95% yield markLine label at start edge away from right axis', () => {
    const opt = buildTrendChartOption(
      [{ timestamp: '2026-12-24T08:00:00Z', totalCount: 10, okCount: 10, ngCount: 0, failureCount: 0, yieldRate: 1, defectCount: 0, avgTimeMs: 10 }],
      {
        fg: '#111', fgMuted: '#555', fgSubtle: '#888', border: '#ddd', borderStrong: '#ccc', surface: '#fff', surface2: '#f3f4f6',
        ok: '#0a0', okSoft: 'rgba(0,170,0,0.1)', info: '#06f', infoSoft: 'rgba(0,102,255,0.1)',
        ng: '#d00', warn: '#d80', brand: '#b33', fontMono: 'monospace', fontSans: 'sans-serif',
      },
      true
    );
    const series = opt.series as Array<{ type: string; markLine?: { label?: { position?: string } } }>;
    const lineSeries = series.find((s) => s.type === 'line');
    expect(lineSeries?.markLine?.label?.position).toBe('insideStartTop');
  });
});
