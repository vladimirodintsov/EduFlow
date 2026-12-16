<template>
  <div class="login-wrap">
    <form class="login-card" @submit.prevent="submit">
      <h1>EduFlow · кабинет преподавателя</h1>
      <p class="hint" style="margin-top: 0">Введите админ-токен (X-Admin-Token).</p>

      <div v-if="error" class="alert alert-error">{{ error }}</div>

      <div class="field">
        <label for="token">Токен</label>
        <input id="token" v-model.trim="token" type="password" autocomplete="current-password"
               placeholder="change-me-admin" autofocus />
      </div>

      <button class="btn btn-primary" type="submit" :disabled="!token || busy" style="width: 100%">
        {{ busy ? 'Проверяем…' : 'Войти' }}
      </button>
    </form>
  </div>
</template>

<script setup>
import { ref } from 'vue'
import { useRouter } from 'vue-router'
import { useAuthStore } from '../stores/auth'
import { errMsg } from '../api/client'

const router = useRouter()
const auth = useAuthStore()

const token = ref('')
const busy = ref(false)
const error = ref('')

async function submit() {
  busy.value = true
  error.value = ''
  try {
    await auth.login(token.value)
    router.push('/schedule')
  } catch (e) {
    auth.logout()
    error.value = e?.response?.status === 401 ? 'Неверный токен' : errMsg(e, 'Сервер недоступен')
  } finally {
    busy.value = false
  }
}
</script>
