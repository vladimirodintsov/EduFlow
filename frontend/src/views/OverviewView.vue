<script setup>
import { computed, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import api, { errMsg } from '../api/client'
import { localDay, money, summarize } from '../lessons'
import LessonList from '../components/LessonList.vue'

const analytics = useRoute().meta.analytics
const now = ref(new Date())
const month = ref(new Date(now.value.getFullYear(), now.value.getMonth(), 1))
const day = n => localDay(new Date(month.value.getFullYear(), month.value.getMonth(), n))
const days = computed(() => new Date(month.value.getFullYear(), month.value.getMonth() + 1, 0).getDate())
const label = computed(() => month.value.toLocaleDateString('ru-RU', { month: 'long', year: 'numeric' }))
const rows = ref([])
const students = ref(null)
const error = ref('')
const studentError = ref('')
const loading = ref(true)
let version = 0

function shift(n) {
  month.value = new Date(month.value.getFullYear(), month.value.getMonth() + n, 1)
}

async function load() {
  const request = ++version
  loading.value = true
  error.value = ''
  now.value = new Date()
  try {
    const { data } = await api.get('/lessons', { params: { from: day(1), to: day(days.value) } })
    if (version === request) rows.value = data
  } catch (e) {
    if (version === request) error.value = errMsg(e)
  } finally {
    if (version === request) loading.value = false
  }
}

async function loadStudents() {
  studentError.value = ''
  try { students.value = (await api.get('/students')).data }
  catch (e) { studentError.value = errMsg(e) }
}
watch(month, load, { immediate: true })
if (!analytics) loadStudents()

const totals = computed(() => summarize(rows.value, now.value))
const metrics = computed(() => [
  ['Заработано', money(totals.value.earned), 'M8 21V3h6a5 5 0 0 1 0 10H5m0 4h10'],
  ['Проведено занятий', totals.value.count, 'M3 5h18v16H3zM7 3v4m10-4v4M3 10h18m-13 5 3 3 5-5'],
  ['Средняя стоимость', totals.value.count ? money(totals.value.average) : '—', 'M3 4v16h18M7 15v-3m5 3V6m5 9V9'],
  ['Ожидается', money(totals.value.expected), 'M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M12 7v5l4 2'],
])
const today = computed(() => rows.value.filter(l => l.date === localDay(now.value)))
const series = computed(() => {
  const result = []
  let sum = 0
  for (let n = 1; n <= days.value; n++) {
    const cents = totals.value.daily[day(n)] || 0
    sum += cents
    result.push({ n, amount: cents / 100, sum: sum / 100 })
  }
  return result
})
const points = computed(() => '0,160 ' + series.value.map(({ n, sum }) =>
  (600 * n / days.value) + ',' + (160 - 150 * sum / (totals.value.earned || 1))).join(' '))
</script>

<template>
  <main class="page">
    <div class="page-head">
      <h1>{{ analytics ? 'Заработок' : 'Главная' }}</h1>
      <div v-if="analytics" class="spread">
        <button class="btn" aria-label="Предыдущий месяц" @click="shift(-1)">←</button>
        <strong>{{ label }}</strong>
        <button class="btn" aria-label="Следующий месяц" @click="shift(1)">→</button>
      </div>
      <RouterLink v-else class="btn btn-primary" to="/schedule?new=1">+ Занятие</RouterLink>
    </div>
    <div class="stack">
      <p v-if="loading" role="status">Загружаем занятия…</p>
      <div v-else-if="error" role="alert">{{ error }} <button class="btn" @click="load">Повторить</button></div>
      <template v-else>
        <div class="metrics">
          <div v-for="[title, value, icon] in metrics" :key="title" class="panel">
            <div class="metric-label">
              <svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor"
                stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path :d="icon" /></svg>
              {{ title }}
            </div>
            <strong>{{ value }}</strong>
          </div>
        </div>
        <div :class="{ columns: !analytics }">
          <section class="panel">
            <div class="spread">
              <h2>Заработок за {{ label }}</h2>
              <RouterLink v-if="!analytics" to="/analytics">По месяцам →</RouterLink>
            </div>
            <p class="hint">Расчёт по текущим ставкам учеников. В прогноз входят будущие запланированные и подтверждённые занятия.</p>
            <template v-if="totals.count">
              <div class="spread"><strong>{{ money(totals.earned) }}</strong> Нарастающим итогом</div>
              <svg viewBox="0 0 600 166" preserveAspectRatio="none" aria-hidden="true">
                <path d="M0 10H600M0 60H600M0 110H600M0 160H600" stroke="var(--border)" stroke-dasharray="5 4" />
                <polygon :points="points + ' 600,160'" fill="var(--accent-weak)" />
                <polyline :points="points" fill="none" stroke="var(--ef-color-brand)" stroke-width="3" vector-effect="non-scaling-stroke" />
              </svg>
              <div class="ticks hint"><span v-for="n in [1,7,14,21,days]" :key="n" :style="{ left: (100 * n / days) + '%' }">{{ n }}</span></div>
              <details>
                <summary>По дням</summary>
                <div v-for="d in series" :key="d.n" class="spread">
                  <span>{{ d.n }} число</span><strong>{{ money(d.amount) }}</strong>
                </div>
              </details>
            </template>
            <p v-else>За этот месяц пока нет проведённых занятий.</p>
          </section>
          <section v-if="!analytics" class="panel">
            <div class="spread"><h2>Сегодня, {{ now.toLocaleDateString('ru-RU', {day:'numeric', month:'long'}) }}</h2>
              <RouterLink to="/schedule">Расписание →</RouterLink></div>
            <LessonList :lessons="today" />
            <p v-if="!today.length">На сегодня занятий нет.</p>
          </section>
        </div>
        <section v-if="analytics" class="panel">
          <h2>Проведённые занятия</h2>
          <LessonList :lessons="rows.filter(l => l.status === 3)" />
          <p v-if="!totals.count">Выберите другой месяц или отметьте проведённый урок в расписании.</p>
        </section>
      </template>
      <section v-if="!analytics" class="panel">
        <div class="spread"><h2>Ученики</h2><RouterLink to="/students">Все ученики →</RouterLink></div>
        <div v-if="studentError" role="alert">{{ studentError }} <button class="btn" @click="loadStudents">Повторить</button></div>
        <p v-else-if="!students" role="status">Загружаем учеников…</p>
        <div v-else-if="students.length" class="roster">
          <RouterLink v-for="s in students.slice(0,4)" :key="s.id" :to="'/students/' + s.id" class="item-link">
            <span aria-hidden="true" class="initial">{{ s.name[0] }}</span>{{ s.name }}
          </RouterLink>
        </div>
        <RouterLink v-else class="btn" to="/students?new=1">Добавить первого ученика</RouterLink>
      </section>
    </div>
  </main>
</template>

<style scoped>
.metrics, .columns, .roster { display: grid; gap: var(--gap); grid-template-columns: repeat(4,minmax(0,1fr)); }
.metrics strong { display: block; font-size: clamp(22px, 2vw, 34px); margin-top: 8px; }
.metrics > :first-child strong { color: var(--accent); }
.columns { grid-template-columns: 3fr 2fr; align-items: start; }
.metric-label { display: flex; gap: 8px; align-items: center; }
.metric-label svg { width: 30px; flex: none; padding: 5px; border-radius: 8px; background: var(--accent-weak); color: var(--accent); }
.panel > svg { display: block; width: 100%; height: 186px; margin-top: 12px; }
.ticks { position: relative; height: 20px; }
.ticks span { white-space: nowrap; position: absolute; transform: translateX(-50%); }
summary { cursor: pointer; color: var(--accent); padding-top: 16px; min-height: 44px; }
@media(max-width:1100px) {
  .columns { grid-template-columns: minmax(0,1fr); }
  .metrics, .roster { grid-template-columns: repeat(2,minmax(0,1fr)); }
}
@media(max-width:480px) {
  .metrics .panel { padding: 12px; font-size: 13px; }
  .metrics strong { font-size: 18px; }
  .metric-label { align-items: start; flex-direction: column; }
  .roster { grid-template-columns: 1fr; }
}
@media(max-width:359px) { .metrics { grid-template-columns: 1fr; } }
</style>
