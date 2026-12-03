<script setup lang="ts">
import { ref } from 'vue';
import { useRouter } from 'vue-router';
import { Lock, User, ArrowLeftRight } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import UiButton from '@/components/ui/UiButton.vue';

const router = useRouter();
const auth = useAuthStore();

const username = ref('admin');
const password = ref('');
const submitting = ref(false);
const errorMessage = ref('');

async function handleSubmit(): Promise<void> {
  errorMessage.value = '';
  if (!username.value.trim() || !password.value) {
    errorMessage.value = '请输入用户名和密码';
    return;
  }

  submitting.value = true;
  try {
    if (auth.needsSetup) {
      await auth.setupAdmin(username.value.trim(), password.value);
    } else {
      await auth.login(username.value.trim(), password.value);
    }
    await router.replace({ name: 'projects' });
  } catch (err) {
    errorMessage.value = err instanceof Error ? err.message : '认证失败';
  } finally {
    submitting.value = false;
  }
}

function backToLegacy(): void {
  window.location.assign('/index.html');
}
</script>

<template>
  <div class="flex h-full w-full items-center justify-center bg-bg p-4">
    <div class="w-full max-w-sm rounded-lg border border-border bg-surface p-6 shadow-xl">
      <div class="mb-5 flex items-center justify-between">
        <div class="flex items-center gap-2">
          <span class="size-3 rounded-sm bg-brand inline-block" />
          <h1 class="text-base font-semibold text-fg">ClearVision Studio</h1>
        </div>
        <UiButton variant="ghost" size="xs" @click="backToLegacy">
          <ArrowLeftRight class="size-3" />
          旧入口
        </UiButton>
      </div>

      <p class="mb-4 text-xs text-fg-muted">
        {{ auth.needsSetup ? '首次启动：请创建首个系统管理员账号。' : '请登录以访问工程与流程工作台（与旧入口共享会话）。' }}
      </p>

      <form class="space-y-3" @submit.prevent="handleSubmit">
        <div class="space-y-1">
          <label for="studio-login-username" class="text-xs font-medium text-fg-muted">用户名</label>
          <div class="relative">
            <User class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
            <input
              id="studio-login-username"
              v-model="username"
              type="text"
              autocomplete="username"
              class="h-8 w-full rounded border border-border bg-bg pl-8 pr-2.5 text-xs text-fg focus:border-action focus:outline-none"
            />
          </div>
        </div>

        <div class="space-y-1">
          <label for="studio-login-password" class="text-xs font-medium text-fg-muted">密码</label>
          <div class="relative">
            <Lock class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
            <input
              id="studio-login-password"
              v-model="password"
              type="password"
              autocomplete="current-password"
              class="h-8 w-full rounded border border-border bg-bg pl-8 pr-2.5 text-xs text-fg focus:border-action focus:outline-none"
            />
          </div>
        </div>

        <div v-if="errorMessage" class="rounded border border-ng/40 bg-ng-soft px-2.5 py-1.5 text-xs text-ng">
          {{ errorMessage }}
        </div>

        <UiButton type="submit" variant="primary" size="md" class="w-full" :disabled="submitting">
          {{ submitting ? '处理中...' : auth.needsSetup ? '初始化管理员并进入' : '登录' }}
        </UiButton>
      </form>
    </div>
  </div>
</template>
