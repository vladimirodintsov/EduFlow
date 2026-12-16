<template>
  <div class="page">
    <div class="page-head">
      <h1>Расписание</h1>
      <div style="display: flex; align-items: center; gap: 8px">
        <button class="btn btn-sm" @click="shiftWeek(-1)">← Пред.</button>
        <span style="min-width: 190px; text-align: center">{{ weekLabel }}</span>
        <button class="btn btn-sm" @click="shiftWeek(1)">След. →</button>
        <button class="btn btn-sm" @click="goToday">Сегодня</button>
      </div>
    </div>

    <div v-if="error" class="alert alert-error">{{ error }}</div>
    <div v-if="notice" class="alert alert-ok">{{ notice }}</div>
    <p class="hint" style="margin-top: -6px">
      Клик по ячейке — создать урок. Перетащите блок на другую ячейку, чтобы перенести урок.
    </p>

    <div class="grid" :style="gridStyle">
      <!-- шапка -->
      <div class="cell head corner"></div>
      <div v-for="(d, i) in days" :key="'h' + i" class="cell head" :class="{ today: isToday(d) }">
        {{ dayNames[i] }}<br />
        <span class="date">{{ fmtDateShort(d) }}</span>
      </div>

      <!-- строки часов -->
      <template v-for="h in hours" :key="'r' + h">
        <div class="cell hourlabel">{{ String(h).padStart(2, '0') }}:00</div>
        <div
          v-for="(d, di) in days"
          :key="'c' + h + '-' + di"
          class="cell slot"
          :data-date="isoDate(d)"
          :data-hour="h"
          @dragover.prevent="onDragOver($event, d, h)"
          @dragleave="onDragLeave($event, d, h)"
          @drop="onDrop($event, d, h)"
          @click="onCellClick(d, h)"
          :class="{ dragover: isDragOver(d, h), past: isPast(d, h) }"
        >
          <div
            v-for="l in lessonsAt(d, h)"
            :key="l.id"
            class="lesson"
            :class="'st-' + statusKey(l.status)"
            :draggable="!isCancelled(l) && !isCompleted(l)"
            :title="`${l.studentName} · ${l.startTime}–${endTime(l)} · ${statusTitle(l.status)}`"
            @dragstart.stop="onDragStart($event, l)"
            @dragend="dragging = null"
            @click.stop="openDetail(l)"
          >
            <span class="lname">{{ l.studentName }}</span>
            <span class="ltime">{{ l.startTime }}</span>
          </div>
        </div>
      </template>
    </div>

    <!-- создание урока -->
    <div v-if="createForm" class="modal-backdrop" @click.self="createForm = null">
      <form class="modal" @submit.prevent="createLesson">
        <h2>Новый урок · {{ fmtDateLong(createForm.date) }}, {{ pad(createForm.hour) }}:00</h2>
        <div v-if="formError" class="alert alert-error">{{ formError }}</div>

        <div class="field">
          <label>Ученик *</label>
          <select v-model="createForm.studentId" required>
            <option :value="null" disabled>— выберите —</option>
            <option v-for="s in students" :key="s.id" :value="s.id">
              {{ s.name }} ({{ Number(s.lessonPrice).toLocaleString('ru-RU') }} ₽)
            </option>
          </select>
        </div>
        <div style="display: flex; gap: 12px">
          <div class="field" style="flex: 1">
            <label>Начало</label>
            <input v-model="createForm.time" type="time" step="900" required />
          </div>
          <div class="field" style="flex: 1">
            <label>Длительность, мин</label>
            <select v-model.number="createForm.duration">
              <option :value="30">30</option>
              <option :value="45">45</option>
              <option :value="60">60</option>
              <option :value="90">90</option>
            </select>
          </div>
        </div>
        <div class="field">
          <label>Повтор</label>
          <select v-model="createForm.recurrence">
            <option value="Once">Разовое</option>
            <option value="Weekly">Еженедельно</option>
          </select>
        </div>
        <div v-if="createForm.recurrence === 'Weekly'" class="field">
          <label>Повторять до (дата)</label>
          <input v-model="createForm.repeatUntil" type="date" />
        </div>

        <div class="modal-actions">
          <button type="button" class="btn" @click="createForm = null">Отмена</button>
          <button type="submit" class="btn btn-primary" :disabled="saving">
            {{ saving ? 'Создаём…' : 'Создать' }}
          </button>
        </div>
      </form>
    </div>

    <!-- карточка урока -->
    <div v-if="detail" class="modal-backdrop" @click.self="detail = null">
      <div class="modal">
        <h2>{{ detail.studentName }}</h2>
        <p style="margin: 0 0 10px">
          {{ fmtDateLong(detail.date) }} · {{ detail.startTime }}–{{ endTime(detail) }} ·
          <span class="badge" :class="'st-' + statusKey(detail.status)">{{ statusTitle(detail.status) }}</span>
        </p>
        <p v-if="detail.recurrence === 'Weekly' || detail.recurrence === 1" class="hint">
          Еженедельный урок
        </p>
        <p v-if="detail.cancelReason" class="hint">
          Причина отмены: {{ detail.cancelReason }}
          <template v-if="detail.cancelledBy"> ({{ detail.cancelledBy }})</template>
        </p>

        <div class="modal-actions" style="justify-content: space-between">
          <button class="btn" @click="detail = null">Закрыть</button>
          <span style="display: flex; gap: 8px">
            <button
              v-if="canComplete(detail)"
              class="btn btn-primary"
              @click="complete(detail)"
            >Проведено</button>
            <button
              v-if="canCancel(detail)"
              class="btn btn-danger"
              @click="cancel(detail)"
            >Отменить</button>
          </span>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup>
import { ref, computed, onMounted } from 'vue'
import api, { errMsg } from '../api/client'

const HOUR_START = 8
const HOUR_END = 21 // exclusive
const hours = Array.from({ length: HOUR_END - HOUR_START }, (_, i) => i + HOUR_START)

const dayNames = ['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Вс']

// ---------- неделя ----------
function startOfWeek(d) {
  const x = new Date(d)
  const day = (x.getDay() + 6) % 7 // пн=0
  x.setDate(x.getDate() - day)
  x.setHours(0, 0, 0, 0)
  return x
}

const monday = ref(startOfWeek(new Date()))
const days = computed(() =>
  Array.from({ length: 7 }, (_, i) => {
    const d = new Date(monday.value)
    d.setDate(d.getDate() + i)
    return d
  })
)

function isoDate(d) {
  const y = d.getFullYear()
  const m = String(d.getMonth() + 1).padStart(2, '0')
  const day = String(d.getDate()).padStart(2, '0')
  return `${y}-${m}-${day}`
}
function pad(n) { return String(n).padStart(2, '0') }

const weekLabel = computed(() => {
  const a = days.value[0], b = days.value[6]
  return `${a.getDate()}.${pad(a.getMonth() + 1)} — ${b.getDate()}.${pad(b.getMonth() + 1)} ${b.getFullYear()}`
})

function isToday(d) { return isoDate(d) === isoDate(new Date()) }
function isPast(d, h) {
  const t = new Date()
  const c = new Date(d)
  c.setHours(h, 0, 0, 0)
  return c < t
}
function fmtDateShort(d) { return `${d.getDate()}.${pad(d.getMonth() + 1)}` }
function fmtDateLong(iso) {
  const [y, m, dd] = String(iso).split('-').map(Number)
  const d = new Date(y, m - 1, dd)
  return d.toLocaleDateString('ru-RU', { weekday: 'long', day: 'numeric', month: 'long' })
}

function shiftWeek(delta) {
  const d = new Date(monday.value)
  d.setDate(d.getDate() + delta * 7)
  monday.value = d
  loadLessons()
}
function goToday() {
  monday.value = startOfWeek(new Date())
  loadLessons()
}

// ---------- данные ----------
const lessons = ref([])
const students = ref([])
const error = ref('')
const notice = ref('')

function flash(msg) {
  notice.value = msg
  setTimeout(() => (notice.value = ''), 3000)
}

async function loadLessons() {
  error.value = ''
  try {
    const { data } = await api.get('/lessons', {
      params: { from: isoDate(days.value[0]), to: isoDate(days.value[6]) },
    })
    lessons.value = data
  } catch (e) {
    error.value = errMsg(e, 'Не удалось загрузить расписание')
  }
}

async function loadStudents() {
  try {
    const { data } = await api.get('/students')
    students.value = data
  } catch (e) {
    error.value = errMsg(e, 'Не удалось загрузить учеников')
  }
}

// статусы: Scheduled=0 Pending=1 Confirmed=2 Completed=3 Cancelled=4
const STATUS = {
  0: { key: 'scheduled', title: 'Запланировано' },
  1: { key: 'pending',   title: 'Ждёт согласования' },
  2: { key: 'confirmed', title: 'Подтверждено' },
  3: { key: 'completed', title: 'Проведено' },
  4: { key: 'cancelled', title: 'Отменено' },
}
function statusKey(s) { return STATUS[s]?.key || 'scheduled' }
function statusTitle(s) { return STATUS[s]?.title || String(s) }

function lessonDateKey(l) { return String(l.date).slice(0, 10) }
function lessonHour(l) { return Number(String(l.startTime).slice(0, 2)) }

function lessonsAt(d, h) {
  const dk = isoDate(d)
  return lessons.value
    .filter((l) => lessonDateKey(l) === dk && lessonHour(l) === h)
    .sort((a, b) => a.startTime.localeCompare(b.startTime))
}

function endTime(l) {
  const [hh, mm] = l.startTime.split(':').map(Number)
  const total = hh * 60 + mm + (l.durationMinutes || 60)
  return `${pad(Math.floor(total / 60) % 24)}:${pad(total % 60)}`
}

const isCancelled = (l) => l.status === 4
const isCompleted = (l) => l.status === 3
const canComplete = (l) => l.status !== 3 && l.status !== 4
const canCancel = (l) => l.status !== 3 && l.status !== 4

const gridStyle = computed(() => ({
  gridTemplateColumns: `56px repeat(7, minmax(110px, 1fr))`,
}))

// ---------- drag & drop ----------
const dragging = ref(null)
const dragOver = ref(null) // "date|hour"

function onDragStart(ev, l) {
  dragging.value = l
  ev.dataTransfer.effectAllowed = 'move'
  ev.dataTransfer.setData('text/plain', l.id)
}
function cellKey(d, h) { return `${isoDate(d)}|${h}` }
function onDragOver(ev, d, h) {
  if (!dragging.value) return
  ev.dataTransfer.dropEffect = 'move'
  dragOver.value = cellKey(d, h)
}
function onDragLeave(ev, d, h) {
  if (dragOver.value === cellKey(d, h)) dragOver.value = null
}
function isDragOver(d, h) { return dragOver.value === cellKey(d, h) }

async function onDrop(ev, d, h) {
  ev.preventDefault()
  dragOver.value = null
  const l = dragging.value
  dragging.value = null
  if (!l) return
  if (lessonDateKey(l) === isoDate(d) && lessonHour(l) === h) return
  error.value = ''
  try {
    const { data } = await api.put(`/lessons/${l.id}`, {
      date: isoDate(d),
      startTime: `${pad(h)}:00`,
    })
    const idx = lessons.value.findIndex((x) => x.id === data.id)
    if (idx >= 0) lessons.value[idx] = data
    else lessons.value.push(data)
    flash(`Перенесено: ${data.studentName} → ${fmtDateShort(d)}, ${pad(h)}:00`)
  } catch (e) {
    if (e?.response?.status === 400) {
      error.value = errMsg(e, 'Новое время занято — выберите другой слот')
    } else {
      error.value = errMsg(e, 'Не удалось перенести урок')
    }
    loadLessons()
  }
}

// ---------- создание ----------
const createForm = ref(null)
const formError = ref('')
const saving = ref(false)

function onCellClick(d, h) {
  if (dragging.value) return
  formError.value = ''
  createForm.value = {
    date: isoDate(d),
    hour: h,
    time: `${pad(h)}:00`,
    studentId: null,
    duration: 60,
    recurrence: 'Once',
    repeatUntil: '',
  }
}

async function createLesson() {
  const f = createForm.value
  if (!f.studentId) { formError.value = 'Выберите ученика'; return }
  saving.value = true
  formError.value = ''
  try {
    const body = {
      studentId: f.studentId,
      date: f.date,
      startTime: f.time || `${pad(f.hour)}:00`,
      durationMinutes: f.duration,
      recurrence: f.recurrence,
      repeatUntil: f.recurrence === 'Weekly' && f.repeatUntil ? f.repeatUntil : null,
    }
    await api.post('/lessons', body)
    createForm.value = null
    await loadLessons()
    flash('Урок создан')
  } catch (e) {
    formError.value = errMsg(e, 'Не удалось создать урок')
  } finally {
    saving.value = false
  }
}

// ---------- действия ----------
const detail = ref(null)

function openDetail(l) {
  detail.value = l
}

async function complete(l) {
  try {
    const { data } = await api.put(`/lessons/${l.id}/complete`)
    Object.assign(l, data)
    detail.value = null
    flash('Отмечено проведённым')
  } catch (e) {
    error.value = errMsg(e, 'Не удалось отметить урок')
  }
}

async function cancel(l) {
  if (!confirm(`Отменить урок «${l.studentName} · ${fmtDateShort(new Date(l.date))} ${l.startTime}»?`)) return
  try {
    const { data } = await api.put(`/lessons/${l.id}/cancel`)
    Object.assign(l, data)
    detail.value = null
    flash('Урок отменён')
  } catch (e) {
    error.value = errMsg(e, 'Не удалось отменить урок')
  }
}

onMounted(async () => {
  await Promise.all([loadLessons(), loadStudents()])
})
</script>

<style scoped>
.grid {
  display: grid;
  border: 1px solid var(--border);
  border-radius: 8px;
  overflow: hidden;
  background: #fff;
}
.cell {
  border-right: 1px solid var(--border);
  border-bottom: 1px solid var(--border);
  min-height: 44px;
  padding: 4px;
  position: relative;
}
.cell.head {
  background: #fafafa;
  font-size: 13px;
  font-weight: 500;
  text-align: center;
  padding: 8px 4px;
  min-height: 0;
}
.cell.head .date { color: var(--muted); font-weight: 400; }
.cell.head.today { color: var(--accent); }
.cell.head.today .date { color: var(--accent); }
.cell.corner { background: #fafafa; }
.cell.hourlabel {
  color: var(--muted);
  font-size: 12px;
  text-align: right;
  padding: 2px 8px 0 0;
  min-height: 0;
  background: #fafafa;
}
.cell.slot { cursor: pointer; }
.cell.slot:hover::after {
  content: "+";
  position: absolute;
  top: 2px; right: 6px;
  color: #c3c9d1;
  font-size: 14px;
}
.cell.slot.past { background: #fcfcfd; }
.cell.slot.dragover { background: var(--accent-weak); }

.lesson {
  border-radius: 4px;
  padding: 2px 6px;
  margin-top: 2px;
  font-size: 12px;
  line-height: 1.3;
  cursor: grab;
  border-left: 3px solid transparent;
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}
.lesson:active { cursor: grabbing; }
.lesson .lname { display: block; font-weight: 500; }
.lesson .ltime { display: block; opacity: 0.75; font-size: 11px; }

.lesson.st-scheduled { background: var(--st-scheduled-bg); color: var(--st-scheduled-fg); border-left-color: #9ca3af; }
.lesson.st-pending   { background: var(--st-pending-bg);   color: var(--st-pending-fg);   border-left-color: #d4a72c; }
.lesson.st-confirmed { background: var(--st-confirmed-bg); color: var(--st-confirmed-fg); border-left-color: #34a853; }
.lesson.st-completed { background: var(--st-completed-bg); color: var(--st-completed-fg); border-left-color: #5c6bc0; }
.lesson.st-cancelled { background: var(--st-cancelled-bg); color: var(--st-cancelled-fg); border-left-color: #ea867c; opacity: 0.75; text-decoration: line-through; }
</style>
