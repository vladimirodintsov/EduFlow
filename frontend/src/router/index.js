import { createRouter, createWebHistory } from 'vue-router'
import { getToken } from '../api/client'
import LoginView from '../views/LoginView.vue'
import StudentsView from '../views/StudentsView.vue'
import ScheduleView from '../views/ScheduleView.vue'

const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/login', name: 'login', component: LoginView, meta: { public: true } },
    { path: '/', redirect: '/schedule' },
    { path: '/students', name: 'students', component: StudentsView },
    { path: '/schedule', name: 'schedule', component: ScheduleView },
  ],
})

// Пустой токен или 401 (см. interceptor в api/client) — на экран логина
router.beforeEach((to) => {
  if (!to.meta.public && !getToken()) return { path: '/login' }
  if (to.path === '/login' && getToken()) return { path: '/schedule' }
})

export default router
