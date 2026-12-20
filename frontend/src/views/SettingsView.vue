<script setup>
import TutorSettings from '../components/TutorSettings.vue'
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useAuthStore } from '../stores/auth'
import { account, errMsg } from '../api/client'
import { startTelegram, takeFragment } from '../api/telegram'

const auth = useAuthStore()
const route = useRoute()
const router = useRouter()
const methods = ref(null)
const devices = ref(null)
const error = ref('')
const status = ref('')
const busy = ref(false)
const name = ref('')
const member = ref(auth.profile.activeMembershipId || '')
const email = ref('')
const password = ref('')
const freshProof = ref('')
const action = ref('')
const pendingDevice = ref(null)
const confirmEmail = route.path === '/settings/email/confirm'
const token = confirmEmail ? takeFragment().get('token') : null
const security = computed(() => route.path !== '/settings')
const channelId = ref(crypto.randomUUID())
let proofChannel

function prepareTelegram() {
  freshProof.value = ''
  proofChannel?.close()
  proofChannel = new BroadcastChannel('eduflow-proof-' + channelId.value)
  proofChannel.onmessage = ({ data }) => {
    if (typeof data !== 'string' || data.length !== 64) return
    freshProof.value = data
    proofChannel.close()
    status.value = 'Telegram подтверждён. Завершите действие.'
  }
  status.value = 'Подтвердите Telegram в новой вкладке.'
}

onUnmounted(() => {
  proofChannel?.close()
  freshProof.value = ''
  password.value = ''
})

async function run(operation) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  status.value = ''
  try { await operation() } catch (e) { error.value = errMsg(e) }
  finally { busy.value = false }
}

async function load() {
  if (!security.value) return
  const [m, d] = await Promise.all([account('GET', '/auth/methods'), account('GET', '/sessions')])
  methods.value = m.data
  devices.value = d.data
}
onMounted(() => run(load))

function choose(next) {
  proofChannel?.close()
  channelId.value = crypto.randomUUID()
  action.value = next
  error.value = ''
  status.value = ''
  freshProof.value = ''
  password.value = ''
}

async function createWorkspace() {
  const result = await auth.create(name.value)
  const created = auth.profile?.memberships.find(m => m.tenantId === result?.data.tenantId)
  if (created && created.membershipId !== auth.profile.activeMembershipId)
    await auth.select(created.membershipId)
}

async function emailProof() {
  try {
    const { data } = await account('POST', '/auth/methods/email/reauthenticate', { password: password.value })
    return data.proof
  } finally { password.value = '' }
}

async function credentialAction() {
  if (action.value === 'link-telegram') {
    await startTelegram('link', await emailProof())
  } else if (action.value === 'unlink-telegram') {
    const proof = await emailProof()
    await auth.transition(() => account('POST', '/auth/methods/telegram/unlink', { proof }))
  } else if (action.value === 'link-email') {
    await account('POST', '/auth/methods/email/start', { email: email.value, freshProof: freshProof.value })
    status.value = 'Если адрес подходит, письмо придёт на указанную почту. Откройте ссылку в этом браузере.'
  } else if (action.value === 'unlink-email') {
    const proof = freshProof.value
    await auth.transition(() => account('POST', '/auth/methods/email/unlink', { proof }))
  }
}

async function finishEmail() {
  const data = { token, password: password.value, freshProof: freshProof.value }
  password.value = ''
  await auth.transition(() => account('POST', '/auth/methods/email/confirm', data))
  await router.replace('/settings/security')
}

async function revoke() {
  const device = pendingDevice.value
  await auth.revoke(device)
  pendingDevice.value = null
  if (device.current) await router.replace('/login')
  else {
    await load()
    status.value = 'Сессия завершена.'
  }
}

function formatDate(value) {
  return new Intl.DateTimeFormat('ru', { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(value))
}
</script>

<template>
  <main class="account-page">
    <h1>Настройки</h1>
    <nav class="account-tabs" aria-label="Разделы настроек">
      <RouterLink to="/settings">Рабочее пространство</RouterLink>
      <RouterLink to="/settings/security">Безопасность аккаунта</RouterLink>
    </nav>
    <p v-if="error" class="account-error" role="alert">{{ error }}</p>
    <p v-if="status" class="account-success" role="status">{{ status }}</p>
    <p v-if="busy" role="status">Выполняем запрос…</p>

    <TutorSettings v-if="!security && auth.activeWorkspace" :key="auth.epoch" style="margin-bottom: var(--gap)" />
    <section v-if="!security" class="account-card" aria-labelledby="workspace-title">
      <h2 id="workspace-title">Рабочее пространство</h2>
      <p v-if="auth.activeWorkspace">Сейчас выбрано: <strong>{{ auth.activeWorkspace.name }}</strong></p>
      <form v-if="auth.profile.memberships.length" class="account-form" @submit.prevent="run(() => auth.select(member))">
        <label>Доступные пространства
          <select v-model="member" required>
            <option disabled value="">Выберите пространство</option>
            <option v-for="m in auth.profile.memberships" :key="m.membershipId" :value="m.membershipId"
              :disabled="m.role !== 'Owner'">{{ m.name }}{{ m.role !== 'Owner' ? ' · доступ ограничен' : '' }}</option>
          </select>
        </label>
        <button class="btn btn-primary" :disabled="busy || !member || member === auth.profile.activeMembershipId">Выбрать пространство</button>
      </form>
      <details v-if="auth.profile.memberships.length" class="account-onboarding">
        <summary>Создать своё пространство</summary>
        <form class="account-form" @submit.prevent="run(createWorkspace)">
          <label>Название нового пространства
            <input v-model.trim="name" type="text" maxlength="120" required />
          </label>
          <button class="btn btn-primary" :disabled="busy">Создать пространство преподавателя</button>
        </form>
      </details>
      <form v-else class="account-form" @submit.prevent="run(createWorkspace)">
        <label>Название пространства
          <input v-model.trim="name" type="text" maxlength="120" required />
        </label>
        <button class="btn btn-primary" :disabled="busy">Создать пространство преподавателя</button>
      </form>
    </section>

    <section v-else-if="confirmEmail" class="account-card">
      <h2>Подтверждение нового Email</h2>
      <p v-if="!token" role="alert">Ссылка неполная. Запросите новое письмо в настройках безопасности.</p>
      <form v-else class="account-form" @submit.prevent="run(finishEmail)">
        <label>Новый пароль
          <input v-model="password" type="password" autocomplete="new-password" minlength="12" maxlength="256" required />
        </label>
        <p class="hint">Не меньше 12 символов.</p>
        <a class="btn" :href="'/auth/telegram?channel=' + channelId" target="_blank" rel="noopener noreferrer" @click="prepareTelegram">
          Подтвердить Telegram в новой вкладке
        </a>
        <button class="btn btn-primary" :disabled="busy || !freshProof">Привязать Email</button>
      </form>
    </section>

    <div v-else-if="methods" class="account-settings-grid">
      <section class="account-card">
        <h2>Способы входа</h2>
        <div class="account-row">
          <div><strong>Email</strong><p>{{ methods.email ? 'Подтверждён' : 'Не подключён' }}</p></div>
          <button v-if="methods.telegram" class="btn" :disabled="busy" @click="choose(methods.email ? 'unlink-email' : 'link-email')">
            {{ methods.email ? 'Отвязать Email' : 'Привязать Email' }}
          </button>
        </div>
        <div class="account-row">
          <div><strong>Telegram</strong><p>{{ methods.telegram ? 'Подключён' : 'Не подключён' }}</p></div>
          <button v-if="methods.email" class="btn" :disabled="busy" @click="choose(methods.telegram ? 'unlink-telegram' : 'link-telegram')">
            {{ methods.telegram ? 'Отвязать Telegram' : 'Привязать Telegram' }}
          </button>
        </div>
        <p v-if="!methods.email || !methods.telegram" class="hint">Для отвязки подключите второй способ входа.</p>
        <form v-if="action" class="account-form" @submit.prevent="run(credentialAction)">
          <label v-if="action.endsWith('telegram')">Пароль от аккаунта
            <input v-model="password" type="password" autocomplete="current-password" maxlength="256" required />
          </label>
          <label v-if="action === 'link-email'">Новый Email
            <input v-model.trim="email" type="email" maxlength="254" required />
          </label>
          <a v-if="action.endsWith('email')" class="btn" :href="'/auth/telegram?channel=' + channelId"
            target="_blank" rel="noopener noreferrer" @click="prepareTelegram">Подтвердить Telegram в новой вкладке</a>
          <p v-if="action.startsWith('unlink')" class="hint">После отвязки остальные сессии завершатся.</p>
          <div class="account-actions">
            <button class="btn btn-primary" :disabled="busy || (action.endsWith('email') && !freshProof)">
              {{ action.startsWith('unlink') ? 'Подтвердить отвязку' : action === 'link-email' ? 'Отправить письмо' : 'Продолжить в Telegram' }}
            </button>
            <button class="btn" type="button" :disabled="busy" @click="choose('')">Отмена</button>
          </div>
        </form>
      </section>
      <section class="account-card">
        <h2>Устройства</h2>
        <p v-if="!devices.length">Активных сессий нет.</p>
        <ul v-else class="account-devices">
          <li v-for="device in devices" :key="device.id" class="account-row">
            <div>
              <strong>{{ device.current ? 'Это устройство' : (device.device || 'Другое устройство') }}</strong>
              <p>Последняя активность {{ formatDate(device.lastSeenAt) }}</p>
            </div>
            <button type="button" class="btn" :disabled="busy" @click="pendingDevice = device">Отозвать сессию</button>
          </li>
        </ul>
        <div v-if="pendingDevice" class="account-form">
          <p>{{ pendingDevice.current ? 'Завершить текущую сессию?' : 'Завершить сессию выбранного устройства?' }}</p>
          <div class="account-actions">
            <button type="button" class="btn btn-danger" :disabled="busy" @click="run(revoke)">Подтвердить отзыв</button>
            <button type="button" class="btn" :disabled="busy" @click="pendingDevice = null">Отмена</button>
          </div>
        </div>
      </section>
    </div>
    <button v-else-if="!busy" class="btn" @click="run(load)">Повторить загрузку</button>
  </main>
</template>
