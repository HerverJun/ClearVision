import MarkdownIt from 'markdown-it';
import { escapeHtml } from '@/lib/agentV2Format';
import { pushToast } from '@/lib/toast';

const copyResetTimers = new WeakMap<HTMLButtonElement, number>();

/**
 * 流式输出防抖：检测未闭合的 CommonMark 围栏代码块并临时补齐闭合行，
 * 避免 SSE 逐 token 到达期间整段代码块反复闪烁回退为普通文本。
 */
export function closeUnbalancedFences(source: string): string {
  const lines = source.split(/\r?\n/);
  let openChar: '`' | '~' | null = null;
  let openLen = 0;

  for (const line of lines) {
    if (!openChar) {
      const openMatch = line.match(/^[ ]{0,3}(`{3,}|~{3,})(.*)$/);
      if (openMatch) {
        const marker = openMatch[1]!;
        const info = openMatch[2] ?? '';
        const ch = marker[0] as '`' | '~';
        if (ch === '`' && info.includes('`')) continue;
        openChar = ch;
        openLen = marker.length;
      }
      continue;
    }

    const closeMatch = line.match(/^[ ]{0,3}(`{3,}|~{3,})[ \t]*$/);
    if (closeMatch && closeMatch[1]![0] === openChar && closeMatch[1]!.length >= openLen) {
      openChar = null;
      openLen = 0;
    }
  }

  if (!openChar) return source;
  const suffix = source.endsWith('\n') ? '' : '\n';
  return `${source}${suffix}${openChar.repeat(openLen)}`;
}

function createSafeMarkdownRenderer() {
  const md = new MarkdownIt({
    html: false,
    linkify: false,
    breaks: true,
    typographer: false,
  });

  const addClassToRule = (ruleName: string, className: string): void => {
    const prev = md.renderer.rules[ruleName];
    md.renderer.rules[ruleName] = (tokens, idx, options, env, self) => {
      tokens[idx]?.attrJoin('class', className);
      return prev ? prev(tokens, idx, options, env, self) : self.renderToken(tokens, idx, options);
    };
  };

  addClassToRule('paragraph_open', 'cv-aiv2-md-p');
  addClassToRule('heading_open', 'cv-aiv2-md-heading');
  addClassToRule('bullet_list_open', 'cv-aiv2-md-list cv-aiv2-md-ul');
  addClassToRule('ordered_list_open', 'cv-aiv2-md-list cv-aiv2-md-ol');
  addClassToRule('blockquote_open', 'cv-aiv2-md-quote');
  addClassToRule('hr', 'cv-aiv2-md-hr');

  md.renderer.rules.code_inline = (tokens, idx) =>
    `<code class="cv-aiv2-inline-code">${escapeHtml(tokens[idx]?.content ?? '')}</code>`;

  const renderCodeBox = (rawCode: string, langRaw?: string): string => {
    const lang = String(langRaw ?? '').trim().split(/\s+/)[0] ?? '';
    const trimmedCode = rawCode.replace(/\n$/, '');
    const langLabel = lang ? escapeHtml(lang) : 'TEXT';
    return [
      `<div class="cv-aiv2-code-wrap">`,
      `<div class="cv-aiv2-code-header">`,
      `<span class="cv-aiv2-code-lang">${langLabel}</span>`,
      `<button type="button" class="cv-aiv2-code-copy" data-cv-copy-code="1">复制</button>`,
      `</div>`,
      `<pre class="cv-aiv2-code-block"><code>${escapeHtml(trimmedCode)}</code></pre>`,
      `</div>`,
    ].join('');
  };

  md.renderer.rules.fence = (tokens, idx) => {
    const token = tokens[idx];
    return renderCodeBox(token?.content ?? '', token?.info ?? '');
  };

  md.renderer.rules.code_block = (tokens, idx) => renderCodeBox(tokens[idx]?.content ?? '');

  // 禁止在 WebView2 桌面端渲染可点击跳转的 <a> 或外链 <img>，防止意外导航与外网请求
  md.renderer.rules.link_open = () => '<span class="cv-aiv2-md-link">';
  md.renderer.rules.link_close = () => '</span>';
  md.renderer.rules.image = (tokens, idx) => {
    const alt = tokens[idx]?.content?.trim() || '图像';
    return `<span class="cv-aiv2-md-img-alt">[${escapeHtml(alt)}]</span>`;
  };

  md.renderer.rules.table_open = () => '<div class="cv-aiv2-md-table-wrap"><table class="cv-aiv2-md-table">';
  md.renderer.rules.table_close = () => '</table></div>';

  return md;
}

const safeMarkdownRenderer = createSafeMarkdownRenderer();

/**
 * 基于 markdown-it (html: false) 的流式安全 Markdown 渲染：
 * 支持 GFM 表格、引用、嵌套列表、未闭合代码块流式防抖与一键复制，禁止原始 HTML 与外链跳转。
 */
export function renderSafeMarkdown(rawText: string | null | undefined): string {
  const source = String(rawText ?? '');
  if (!source.trim()) return '';
  return safeMarkdownRenderer.render(closeUnbalancedFences(source));
}

export async function handleMarkdownCopyClick(event: MouseEvent): Promise<void> {
  const target = event.target as HTMLElement | null;
  const btn = target?.closest?.('[data-cv-copy-code]') as HTMLButtonElement | null;
  if (!btn) return;
  const codeText = btn.closest('.cv-aiv2-code-wrap')?.querySelector('pre code')?.textContent ?? '';
  if (!codeText) return;
  try {
    if (typeof navigator !== 'undefined' && navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(codeText);
    } else {
      throw new Error('Clipboard API unavailable');
    }
    const prevTimer = copyResetTimers.get(btn);
    if (prevTimer !== undefined) {
      window.clearTimeout(prevTimer);
    }
    btn.textContent = '已复制';
    btn.dataset.copied = 'true';
    pushToast('已复制代码片段', 'success');
    const timer = window.setTimeout(() => {
      btn.textContent = '复制';
      delete btn.dataset.copied;
      copyResetTimers.delete(btn);
    }, 1500);
    copyResetTimers.set(btn, timer);
  } catch {
    pushToast('复制失败，请手动选中代码复制', 'warning');
  }
}
