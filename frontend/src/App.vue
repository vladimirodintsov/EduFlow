<template>
  <div class="shell">
    <header v-if="showChrome" class="topbar">
      <span class="brand">EduFlow</span>
      <nav>
        <router-link to="/schedule">Расписание</router-link>
        <router-link to="/students">Ученики</router-link>
      </nav>
      <span class="spacer" />
      <span v-if="auth.tutor?.name" class="who">{{ auth.tutor.name }}</span>
      <button class="btn btn-sm" @click="logout">Выйти</button>
    </header>
    <router-view />
  </div>
</template>

<script setup>
import { computed } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useAuthStore } from './stores/auth'

const route = useRoute()
const router = useRouter()
const auth = useAuthStore()

const showChrome = computed(() => route.path !== '/login')

function logout() {
  auth.logout()
  router.push('/login')
}
</script>
