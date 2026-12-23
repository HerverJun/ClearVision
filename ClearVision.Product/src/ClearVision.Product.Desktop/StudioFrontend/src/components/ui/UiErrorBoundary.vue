<script setup lang="ts">
import { onErrorCaptured, ref, watch } from 'vue';
import { AlertTriangle, Copy, Home, RotateCcw } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import { pushToast } from '@/lib/toast';

const props = defineProps<{
  resetKey?: string | number;
  showHomeAction?: boolean;
}>();

const emit = defineEmits<{
  'go-home': [];
}>();

interface CapturedViewError {
  message: string;
  info: string;
  stack: string;
}

const capturedError = ref<CapturedViewError | null>(null);
const retryCount = ref(0);

function normalizeError(err: unknown): { message: string; stack: string } {
  if (err instanceof Error) {
    return {
      message: err.message || err.name || '视图发生未预期的渲染异常',
      stack: err.stack ?? '',
    };
  }
  return {
    message: typeof err === 'string' && err.trim() ? err.trim() : '视图发生未预期的渲染异常',
    stack: '',
  };
}

function reset(): void {
  capturedError.value = null;
  retryCount.value += 1;
}

onErrorCaptured((err, _instance, info) => {
  const normalized = normalizeError(err);
  capturedError.value = {
    message: normalized.message,
    info: info || 'render',
    stack: normalized.stack,
  };
  console.error('[StudioFrontend] View error captured:', err, info);
  return false;
});

watch(
  () => props.resetKey,
  () => {
    if (capturedError.value) {
      reset();
    }
  }
);

async function copyDiagnostics(): Promise<void> {
  if (!capturedError.value) return;
  const lines = [
    `[ClearVision Studio Error]`,
    `Location: ${String(props.resetKey ?? '')}`,
    `Stage: ${capturedError.value.info}`,
    `Message: ${capturedError.value.message}`,
    capturedError.value.stack ? `\n${capturedError.value.stack}` : '',
  ].filter(Boolean);
  try {
    await navigator.clipboard.writeText(lines.join('\n'));
    pushToast('已复制错误诊断信息', 'success');
  } catch {
    pushToast('复制失败，请查看开发者控制台日志', 'warning');
  }
}

defineExpose({ reset });
</script>

<template>
  <div
    v-if="capturedError"
    class="flex h-full min-h-[280px] w-full items-center justify-center p-6"
    data-testid="ui-error-boundary"
    role="alert"
  >
    <div class="w-full max-w-lg rounded-[10px] border border-ng/30 bg-surface p-5 cv-shadow-card">
      <div class="flex items-start gap-3">
        <div class="mt-0.5 grid size-9 shrink-0 place-items-center rounded-lg bg-ng-soft text-ng">
          <AlertTriangle class="size-5" />
        </div>
        <div class="min-w-0 flex-1">
          <h2 class="text-sm font-semibold text-fg">当前视图渲染出现异常</h2>
          <p class="mt-1 text-xs leading-relaxed text-fg-muted">
            已隔离当前页面故障，左侧导航与其他工作区不受影响。你可以尝试重新渲染或返回工程页。
          </p>
        </div>
      </div>

      <div
        class="mt-4 max-h-32 overflow-y-auto rounded-md border border-border bg-toolbar px-3 py-2 font-mono text-xs break-all text-ng-soft-fg"
        data-testid="error-boundary-message"
      >
        {{ capturedError.message }}
      </div>

      <div class="mt-4 flex flex-wrap items-center justify-end gap-2">
        <UiButton variant="ghost" size="sm" data-testid="btn-error-copy" @click="copyDiagnostics">
          <Copy class="size-3.5" />
          <span>复制诊断信息</span>
        </UiButton>
        <UiButton
          v-if="showHomeAction"
          variant="secondary"
          size="sm"
          data-testid="btn-error-home"
          @click="emit('go-home')"
        >
          <Home class="size-3.5" />
          <span>返回工程页</span>
        </UiButton>
        <UiButton variant="primary" size="sm" data-testid="btn-error-retry" @click="reset">
          <RotateCcw class="size-3.5" />
          <span>重试渲染</span>
        </UiButton>
      </div>
    </div>
  </div>
  <div v-else :key="retryCount" class="h-full min-h-0 w-full">
    <slot />
  </div>
</template>
