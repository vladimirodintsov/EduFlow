<script setup>
import { money, statuses } from '../lessons'
defineProps({ lessons: { type: Array, required: true } })
</script>

<template>
  <RouterLink v-for="l in lessons" :key="l.id" class="item-link lesson-row"
    :to="{ path: '/schedule', query: { date: l.date, lesson: l.id } }">
    <time>{{ l.date.slice(5).split('-').reverse().join('.') }}<br>{{ l.startTime }}</time>
    <div><strong>{{ l.studentName }}</strong><br><span class="hint">{{ l.durationMinutes }} мин · {{ money(l.price) }}</span></div>
    <small :class="'state-' + l.status">{{ statuses[l.status] }}</small>
  </RouterLink>
</template>

<style scoped>
.lesson-row { width: 100%; padding: 14px 0; border-top: 1px solid var(--border); }
time { color: var(--accent); font-weight: 600; flex: none; }
small { margin-left: auto; padding: 4px 8px; border-radius: 8px; color: var(--accent); background: var(--accent-weak); }
.state-2 { color: var(--ef-color-success); background: var(--ef-color-success-bg); }
.state-4 { color: var(--ef-color-danger); background: var(--ef-color-danger-bg); }
@media(max-width:480px) {
  .lesson-row { display: grid; grid-template-columns: auto 1fr; gap: 6px 12px; }
  small { grid-column: 2; margin: 0 auto 0 0; }
}
</style>
