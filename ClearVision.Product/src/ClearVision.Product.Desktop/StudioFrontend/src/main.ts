import { createApp } from 'vue';
import { createPinia } from 'pinia';
import App from './App.vue';
import { router } from './router';
import { initUiStyle } from './lib/uiStyle';
import './styles/main.css';

initUiStyle();

const app = createApp(App);
app.config.errorHandler = (err, _instance, info) => {
  console.error('[StudioFrontend] Unhandled Vue error:', err, info);
};
app.use(createPinia());
app.use(router);
app.mount('#app');

const splash = document.getElementById('cv-boot-splash');
if (splash) {
  requestAnimationFrame(() => {
    splash.classList.add('cv-boot-done');
    window.setTimeout(() => splash.remove(), 220);
  });
}
