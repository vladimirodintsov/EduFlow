<script setup>
import { ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useAuthStore } from './stores/auth'
import { errMsg } from './api/client'
import logo from './assets/eduflow-logo.webp'

const navigation = [
  ['/', 'Главная', 'M3 10 12 3l9 7v11h-6v-7H9v7H3Z'],
  ['/schedule', 'Расписание', 'M3 5h18v16H3zM7 3v4m10-4v4M3 10h18M7 14h2m3 0h2m-7 3h2'],
  ['/students', 'Ученики', 'M14 8a4 4 0 1 1-8 0 4 4 0 1 1 8 0M3 20a7 6 0 0 1 14 0m0-15a4 4 0 0 1 0 7m1 3q4 1 4 5'],
  ['/analytics', 'Заработок', 'M3 3v18h18M7 16v-4m5 4V6m5 10V9'],
  ['/settings', 'Настройки', 'M3 7h4m4 0h10M3 17h10m4 0h4M11 7a2 2 0 1 1-4 0 2 2 0 1 1 4 0M17 17a2 2 0 1 1-4 0 2 2 0 1 1 4 0'],
]
const auth = useAuthStore()
const route = useRoute()
const router = useRouter()
const error = ref('')
auth.connect(() => { if (!route.meta.public) void router.replace('/login') })

async function logout() {
  error.value = ''
  try {
    await auth.logout()
    await router.replace('/login')
  } catch (e) { error.value = errMsg(e) }
}
async function retry() {
  error.value = ''
  try {
    await auth.ensure()
    if (!auth.profile) await router.replace('/login')
  } catch (e) { error.value = errMsg(e) }
}
</script>

<template>
  <div class="shell account-shell" :class="{ cabinet: !route.meta.public && auth.profile }">
    <header v-if="!route.meta.public && auth.profile" class="mast">
      <RouterLink class="account-brand" to="/"><img :src="logo" alt="" /> EduFlow</RouterLink>
      <nav aria-label="Кабинет">
        <RouterLink v-for="[path, title, icon] in auth.activeWorkspace ? navigation : navigation.slice(-1)"
          :key="path" :to="path" :title="title" :aria-label="title"
          :class="{ current: route.path === path || route.path.startsWith(path + '/') }">
          <svg aria-hidden="true" width="21" height="21" viewBox="0 0 24 24" fill="none" stroke="currentColor"
            stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path :d="icon" /></svg>
          <span>{{ title }}</span>
        </RouterLink>
      </nav>
      <RouterLink v-if="auth.activeWorkspace" class="workspace-label" to="/settings">{{ auth.activeWorkspace.name }}</RouterLink>
      <button class="btn" :disabled="auth.busy" @click="logout">Выйти</button>
    </header>
    <p v-if="error || (!route.meta.public && auth.feedback)" class="account-feedback" role="alert">{{ error || auth.feedback }}</p>
    <RouterView v-if="route.meta.public || (auth.profile && (!route.meta.workspace || auth.activeWorkspace))"
      :key="route.path + ':' + (route.meta.public ? '' : route.meta.workspace ? auth.epoch : auth.profile?.userId || '')" />
    <main v-else-if="auth.busy" class="account-page" role="status">Обновляем сессию…</main>
    <main v-else class="account-page">
      <h1>Проверка сессии</h1>
      <button class="btn" @click="retry">Повторить проверку</button>
      <RouterLink to="/settings">К выбору пространства</RouterLink>
    </main>
  </div>
</template>
