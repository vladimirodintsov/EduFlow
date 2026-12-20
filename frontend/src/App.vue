<script setup>
import { ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useAuthStore } from './stores/auth'
import { errMsg } from './api/client'
import logo from './assets/eduflow-logo.webp'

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
  <div class="shell account-shell">
    <header v-if="!route.meta.public && auth.profile" class="account-header">
      <RouterLink class="account-brand" to="/settings"><img :src="logo" alt="" /> EduFlow</RouterLink>
      <nav aria-label="Кабинет">
        <RouterLink to="/settings">Настройки</RouterLink>
        <template v-if="auth.activeWorkspace">
          <RouterLink to="/schedule">Расписание</RouterLink>
          <RouterLink to="/students">Ученики</RouterLink>
        </template>
      </nav>
      <RouterLink v-if="auth.activeWorkspace" class="workspace-label" to="/settings">
        {{ auth.activeWorkspace.name }}
      </RouterLink>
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
