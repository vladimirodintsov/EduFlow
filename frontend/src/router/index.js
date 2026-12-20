import { createRouter, createWebHistory } from 'vue-router'
import { useAuthStore } from '../stores/auth'
import LoginView from '../views/LoginView.vue'
import SettingsView from '../views/SettingsView.vue'

const publicRoutes = [
  ['/login', 'login'], ['/register', 'register'], ['/forgot', 'forgot'], ['/verify', 'verify'],
  ['/reset', 'reset'], ['/auth/callback', 'callback'], ['/auth/telegram', 'telegram-popup'],
]

const router = createRouter({
  history: createWebHistory(),
  routes: [
    ...publicRoutes.map(([path, name]) => ({ path, name, component: LoginView, meta: { public: true } })),
    { path: '/', component: () => import('../views/OverviewView.vue'), meta: { workspace: true } },
    { path: '/analytics', component: () => import('../views/OverviewView.vue'), meta: { workspace: true, analytics: true } },
    { path: '/students/:id', component: () => import('../views/StudentsView.vue'), meta: { workspace: true } },
    { path: '/settings', component: SettingsView },
    { path: '/settings/security', component: SettingsView },
    { path: '/settings/email/confirm', component: SettingsView },
    { path: '/students', component: () => import('../views/StudentsView.vue'), meta: { workspace: true } },
    { path: '/schedule', component: () => import('../views/ScheduleView.vue'), meta: { workspace: true } },
    { path: '/:pathMatch(.*)*', redirect: '/' },
  ],
})

router.beforeEach(async (to) => {
  if (to.meta.public) return
  const auth = useAuthStore()
  try { await auth.ensure() } catch { return }
  if (!auth.profile) return { name: 'login' }
  if (to.meta.workspace && !auth.activeWorkspace) return '/settings'
})

export default router
