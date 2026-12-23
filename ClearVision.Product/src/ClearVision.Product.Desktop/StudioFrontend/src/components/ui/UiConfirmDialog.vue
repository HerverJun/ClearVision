<script setup lang="ts">
import { computed } from 'vue';
import { AlertTriangle, HelpCircle, ShieldAlert } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import UiDialog from '@/components/ui/UiDialog.vue';

const props = withDefaults(
  defineProps<{
    open: boolean;
    title: string;
    message: string;
    detail?: string;
    tone?: 'default' | 'warning' | 'danger';
    confirmLabel?: string;
    cancelLabel?: string;
    loading?: boolean;
    testId?: string;
    confirmTestId?: string;
    cancelTestId?: string;
  }>(),
  {
    detail: '',
    tone: 'default',
    confirmLabel: '确认',
    cancelLabel: '取消',
    loading: false,
    testId: 'ui-confirm-dialog',
    confirmTestId: 'btn-confirm-proceed',
    cancelTestId: 'btn-confirm-cancel',
  }
);

const emit = defineEmits<{
  'update:open': [value: boolean];
  confirm: [];
  cancel: [];
}>();

const confirmVariant = computed<'primary' | 'danger'>(() =>
  props.tone === 'danger' ? 'danger' : 'primary'
);

const iconBadgeClass = computed(() => {
  if (props.tone === 'danger') return 'border-ng/30 bg-ng-soft text-ng';
  if (props.tone === 'warning') return 'border-warn/30 bg-warn-soft text-warn';
  return 'border-action/30 bg-action-soft text-action';
});

function handleOpenChange(next: boolean): void {
  if (!next) {
    if (props.loading) return;
    emit('update:open', false);
    emit('cancel');
    return;
  }
  emit('update:open', true);
}

function handleCancel(): void {
  if (props.loading) return;
  emit('update:open', false);
  emit('cancel');
}

function handleConfirm(): void {
  if (props.loading) return;
  emit('confirm');
}
</script>

<template>
  <UiDialog
    :open="open"
    :title="title"
    size="sm"
    :dismissible="!loading"
    :test-id="testId"
    @update:open="handleOpenChange"
  >
    <div class="flex items-start gap-3">
      <div
        class="mt-0.5 grid size-9 shrink-0 place-items-center rounded-lg border"
        :class="iconBadgeClass"
        aria-hidden="true"
      >
        <ShieldAlert v-if="tone === 'danger'" class="size-4.5" />
        <AlertTriangle v-else-if="tone === 'warning'" class="size-4.5" />
        <HelpCircle v-else class="size-4.5" />
      </div>
      <div class="min-w-0 flex-1 space-y-1.5">
        <p class="whitespace-pre-line text-[13px] leading-relaxed text-fg">
          {{ message }}
        </p>
        <p
          v-if="detail"
          class="whitespace-pre-line rounded-md border border-border bg-toolbar/70 px-2.5 py-1.5 text-xs leading-relaxed text-fg-muted"
        >
          {{ detail }}
        </p>
      </div>
    </div>

    <template #footer>
      <UiButton
        variant="secondary"
        size="sm"
        :disabled="loading"
        :data-testid="cancelTestId"
        @click="handleCancel"
      >
        {{ cancelLabel }}
      </UiButton>
      <UiButton
        :variant="confirmVariant"
        size="sm"
        :disabled="loading"
        :data-testid="confirmTestId"
        @click="handleConfirm"
      >
        {{ confirmLabel }}
      </UiButton>
    </template>
  </UiDialog>
</template>
