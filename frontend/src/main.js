import { createApp } from 'vue'
import { createPinia } from 'pinia'
import App from './App.vue'
import router from './router'
import './styles.css'
import './assets/tokens.css'
import './accounts.css'

try { localStorage.removeItem('eduflow_admin_token') } catch { /* Storage may be disabled. */ }

const app = createApp(App)

app.use(createPinia())
app.use(router)

app.mount('#app')
import './cabinet.css'
