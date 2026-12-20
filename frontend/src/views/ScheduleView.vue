<template>
  <main class="page">
    <div class="page-head">
      <h1>Расписание</h1>
      <button class="btn btn-primary" :disabled="loading || !!error" @click="create()">
        <span aria-hidden="true">＋</span> Добавить занятие
      </button>
    </div>

    <BookingPanel @refresh="load" />
    <section class="calendar panel" aria-label="Календарь занятий">
      <div class="controls">
        <div class="period">
          <button class="btn" aria-label="Предыдущий период" @click="shift(-1)">‹</button>
          <label>
            {{ periodLabel }}
            <input type="date" min="1000-01-08" max="9999-12-24" aria-label="Перейти к дате" :value="selected"
              @change="selectDate($event.target.value)" @click="$event.target.showPicker?.()" />
          </label>
          <button class="btn" aria-label="Следующий период" @click="shift(1)">›</button>
        </div>
        <button class="btn" @click="selectDate(today)">Сегодня</button>
        <div v-if="!narrow" class="views">
          <button class="btn" :aria-pressed="!dayOnly" @click="dayOnly = false">Неделя</button>
          <button class="btn" :aria-pressed="dayOnly" @click="dayOnly = true">День</button>
        </div>
        <span class="zone hint">Время устройства · {{ zone }}</span>
      </div>

      <div v-if="singleDay" class="strip">
        <button v-for="(date, index) in days" :key="date" class="btn"
          :aria-pressed="date === selected" :aria-label="fmtDateLong(date)"
          :aria-current="date === today ? 'date' : undefined" @click="selectDate(date)">
          {{ dayNames[index] }} <b>{{ Number(date.slice(-2)) }}</b>
        </button>
      </div>

      <div v-if="error" class="alert alert-error" role="alert">
        {{ error }} <button class="btn" @click="load()">Повторить</button>
      </div>
      <p v-else-if="loading" role="status">Загружаем расписание…</p>
      <p v-else-if="!students.length" class="hint">
        Для создания занятия <RouterLink to="/students">добавьте ученика</RouterLink>.
      </p>
      <p v-else-if="!visibleLessons.length" class="hint">
        {{ singleDay ? 'В этот день' : 'На этой неделе' }} занятий нет. Выберите время в календаре.
      </p>
      <p v-if="missingLesson" class="alert alert-error" role="alert">Занятие недоступно.</p>
      <div v-if="notice" class="alert alert-ok" role="status">{{ notice }}</div>

      <div class="grid" :class="{ daily: singleDay }" :aria-busy="loading">
        <template v-if="!singleDay">
          <div class="cell head"></div>
          <button v-for="(date, index) in days" :key="date" class="cell head"
            :aria-current="date === today ? 'date' : undefined"
            @click="selectDate(date); dayOnly = true">
            {{ dayNames[index] }}, {{ shortDate(date) }}
          </button>
        </template>
        <template v-for="hour in hours" :key="hour">
          <div class="cell hour">{{ pad(hour) }}:00</div>
          <div v-for="date in visibleDays" :key="date" class="cell slot"
            :class="{ today: date === today, dragover: dragOver === slotKey(date, hour) }"
            @dragover.prevent="dragging && (dragOver = slotKey(date, hour))"
            @dragleave="dragOver = ''" @drop.prevent="onDrop(date, hour)">
            <button v-if="students.length && !error && !loading" class="add"
              :aria-label="'Добавить занятие, ' + fmtDateLong(date) + ', ' + hour + ':00'"
              tabindex="-1" @click="create(date, hour)"></button>
            <button v-for="lesson in slots.get(slotKey(date, hour))" :key="lesson.id" class="lesson"
              :class="'status-' + lesson.status" :draggable="canMove(lesson)"
              @dragstart="startDrag($event, lesson)" @dragend="endDrag"
              @click="show(lesson)">
              <strong>{{ lesson.studentName }}</strong>
              <span>{{ lesson.startTime }}–{{ endTime(lesson) }}</span>
              <span>{{ statuses[lesson.status] }}</span>
            </button>
          </div>
        </template>
      </div>
    </section>

    <dialog ref="dialog" class="modal" aria-labelledby="lesson-title"
      @cancel="saving && $event.preventDefault()" @close="detail = null">
      <form @submit.prevent="save">
        <h2 id="lesson-title" ref="title" tabindex="-1">{{ titles[mode] }}</h2>
        <template v-if="detail">
          <RouterLink v-if="active(detail)" :to="'/students/' + detail.studentId">{{ detail.studentName }}</RouterLink>
          <strong v-else>{{ detail.studentName }} · В архиве</strong>
          <p>{{ fmtDateLong(detail.date) }} · {{ detail.startTime }}–{{ endTime(detail) }}</p>
          <p>{{ statuses[detail.status] }} · {{ money(detail.price) }}</p>
          <p v-if="editable(detail) && !canMove(detail) && !canComplete(detail)" class="hint">
            Занятие идёт. Его можно завершить после {{ endTime(detail) }}.
          </p>
          <p v-if="detail.cancelReason">{{ detail.cancelReason }}</p>
        </template>

        <template v-if="mode === 'create' && !students.length">
          <p>Чтобы запланировать занятие, сначала добавьте ученика.</p>
          <RouterLink class="btn btn-primary" to="/students">К ученикам</RouterLink>
        </template>
        <template v-else-if="mode === 'create' || mode === 'move'">
          <div v-if="mode === 'create'" class="field">
            <label for="lesson-student">Ученик</label>
            <select id="lesson-student" v-model="form.studentId" required>
              <option disabled value="">Выберите ученика</option>
              <option v-for="student in students" :key="student.id" :value="student.id">
                {{ student.name }} · {{ money(student.lessonPrice) }}
              </option>
            </select>
          </div>
          <div class="field">
            <label for="lesson-date">Дата</label>
            <input id="lesson-date" v-model="form.date" type="date" min="1000-01-08" max="9999-10-28" required />
          </div>
          <div class="field">
            <label for="lesson-start">Начало · {{ zone }}</label>
            <input id="lesson-start" v-model="form.startTime" type="time" required />
          </div>
          <div v-if="mode === 'create'" class="field">
            <label for="lesson-duration">Длительность, мин</label>
            <select id="lesson-duration" v-model="form.durationMinutes">
              <option v-for="minutes in [30, 45, 60, 90]" :key="minutes" :value="minutes">{{ minutes }}</option>
            </select>
          </div>
        </template>
        <p v-if="formError" class="alert alert-error" role="alert" ref="feedback" tabindex="-1">{{ formError }}</p>
        <div class="modal-actions">
          <button type="button" class="btn" :disabled="saving" @click="dialog.close()">Закрыть</button>
          <template v-if="mode === 'detail'">
            <template v-if="canMove(detail)">
              <button type="button" class="btn btn-danger" @click="changeMode('cancel')">Отменить занятие</button>
              <button type="button" class="btn btn-primary" @click="changeMode('move')">Перенести</button>
            </template>
            <button v-if="canComplete(detail)" type="button" class="btn btn-primary"
              @click="changeMode('complete')">Завершить</button>
          </template>
          <button v-else-if="students.length" type="submit" class="btn"
            :class="mode === 'cancel' ? 'btn-danger' : 'btn-primary'" :disabled="saving">
            {{ saving ? 'Сохраняем…' : submitLabels[mode] }}
          </button>
        </div>
      </form>
    </dialog>
  </main>
</template>

<script setup>
import BookingPanel from "../components/BookingPanel.vue"
import { ref, computed, onMounted, onUnmounted, nextTick } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import api, { errMsg } from '../api/client'
import { localDay as isoDate, money, statuses } from '../lessons'

const route = useRoute()
const router = useRouter()
const zone = Intl.DateTimeFormat().resolvedOptions().timeZone
const dayNames = ['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Вс']
const pad = n => String(n).padStart(2, '0')
const localDate = date => new Date(date + 'T12:00')
const shortDate = date => localDate(date).toLocaleDateString('ru-RU', { day: 'numeric', month: 'short' })
const fmtDateLong = date => localDate(date).toLocaleDateString('ru-RU', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })
const now = ref(Date.now())
const today = computed(() => isoDate(new Date(now.value)))
const selected = ref(validDate(route.query.date) ? route.query.date : today.value)
const media = matchMedia('(max-width: 1023px)')
const narrow = ref(media.matches)
const dayOnly = ref(false)
const singleDay = computed(() => narrow.value || dayOnly.value)
const updateSize = () => { narrow.value = media.matches }

function validDate(date) {
  return typeof date === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(date) &&
    date >= '1000-01-08' && date <= '9999-12-24' && isoDate(localDate(date)) === date
}
function offset(date, delta) {
  const d = localDate(date)
  d.setDate(d.getDate() + delta)
  return isoDate(d)
}

const days = computed(() => {
  const weekday = (localDate(selected.value).getDay() + 6) % 7
  return Array.from({ length: 7 }, (_, i) => offset(selected.value, i - weekday))
})
const visibleDays = computed(() => singleDay.value ? [selected.value] : days.value)
const periodLabel = computed(() => {
  const [start, end] = [days.value[0], days.value[6]]
  return singleDay.value ? shortDate(selected.value) + ' ' + selected.value.slice(0, 4)
    : shortDate(start) + ' – ' + shortDate(end) + ' ' + end.slice(0, 4)
})

function shift(delta) {
  selectDate(offset(selected.value, singleDay.value ? delta : delta * 7))
}
function selectDate(date, force = false) {
  if (!validDate(date)) return
  missingLesson.value = false
  const reload = force || error.value || !days.value.includes(date)
  selected.value = date
  router.replace({ path: '/schedule', query: { date } })
  if (reload) load()
}

const lessons = ref([])
const students = ref([])
const error = ref('')
const loading = ref(true)
const notice = ref('')
const missingLesson = ref(false)
let requestId = 0

async function load() {
  const id = ++requestId
  loading.value = true
  error.value = ''
  lessons.value = []
  try {
    const params = { from: days.value[0], to: days.value[6] }
    const [week, roster] = await Promise.all([api.get('/lessons', { params }), api.get('/students')])
    if (id !== requestId) return
    lessons.value = week.data
    students.value = roster.data
    if (route.query.lesson) {
      const lesson = lessons.value.find(l => l.id === route.query.lesson)
      if (lesson) show(lesson)
      else missingLesson.value = true
    } else if (route.query.new) {
      create(selected.value, 10, route.query.student)
    }
    if (route.query.lesson || route.query.new) router.replace({ path: '/schedule', query: { date: selected.value } })
  } catch (e) {
    if (id === requestId) error.value = errMsg(e, 'Не удалось загрузить расписание')
  } finally {
    if (id === requestId) loading.value = false
  }
}

const visibleLessons = computed(() => lessons.value.filter(l => visibleDays.value.includes(l.date)))
const slotKey = (date, hour) => date + '|' + hour
const lessonHour = l => Number(l.startTime.slice(0, 2))
const hours = computed(() => {
  const starts = visibleLessons.value.map(lessonHour)
  const first = Math.min(8, ...starts)
  const last = Math.max(20, ...starts)
  return Array.from({ length: last - first + 1 }, (_, i) => first + i)
})
const slots = computed(() => {
  const groups = new Map()
  for (const lesson of visibleLessons.value) {
    const key = slotKey(lesson.date, lessonHour(lesson))
    if (!groups.has(key)) groups.set(key, [])
    groups.get(key).push(lesson)
  }
  return groups
})

function endTime(l) {
  const [hh, mm] = l.startTime.split(':').map(Number)
  const total = hh * 60 + mm + l.durationMinutes
  return pad(Math.floor(total / 60) % 24) + ':' + pad(total % 60) + (total >= 1440 ? ' (+1 день)' : '')
}
const active = l => l && students.value.some(s => s.id === l.studentId)
const editable = l => active(l) && [0, 2].includes(l.status)
const startsAt = l => Date.parse(l.date + 'T' + l.startTime)
const canMove = l => editable(l) && startsAt(l) > now.value
const canComplete = l => editable(l) && startsAt(l) + l.durationMinutes * 60000 <= now.value

const dragging = ref(null)
const dragOver = ref('')
function startDrag(event, lesson) {
  dragging.value = lesson
  event.dataTransfer.effectAllowed = 'move'
  event.dataTransfer.setData('text/plain', lesson.id)
}
function endDrag() {
  dragging.value = null
  dragOver.value = ''
}
function onDrop(date, hour) {
  const lesson = dragging.value
  endDrag()
  if (!canMove(lesson)) return
  show(lesson, 'move')
  form.value = { date, startTime: pad(hour) + ':00' }
}

const titles = { create: 'Новое занятие', detail: 'Занятие', move: 'Перенос занятия', cancel: 'Отменить занятие?', complete: 'Занятие проведено?' }
const submitLabels = { create: 'Создать', move: 'Сохранить перенос', cancel: 'Да, отменить', complete: 'Отметить проведённым' }
const dialog = ref(null)
const title = ref(null)
const feedback = ref(null)
const detail = ref(null)
const mode = ref('create')
const form = ref({})
const formError = ref('')
const saving = ref(false)

function changeMode(action) {
  mode.value = action
  formError.value = ''
  nextTick(() => title.value?.focus())
}
function show(lesson, action = 'detail') {
  now.value = Date.now()
  detail.value = lesson
  form.value = { date: lesson.date, startTime: lesson.startTime }
  changeMode(action)
  dialog.value.showModal()
}
function create(date = selected.value, hour = 10, studentId = '') {
  detail.value = null
  form.value = {
    studentId: students.value.some(s => s.id === studentId) ? studentId : '',
    date, startTime: pad(hour) + ':00', durationMinutes: 60, recurrence: 0,
  }
  changeMode('create')
  dialog.value.showModal()
}

let noticeTimer
async function save() {
  if (!dialog.value.open || saving.value || mode.value === 'detail' || !students.value.length) return
  now.value = Date.now()
  const action = mode.value
  const lesson = detail.value
  const url = '/lessons/' + lesson?.id
  saving.value = true
  formError.value = ''
  try {
    if (action === 'create') {
      await api.post('/lessons', form.value)
    } else if (action === 'move' && canMove(lesson) && startsAt(form.value) > now.value) {
      await api.put(url, form.value)
    } else if ((action === 'complete' && canComplete(lesson)) || (action === 'cancel' && canMove(lesson))) {
      await api.put(url + '/' + action)
    } else {
      formError.value = 'Перенос и отмена доступны только до начала занятия. Для переноса выберите будущее время.'
      return
    }
    if (!dialog.value) return
    dialog.value.close()
    selectDate(form.value.date, true)
    notice.value = { create: 'Занятие создано', move: 'Занятие перенесено', cancel: 'Занятие отменено', complete: 'Занятие проведено' }[action]
    clearTimeout(noticeTimer)
    noticeTimer = setTimeout(() => { notice.value = '' }, 3500)
  } catch (e) {
    formError.value = errMsg(e, 'Не удалось сохранить занятие. Проверьте расписание и повторите попытку.')
  } finally {
    saving.value = false
    if (formError.value) nextTick(() => feedback.value?.focus())
  }
}

let clock
onMounted(() => {
  media.addEventListener('change', updateSize)
  clock = setInterval(() => { now.value = Date.now() }, 10000)
  load()
})
onUnmounted(() => {
  requestId++
  clearTimeout(noticeTimer)
  clearInterval(clock)
  media.removeEventListener('change', updateSize)
})
</script>

<style scoped>
.calendar { font-variant-numeric: tabular-nums; }
.controls, .period, .views, .strip { display: flex; align-items: center; }
.controls { flex-wrap: wrap; gap: 12px; margin-bottom: 16px; }
.zone { margin-left: auto; }
.period { border-radius: var(--ef-radius-input); border: 1px solid var(--border); }
.period label { position: relative; font-weight: 600; padding-block: 12px; text-align: center; }
.period label:focus-within { outline: 2px solid var(--ef-color-focus); }
.period input { position: absolute; inset: 0; opacity: 0; cursor: pointer; height: 100%; }
.period .btn { border: none; font-size: 22px; min-width: 44px; }
.views, .strip { background: var(--ef-color-canvas); border-radius: var(--ef-radius-input); padding: 4px; }
.strip { margin-bottom: 12px; overflow-x: auto; }
.strip .btn { display: grid; flex: 1; min-width: 44px; padding-inline: 0; }
.views .btn, .strip .btn { border: none; background: transparent; }
.btn[aria-pressed=true] { background: var(--ef-color-brand); color: white; }
.grid {
  display: grid;
  grid-template-columns: 56px repeat(7, minmax(0, 1fr));
  border: solid var(--border);
  border-width: 1px 0 0 1px;
  border-radius: var(--ef-radius-input);
  overflow: hidden;
}
.grid.daily { grid-template-columns: 52px minmax(0, 1fr); }
.cell {
  border: solid var(--border);
  border-width: 0 1px 1px 0;
  min-height: 54px;
  position: relative;
  padding: 3px;
}
.head, .hour { background: var(--ef-color-canvas); font: inherit; }
.head { font-weight: 600; color: inherit; }
button.head, .add, .lesson { cursor: pointer; }
.head[aria-current=date], button.head:hover { color: var(--accent); background: var(--ef-color-brand-soft); }
.hour { color: var(--muted); font-size: 12px; text-align: center; padding-top: 6px; }
.today { background: var(--ef-color-sidebar); }
.add { position: absolute; inset: 0; width: 100%; height: 100%; border: 0; background: transparent; }
.add:hover, .dragover { background: var(--ef-color-brand-soft); }
.add:hover::after { content: '+'; color: var(--accent); font-size: 22px; }
.lesson {
  position: relative;
  width: 100%;
  display: grid;
  gap: 2px;
  border: none;
  border-radius: var(--ef-radius-input);
  padding: 8px;
  text-align: left;
  font: inherit;
  font-size: 12px;
  color: var(--ef-color-info);
  background: var(--ef-color-event-blue);
  overflow-wrap: anywhere;
}
.lesson + .lesson { margin-top: 4px; }
.lesson strong { color: var(--text); font-size: 14px; }
.lesson[draggable=true] { cursor: grab; }
.lesson:hover { box-shadow: inset 0 0 0 1px var(--accent); }
.grid button:focus-visible { outline-offset: -2px; }
.status-1 { color: var(--ef-color-warning); background: var(--ef-color-warning-bg); }
.status-2 { color: var(--ef-color-success); background: var(--ef-color-event-mint); }
.status-3 { color: var(--ef-color-completed); background: var(--ef-color-event-lavender); }
.status-4 { color: var(--ef-color-danger); background: var(--ef-color-event-pink); }
.daily .lesson { padding: 12px; font-size: 14px; }
.modal { width: 480px; color: var(--text); border-radius: var(--ef-radius-card); box-shadow: var(--ef-shadow-overlay); }
.modal::backdrop { background: rgb(33 29 46 / 35%); }
.modal h2 { font-size: 21px; }
.modal-actions { flex-wrap: wrap; }
@media (max-width: 767px) {
  .calendar { padding: 10px; }
  .controls { gap: 8px; }
  .period { flex: 1; justify-content: space-between; }
  .zone { width: 100%; }
  .modal { max-height: 90dvh; padding: 16px; }
}
@media (max-width: 369px) {
  .strip { margin-inline: -26px; }
}
</style>
