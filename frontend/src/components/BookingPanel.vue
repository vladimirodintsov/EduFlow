<script setup>
import { onMounted, ref } from 'vue'
import api, { errMsg } from '../api/client'

const emit = defineEmits(['refresh'])
const days = ['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Вс']
const slot = ref({ dayOfWeek: 0, startTime: '16:00', durationMinutes: 60, isBlocked: false })
const slots = ref([])
const requests = ref([])
const busy = ref(false)
const error = ref('')
const loaded = ref(false)

async function update(change) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try {
    if (change) await change()
    const [times, pending] = await Promise.all([api.get('/slots'), api.get('/requests')])
    slots.value = times.data
    requests.value = pending.data
    loaded.value = true
    if (change) emit('refresh')
  } catch (e) {
    error.value = errMsg(e, 'Не удалось обновить запись. Проверьте список перед повтором.')
  } finally { busy.value = false }
}

function decide(id, approve) {
  update(() => api.put('/requests/' + id + '?approve=' + approve))
}

onMounted(() => update())
</script>

<template>
  <details class="panel booking">
    <summary>Заявки и свободное время {{ loaded ? '· ' + requests.length + ' заявок' : '' }}</summary>
    <div class="row">
      <h2>Заявки</h2>
      <button class="btn" :disabled="busy" @click="update()">Обновить</button>
    </div>
    <p v-if="error" role="alert" class="account-error">{{ error }}</p>
    <p v-if="busy" role="status">Обновляем…</p>
    <p v-else-if="loaded && !requests.length">Новых заявок нет</p>
    <div v-for="r in requests" :key="r.lessonId" class="row">
      <strong>{{ r.studentName }}</strong>
      <span>{{ r.date.split('-').reverse().join('.') }} · {{ r.startTime }} · {{ r.durationMinutes }} мин</span>
      <button class="btn btn-primary" :disabled="busy" @click="decide(r.lessonId, true)">Принять</button>
      <button class="btn" :disabled="busy" @click="decide(r.lessonId, false)">Отклонить</button>
    </div>
    <h2>Еженедельные слоты</h2>
    <form class="row" @submit.prevent="update(() => api.post('/slots', slot))">
      <label>День<select v-model="slot.dayOfWeek"><option v-for="(day,i) in days" :key="day" :value="i">{{ day }}</option></select></label>
      <label>Начало<input v-model="slot.startTime" type="time" required></label>
      <label>Минут<input v-model.number="slot.durationMinutes" type="number" min="1" max="720" required></label>
      <button class="btn btn-primary" :disabled="busy">Добавить слот</button>
    </form>
    <p v-if="loaded && !slots.length">Добавьте время для записи через Telegram.</p>
    <div v-for="s in slots" :key="s.id" class="row">
      <span>{{ days[s.dayOfWeek] }} · {{ s.startTime }} · {{ s.durationMinutes }} мин {{ s.isBlocked ? '· Закрыт' : '' }}</span>
      <button class="btn" :disabled="busy" @click="update(() => api.delete('/slots/' + s.id))">Убрать</button>
    </div>
  </details>
</template>

<style scoped>
.booking { margin-bottom: 16px; overflow-wrap: anywhere; }
summary { cursor: pointer; font-weight: 700; padding-block: 8px; }
.row { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; margin-block: 14px; }
.row span { margin-right: auto; }
label { display: grid; gap: 4px; }
form.row { align-items: end; }
input, select { font: inherit; border: 1px solid var(--ef-color-border, #ccc); padding: 9px; border-radius: 10px; }
</style>
