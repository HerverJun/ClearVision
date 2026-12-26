import { reactive, readonly } from 'vue';
import { getCurrentTheme, type StudioTheme } from '@/lib/theme';

export type DesktopAppAction = 'forceReload' | 'clearCache' | 'openDevTools';

interface ClearVisionDesktopChromeStartup {
  enabled?: boolean;
  supportsNativeDragRegion?: boolean;
  isDebug?: boolean;
}

interface ClearVisionStartupGlobal {
  hostKind?: string;
  desktopChrome?: ClearVisionDesktopChromeStartup;
}

interface DesktopWindowBridgeState {
  isDesktopHost: boolean;
  isMaximized: boolean;
  isActive: boolean;
  isDebug: boolean;
  supportsNativeDragRegion: boolean;
}

function readStartupGlobal(): ClearVisionStartupGlobal | undefined {
  if (typeof window === 'undefined') return undefined;
  return (window as unknown as { __CLEARVISION_STARTUP__?: ClearVisionStartupGlobal }).__CLEARVISION_STARTUP__;
}

function detectDesktopHost(): boolean {
  if (typeof window === 'undefined') return false;
  const startup = readStartupGlobal();
  if (startup?.hostKind === 'desktop-webview2') {
    return startup.desktopChrome?.enabled !== false;
  }
  return false;
}

const initialStartup = readStartupGlobal();

const state = reactive<DesktopWindowBridgeState>({
  isDesktopHost: detectDesktopHost(),
  isMaximized: false,
  isActive: true,
  isDebug: Boolean(initialStartup?.desktopChrome?.isDebug),
  supportsNativeDragRegion: Boolean(initialStartup?.desktopChrome?.supportsNativeDragRegion),
});

let bridgeBound = false;

function getWebViewPostMessage(): ((message: unknown) => void) | null {
  if (typeof window === 'undefined') return null;
  const webview = (window as unknown as { chrome?: { webview?: { postMessage?: (msg: unknown) => void } } }).chrome
    ?.webview;
  return typeof webview?.postMessage === 'function' ? webview.postMessage.bind(webview) : null;
}

function postDesktopWindowCommand(messageType: string, payload?: Record<string, unknown>): boolean {
  if (!state.isDesktopHost) return false;
  const postMessage = getWebViewPostMessage();
  if (!postMessage) return false;
  try {
    postMessage(payload ? { messageType, payload } : { messageType });
    return true;
  } catch {
    return false;
  }
}

function handleHostMessage(event: Event): void {
  const data = (event as MessageEvent<unknown>).data;
  if (!data || typeof data !== 'object') return;
  const envelope = data as { messageType?: unknown; type?: unknown; payload?: unknown };
  const msgType = envelope.messageType ?? envelope.type;
  if (msgType !== 'desktopWindow:stateChanged') return;
  if (!envelope.payload || typeof envelope.payload !== 'object') return;

  const payload = envelope.payload as Record<string, unknown>;
  if (typeof payload.isMaximized === 'boolean') {
    state.isMaximized = payload.isMaximized;
  }
  if (typeof payload.isActive === 'boolean') {
    state.isActive = payload.isActive;
  }
  if (typeof payload.isDebug === 'boolean') {
    state.isDebug = payload.isDebug;
  }
  if (typeof payload.supportsNativeDragRegion === 'boolean') {
    state.supportsNativeDragRegion = payload.supportsNativeDragRegion;
  }
}

function handleThemeChanged(event: Event): void {
  const detailTheme = (event as CustomEvent<{ theme?: StudioTheme }>).detail?.theme;
  syncDesktopWindowTheme(detailTheme ?? getCurrentTheme());
}

/**
 * 幂等初始化桌面窗口状态监听与主题联动（在纯浏览器环境下自动静默空转）。
 */
export function initDesktopWindowBridge(): void {
  if (typeof window === 'undefined') return;
  state.isDesktopHost = detectDesktopHost();
  const startup = readStartupGlobal();
  if (startup?.desktopChrome) {
    state.isDebug = Boolean(startup.desktopChrome.isDebug);
    state.supportsNativeDragRegion = Boolean(startup.desktopChrome.supportsNativeDragRegion);
  }
  if (!state.isDesktopHost || bridgeBound) return;

  bridgeBound = true;
  const webview = (window as unknown as {
    chrome?: { webview?: { addEventListener?: (type: string, fn: (e: Event) => void) => void } };
  }).chrome?.webview;
  webview?.addEventListener?.('message', handleHostMessage);
  window.addEventListener('cv:theme-changed', handleThemeChanged);

  syncDesktopWindowTheme(getCurrentTheme());
  postDesktopWindowCommand('desktopWindow:getState');
}

/**
 * 供测试重置模块级状态，避免用例间泄漏。
 */
export function resetDesktopWindowBridgeForTests(): void {
  if (typeof window !== 'undefined' && bridgeBound) {
    const webview = (window as unknown as {
      chrome?: { webview?: { removeEventListener?: (type: string, fn: (e: Event) => void) => void } };
    }).chrome?.webview;
    webview?.removeEventListener?.('message', handleHostMessage);
    window.removeEventListener('cv:theme-changed', handleThemeChanged);
  }
  bridgeBound = false;
  const startup = readStartupGlobal();
  state.isDesktopHost = detectDesktopHost();
  state.isMaximized = false;
  state.isActive = true;
  state.isDebug = Boolean(startup?.desktopChrome?.isDebug);
  state.supportsNativeDragRegion = Boolean(startup?.desktopChrome?.supportsNativeDragRegion);
}

export function syncDesktopWindowTheme(theme: StudioTheme): boolean {
  return postDesktopWindowCommand('desktopWindow:syncTheme', { theme });
}

export function minimizeDesktopWindow(): boolean {
  return postDesktopWindowCommand('desktopWindow:minimize');
}

export function toggleMaximizeDesktopWindow(): boolean {
  return postDesktopWindowCommand('desktopWindow:toggleMaximize');
}

export function closeDesktopWindow(): boolean {
  return postDesktopWindowCommand('desktopWindow:close');
}

export function startDesktopWindowDrag(): boolean {
  return postDesktopWindowCommand('desktopWindow:startDrag');
}

export function showDesktopSystemMenu(): boolean {
  return postDesktopWindowCommand('desktopWindow:showSystemMenu');
}

export function invokeDesktopAppAction(action: DesktopAppAction): boolean {
  return postDesktopWindowCommand('desktopWindow:appAction', { action });
}

function isInteractiveDragTarget(target: EventTarget | null): boolean {
  if (!(target instanceof Element)) return false;
  return Boolean(
    target.closest(
      '.cv-window-no-drag, button, a, input, select, textarea, [role="button"], [role="menuitem"], [contenteditable="true"]'
    )
  );
}

/**
 * 仅在旧版 WebView2 Runtime 不支持 CSS app-region: drag 时接管拖拽/双击最大化/右键系统菜单。
 */
export function handleFallbackTitlebarMouseDown(event: MouseEvent): void {
  if (!state.isDesktopHost || state.supportsNativeDragRegion) return;
  if (event.button !== 0 || event.detail >= 2 || isInteractiveDragTarget(event.target)) return;
  event.preventDefault();
  startDesktopWindowDrag();
}

export function handleFallbackTitlebarDblClick(event: MouseEvent): void {
  if (!state.isDesktopHost || state.supportsNativeDragRegion) return;
  if (isInteractiveDragTarget(event.target)) return;
  event.preventDefault();
  toggleMaximizeDesktopWindow();
}

export function handleFallbackTitlebarContextMenu(event: MouseEvent): void {
  if (!state.isDesktopHost || state.supportsNativeDragRegion) return;
  if (isInteractiveDragTarget(event.target)) return;
  event.preventDefault();
  showDesktopSystemMenu();
}

export function useDesktopWindow() {
  initDesktopWindowBridge();
  return {
    state: readonly(state),
    minimize: minimizeDesktopWindow,
    toggleMaximize: toggleMaximizeDesktopWindow,
    close: closeDesktopWindow,
    invokeAppAction: invokeDesktopAppAction,
    syncTheme: syncDesktopWindowTheme,
    onDragMouseDown: handleFallbackTitlebarMouseDown,
    onDragDblClick: handleFallbackTitlebarDblClick,
    onDragContextMenu: handleFallbackTitlebarContextMenu,
  };
}
