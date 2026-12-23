import { fileURLToPath, URL } from 'node:url';
import path from 'node:path';
import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';
import tailwindcss from '@tailwindcss/vite';

const rootDir = fileURLToPath(new URL('.', import.meta.url));
const outDir = process.env.VITE_OUT_DIR
  ? path.resolve(process.env.VITE_OUT_DIR)
  : path.resolve(rootDir, '../wwwroot/app');

function resolveVendorChunk(id: string): string | undefined {
  const normalized = id.replace(/\\/g, '/');
  if (!normalized.includes('/node_modules/')) return undefined;
  const pkgPath = normalized.slice(normalized.lastIndexOf('/node_modules/') + '/node_modules/'.length);

  if (
    pkgPath.startsWith('vue/') ||
    pkgPath.startsWith('@vue/') ||
    pkgPath.startsWith('vue-router/') ||
    pkgPath.startsWith('pinia/') ||
    pkgPath.startsWith('@vue/devtools')
  ) {
    return 'vendor-vue';
  }
  if (
    pkgPath.startsWith('reka-ui/') ||
    pkgPath.startsWith('@floating-ui/') ||
    pkgPath.startsWith('@internationalized/')
  ) {
    return 'vendor-reka';
  }
  if (pkgPath.startsWith('lucide-vue-next/')) {
    return 'vendor-icons';
  }
  if (pkgPath.startsWith('zrender/')) {
    return 'vendor-zrender';
  }
  if (
    pkgPath.startsWith('echarts/') ||
    pkgPath.startsWith('vue-echarts/') ||
    pkgPath.startsWith('resize-detector/')
  ) {
    return 'vendor-echarts';
  }
  if (
    pkgPath.startsWith('@vue-flow/') ||
    pkgPath.startsWith('@dagrejs/') ||
    pkgPath.startsWith('d3-')
  ) {
    return 'vendor-flow';
  }
  if (
    pkgPath.startsWith('markdown-it/') ||
    pkgPath.startsWith('mdurl/') ||
    pkgPath.startsWith('uc.micro/') ||
    pkgPath.startsWith('linkify-it/') ||
    pkgPath.startsWith('entities/')
  ) {
    return 'vendor-markdown';
  }
  if (pkgPath.startsWith('@tanstack/')) {
    return 'vendor-table';
  }
  return undefined;
}

export default defineConfig({
  base: '/app/',
  plugins: [vue(), tailwindcss()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  server: {
    port: 5173,
    strictPort: true,
    fs: {
      allow: [rootDir],
    },
  },
  build: {
    outDir,
    emptyOutDir: true,
    manifest: true,
    sourcemap: false,
    target: 'es2022',
    rollupOptions: {
      output: {
        manualChunks: resolveVendorChunk,
      },
    },
  },
});
