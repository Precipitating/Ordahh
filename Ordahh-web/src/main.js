import { createApp } from 'vue'
import './style.css'
import { createPinia } from 'pinia'
import App from './App.vue'
import router from './router'
import './assets/staff.css'
import './assets/account.css'

createApp(App).use(createPinia()).use(router).mount('#app')
