<script setup>
import { ref, onMounted } from 'vue'
import api, { errMsg } from '../api/client'

const settings = ref()
const error = ref('')
const saved = ref(false)
const busy = ref(false)

async function update(save = false) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  saved.value = false
  try {
    if (save) {
      await api.put('/settings/cancel-rule?hours=' + settings.value.defaultCancelCutoffHours)
      saved.value = true
    } else settings.value = (await api.get('/settings')).data
  } catch (e) { error.value = errMsg(e) }
  finally { busy.value = false }
}
onMounted(() => update())
</script>

<template>
  <section class="account-card">
    <h2>Преподаватель</h2>
    <p v-if="error" role="alert" class="account-error">{{ error }}</p>
    <form v-if="settings" class="account-form" @submit.prevent="update(true)">
      <strong>{{ settings.name }}</strong>
      <label>Порог отмены по умолчанию, часов
        <input v-model.number="settings.defaultCancelCutoffHours" type="number" min="0" max="2147483647"
          required :disabled="busy" @input="saved = false" />
      </label>
      <p class="hint">Для учеников с включённым правилом отмены без индивидуального порога.</p>
      <button class="btn btn-primary" :disabled="busy">Сохранить настройки</button>
      <p v-if="saved" class="account-success" role="status">Настройки сохранены</p>
    </form>
    <p v-else-if="busy" role="status">Загружаем настройки…</p>
    <button v-else class="btn" @click="update()">Повторить</button>
  </section>
</template>
