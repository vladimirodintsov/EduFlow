<script setup>
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { account, errMsg } from '../api/client'
import { finishTelegram, startTelegram, takeFragment } from '../api/telegram'
import { useAuthStore } from '../stores/auth'
import logo from '../assets/eduflow-logo.webp'

const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const mode = route.name
const titles = {
  login: 'Вход в аккаунт', register: 'Регистрация', forgot: 'Восстановление доступа',
  verify: 'Подтверждение Email', reset: 'Новый пароль', callback: 'Вход через Telegram',
  'telegram-popup': 'Подтверждение Telegram',
}
const email = ref('')
const password = ref('')
const proof = ref('')
const status = ref('')
const error = ref('')
const busy = ref(false)
const isChallenge = mode === 'verify' || mode === 'reset'
const fields = isChallenge || mode === 'callback' ? takeFragment() : new URLSearchParams()
const token = fields.get('token')
const popupChannel = mode === 'telegram-popup' ? route.query.channel : null
const title = computed(() => proof.value ? 'Привязка Telegram' : titles[mode])

async function run(action) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  status.value = ''
  try { await action() } catch (e) {
    error.value = errMsg(e, 'Ссылка или подтверждение недействительны. Начните действие заново.')
  } finally {
    password.value = ''
    busy.value = false
  }
}

function submit() {
  return run(async () => {
    if (mode === 'login') {
      await auth.login(email.value, password.value)
      await router.replace('/settings')
    } else if (mode === 'register' || mode === 'forgot') {
      await account('POST', mode === 'register' ? '/auth/register' : '/auth/forgot-password',
        { email: email.value }, { session: false })
      status.value = 'Если адрес подходит для этого действия, письмо придёт на указанную почту. Откройте ссылку в этом браузере.'
    } else if (isChallenge) {
      const data = { token, password: password.value }
      if (mode === 'verify') await account('POST', '/auth/confirm-email', data, { session: false })
      else await auth.transition(() => account('POST', '/auth/reset-password', data, { session: false }))
      status.value = mode === 'verify' ? 'Email подтверждён. Теперь можно войти.' : 'Пароль сохранён. Войдите с новым паролем.'
    } else if (proof.value) {
      const { data } = await account('POST', '/auth/methods/email/reauthenticate', { password: password.value })
      await auth.transition(() => account('POST', '/auth/methods/telegram/confirm', {
        proof: proof.value, freshProof: data.proof,
      }))
      proof.value = ''
      await router.replace('/settings/security')
    }
  })
}

onMounted(() => {
  if (mode === 'callback') void run(async () => {
    const result = await finishTelegram(fields, auth)
    if (result.purpose === 'link') proof.value = result.proof
    else if (result.purpose === 'reauthenticate') {
      if (!/^[0-9a-f-]{36}$/i.test(result.channel || '')) throw new Error('Missing proof channel')
      const channel = new BroadcastChannel('eduflow-proof-' + result.channel)
      channel.postMessage(result.proof)
      channel.close()
      status.value = 'Telegram подтверждён. Вернитесь в окно настроек.'
      window.close()
    } else await router.replace('/settings')
  })
  if (mode === 'telegram-popup') {
    if (/^[0-9a-f-]{36}$/i.test(popupChannel || ''))
      void run(() => startTelegram('reauthenticate', undefined, popupChannel))
    else error.value = 'Откройте подтверждение из настроек безопасности.'
  }
})
</script>

<template>
  <main class="auth-layout">
    <aside class="auth-brand-panel" aria-label="EduFlow">
      <img :src="logo" alt="EduFlow" />
      <p>Рабочее пространство преподавателя</p>
    </aside>
    <section class="account-card auth-card" aria-labelledby="auth-title" :aria-busy="busy">
      <img class="auth-mobile-logo" :src="logo" alt="EduFlow" />
      <h1 id="auth-title">{{ title }}</h1>
      <p v-if="auth.expired && mode === 'login'" role="status">Сессия истекла. Войдите снова.</p>
      <p v-if="error" class="account-error" role="alert">{{ error }}</p>
      <p v-if="status" class="account-success" role="status">{{ status }}</p>
      <p v-if="busy" role="status">Выполняем запрос…</p>

      <form v-if="!status && (['login','register','forgot'].includes(mode) || token || proof)"
        class="account-form" @submit.prevent="submit">
        <label v-if="['login','register','forgot'].includes(mode)">Email
          <input v-model.trim="email" type="email" autocomplete="email" required maxlength="254" />
        </label>
        <label v-if="mode === 'login' || isChallenge || proof">
          {{ isChallenge ? 'Новый пароль' : 'Пароль' }}
          <input v-model="password" type="password" :autocomplete="isChallenge ? 'new-password' : 'current-password'"
            :minlength="isChallenge ? 12 : undefined" maxlength="256" required />
        </label>
        <p v-if="isChallenge" class="hint">Не меньше 12 символов.</p>
        <RouterLink v-if="mode === 'login'" class="auth-help" to="/forgot">Забыли пароль?</RouterLink>
        <button class="btn btn-primary" :disabled="busy">
          {{ mode === 'login' ? 'Войти' : mode === 'register' || mode === 'forgot' ? 'Отправить письмо' : proof ? 'Подтвердить привязку' : 'Сохранить пароль' }}
        </button>
      </form>
      <p v-if="isChallenge && !token" role="alert">Ссылка неполная. Запросите новое письмо.</p>
      <div v-if="['login','register','forgot'].includes(mode)" class="auth-alternative">
        <button class="btn" :disabled="busy" @click="run(() => startTelegram(mode === 'forgot' ? 'recovery' : 'login'))">
          {{ mode === 'forgot' ? 'Восстановить через Telegram' : 'Войти через Telegram' }}
        </button>
      </div>
      <div class="auth-links">
        <RouterLink v-if="mode === 'login' || mode === 'verify'" to="/register">Зарегистрироваться</RouterLink>
        <RouterLink v-if="mode === 'reset'" to="/forgot">Запросить новую ссылку</RouterLink>
        <RouterLink v-if="mode !== 'login' && mode !== 'telegram-popup'" to="/login">Ко входу</RouterLink>
      </div>
    </section>
  </main>
</template>
