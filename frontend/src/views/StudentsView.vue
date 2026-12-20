<script setup>
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import api, { errMsg } from '../api/client'
import LessonList from '../components/LessonList.vue'
import { money, localDay } from '../lessons'

const route = useRoute()
const router = useRouter()
const id = route.params.id
const students = ref([])
const student = ref(null)
const lessons = ref([])
const search = ref('')
const filtered = computed(() => students.value.filter(s =>
  [s.name, s.contact].some(value => value?.toLowerCase().includes(search.value.trim().toLowerCase()))))
const loading = ref(true)
const error = ref('')
const lessonError = ref('')
const notice = ref('')
const form = ref({})
const dialog = ref()
const formError = ref('')
const saving = ref(false)
const invitation = ref('')
const inviteMessage = ref('')

async function invite(revoke) {
  saving.value = true
  invitation.value = inviteMessage.value = ''
  const path = '/students/' + id + '/telegram-invite'
  try {
    if (revoke) {
      await api.delete(path)
      inviteMessage.value = 'Открытые приглашения отозваны.'
    } else {
      invitation.value = (await api.post(path)).data.botStartLink
    }
  } catch (e) {
    inviteMessage.value = e.response?.status === 404 ? 'Проверьте, не подключён ли уже ученик.' : errMsg(e)
  } finally { saving.value = false }
}

async function loadLessons() {
  lessonError.value = ''
  const today = new Date()
  const from = localDay(new Date(today.getFullYear(), today.getMonth(), 1))
  const to = localDay(new Date(today.getFullYear(), today.getMonth() + 1, 0))
  try {
    const { data } = await api.get('/lessons', { params: { from, to } })
    lessons.value = data.filter(l => l.studentId === id)
  } catch (e) { lessonError.value = errMsg(e) }
}

async function load() {
  loading.value = true
  error.value = ''
  try {
    if (id) {
      if (!/^[0-9a-f-]{36}$/i.test(id)) {
        error.value = 'Ученик не найден.'
        return
      }
      student.value = (await api.get('/students/' + id)).data
      await loadLessons()
    } else {
      students.value = (await api.get('/students')).data
    }
  } catch (e) {
    error.value = e.response?.status === 404 ? 'Ученик не найден или уже в архиве.' : errMsg(e)
  } finally { loading.value = false }
}

function open(s) {
  formError.value = notice.value = ''
  form.value = s ? { ...s } : { name: '', contact: '', lessonPrice: '' }
  dialog.value.showModal()
}

async function save() {
  if (saving.value) return
  saving.value = true
  formError.value = ''
  try {
    const { id, name, contact, lessonPrice, cancellationRuleEnabled, cancelCutoffHours } = form.value
    const body = { name, contact, lessonPrice }
    if (id) {
      await api.put('/students/' + id, { ...body, cancellationRuleEnabled,
        cancelCutoffHours: cancelCutoffHours === '' ? null : cancelCutoffHours })
    } else await api.post('/students', body)
    if (!dialog.value) return
    dialog.value.close()
    await load()
    notice.value = 'Сохранено'
  } catch (e) { formError.value = errMsg(e) }
  finally { saving.value = false }
}

async function archive(s) {
  if (saving.value || !confirm('Архивировать ученика «' + s.name + '»? Будущие занятия и ожидающие заявки будут отменены. Восстановление в кабинете недоступно.')) return
  saving.value = true
  notice.value = ''
  try {
    await api.delete('/students/' + s.id)
    if (!dialog.value) return
    if (id) await router.push('/students')
    else {
      notice.value = 'Ученик в архиве'
      await load()
    }
  } catch (e) { error.value = errMsg(e) }
  finally { saving.value = false }
}

onMounted(() => {
  load()
  if (!id && route.query.new) {
    open()
    router.replace('/students')
  }
})
</script>

<template>
  <main class="page">
    <div v-if="!id" class="page-head">
      <h1>Ученики</h1>
      <button class="btn btn-primary" @click="open()">+ Новый ученик</button>
    </div>
    <RouterLink v-else class="item-link" to="/students">← Все ученики</RouterLink>
    <p v-if="notice" class="account-success" role="status">{{ notice }}</p>
    <p v-if="loading" role="status">Загружаем данные…</p>
    <div v-else-if="error" class="account-error" role="alert">{{ error }} <button class="btn" @click="load">Повторить</button></div>
    <div v-else-if="student" class="stack">
      <section class="panel">
        <div class="page-head">
          <h1>{{ student.name }}</h1>
          <RouterLink class="btn btn-primary" :to="'/schedule?new=1&student=' + id">+ Занятие</RouterLink>
        </div>
        <div class="spread">
          <div>Контакт<br><strong>{{ student.contact || 'Не указан' }}</strong></div>
          <div>За занятие<br><strong>{{ money(student.lessonPrice) }}</strong></div>
          <div>Правило отмены<br><strong>{{ !student.cancellationRuleEnabled ? 'Отключено' :
            student.cancelCutoffHours == null ? 'По настройке преподавателя' : student.cancelCutoffHours + ' ч' }}</strong></div>
        </div>
        <div class="account-actions actions">
          <button class="btn" :disabled="saving" @click="open(student)">Изменить</button>
          <button class="btn btn-danger" :disabled="saving" @click="archive(student)">Архивировать</button>
        </div>
        <p v-if="student.isLinked">Telegram подключён</p>
        <template v-else>
          <div class="account-actions actions">
            <button class="btn" :disabled="saving" @click="invite(false)">Пригласить в Telegram</button>
            <button class="btn" :disabled="saving" @click="invite(true)">Отозвать приглашение</button>
          </div>
          <p v-if="invitation">Передайте лично. Ссылка действует один раз в течение 24 часов. Новая ссылка заменяет предыдущую.
            <input aria-label="Ссылка для ученика" readonly style="width:100%" :value="invitation" @focus="$event.target.select()">
          </p>
          <p v-if="inviteMessage" role="status">{{ inviteMessage }}</p>
        </template>
      </section>
      <section class="panel">
        <h2>Занятия в этом месяце</h2>
        <div v-if="lessonError" role="alert">{{ lessonError }} <button class="btn" @click="loadLessons">Повторить</button></div>
        <LessonList v-else-if="lessons.length" :lessons="lessons" />
        <p v-else>В этом месяце занятий нет.</p>
      </section>
    </div>
    <section v-else class="panel">
      <div class="spread">
        <h2>Активные ученики · {{ students.length }}</h2>
        <input v-model="search" type="text" aria-label="Поиск учеников" placeholder="Имя или контакт" />
      </div>
      <p v-if="!students.length">Добавьте первого ученика, чтобы запланировать занятие.</p>
      <p v-else-if="!filtered.length">По вашему запросу учеников нет.</p>
      <table v-else>
        <thead><tr><th>Имя</th><th>Контакт</th><th>За занятие</th><th>Действия</th></tr></thead>
        <tbody>
          <tr v-for="s in filtered" :key="s.id">
            <td><RouterLink class="item-link" :to="'/students/' + s.id">
              <span aria-hidden="true" class="initial">{{ s.name[0] }}</span><strong>{{ s.name }}</strong>
            </RouterLink></td>
            <td>{{ s.contact || '—' }}</td>
            <td>{{ money(s.lessonPrice) }}</td>
            <td><div class="account-actions">
              <button class="btn" :disabled="saving" @click="open(s)">Изменить</button>
              <button class="btn btn-danger" :disabled="saving" @click="archive(s)">Архивировать</button>
            </div></td>
          </tr>
        </tbody>
      </table>
    </section>
    <dialog ref="dialog" class="modal" aria-labelledby="edit-title" @cancel="saving && $event.preventDefault()">
      <form class="account-form" @submit.prevent="save">
        <h2 id="edit-title">{{ form.id ? 'Изменить ученика' : 'Новый ученик' }}</h2>
        <div v-if="formError" role="alert" class="account-error">{{ formError }}</div>
        <label>Имя<input v-model.trim="form.name" type="text" required autofocus maxlength="200" /></label>
        <label>Контакт<input v-model.trim="form.contact" type="text" maxlength="500" /></label>
        <label>Стоимость занятия, ₽<input v-model.number="form.lessonPrice" required type="number" min="0" max="99999999.99" step="0.01" /></label>
        <template v-if="form.id">
          <small>Изменение ставки пересчитает заработок за прошлые занятия.</small>
          <label class="rule"><input v-model="form.cancellationRuleEnabled" type="checkbox" /> Правило отмены</label>
          <label v-if="form.cancellationRuleEnabled">Порог отмены, часов
            <input v-model.number="form.cancelCutoffHours" type="number" min="0" max="2147483647" placeholder="По настройке преподавателя" />
          </label>
        </template>
        <div class="account-actions">
          <button type="button" class="btn" :disabled="saving" @click="dialog.close()">Отмена</button>
          <button class="btn btn-primary" :disabled="saving || !form.name">{{ saving ? 'Сохраняем…' : 'Сохранить' }}</button>
        </div>
      </form>
    </dialog>
  </main>
</template>

<style scoped>
.spread input { max-width: 310px; }
.actions, table { margin-top: 24px; }
table { width: 100%; text-align: left; border-collapse: collapse; }
th { color: var(--muted); font-weight: 500; }
td, th { padding: 12px 6px; border-bottom: 1px solid var(--border); }
td:last-child { width: 270px; }
dialog::backdrop { background: rgb(33 29 46 / 36%); }
.rule { display: flex; align-items: center; min-height: 44px; }
.rule input { width: 20px; height: 20px; accent-color: var(--accent); }
@media(max-width:950px) {
  table, tbody, td { display: block; }
  thead { display: none; }
  tr { display: grid; gap: 8px; padding: 16px 0; border-top: 1px solid var(--border); }
  td, td:last-child { width: auto; padding: 0; border: none; }
  td .btn { padding-inline: 8px; }
}
</style>
