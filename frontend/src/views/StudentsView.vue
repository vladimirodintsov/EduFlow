<template>
  <div class="page">
    <div class="page-head">
      <h1>Ученики</h1>
      <button class="btn btn-primary" @click="openCreate">+ Новый ученик</button>
    </div>

    <div v-if="error" class="alert alert-error">{{ error }}</div>
    <div v-if="notice" class="alert alert-ok">{{ notice }}</div>

    <table class="data">
      <thead>
        <tr>
          <th>Имя</th>
          <th>Контакт</th>
          <th>Цена</th>
          <th>Telegram</th>
          <th>Правило отмен</th>
          <th style="width: 260px"></th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="s in students" :key="s.id">
          <td>{{ s.name }}</td>
          <td class="hint">{{ s.contact || '—' }}</td>
          <td>{{ formatPrice(s.lessonPrice) }}</td>
          <td>
            <span class="badge" :class="s.isLinked ? 'ok' : 'no'">
              {{ s.isLinked ? 'привязан' : 'не привязан' }}
            </span>
          </td>
          <td>
            <label class="switch" :title="s.cancellationRuleEnabled ? 'Правило включено' : 'Правило выключено'">
              <input type="checkbox" :checked="s.cancellationRuleEnabled"
                     @change="toggleRule(s, $event.target.checked)" />
              <span class="track"></span>
            </label>
            <template v-if="s.cancellationRuleEnabled">
              <input
                v-model.number="s.cancelCutoffHours"
                type="number" min="1" max="72"
                style="width: 64px; display: inline-block; margin-left: 8px; padding: 3px 8px"
                title="Порог отмены, часов до начала"
                @change="saveCutoff(s)"
              /> ч
            </template>
          </td>
          <td style="text-align: right; white-space: nowrap">
            <button class="btn btn-sm" @click="invite(s)">Сгенерировать инвайт</button>
            <button class="btn btn-sm" @click="openEdit(s)">Изменить</button>
            <button class="btn btn-sm btn-danger" @click="remove(s)">Удалить</button>
          </td>
        </tr>
        <tr v-if="!loading && students.length === 0">
          <td colspan="6" class="hint" style="text-align: center; padding: 24px">
            Пока никого — создайте первого ученика.
          </td>
        </tr>
      </tbody>
    </table>

    <!-- создание/правка -->
    <div v-if="form" class="modal-backdrop" @click.self="form = null">
      <form class="modal" @submit.prevent="save">
        <h2>{{ form.id ? 'Изменить ученика' : 'Новый ученик' }}</h2>
        <div v-if="formError" class="alert alert-error">{{ formError }}</div>

        <div class="field">
          <label>Имя *</label>
          <input v-model.trim="form.name" type="text" required autofocus />
        </div>
        <div class="field">
          <label>Контакт (ник / ссылка ТГ)</label>
          <input v-model.trim="form.contact" type="text" placeholder="@username или https://t.me/…" />
        </div>
        <div class="field">
          <label>Стоимость занятия</label>
          <input v-model.number="form.lessonPrice" type="number" min="0" step="50" />
        </div>

        <div class="modal-actions">
          <button type="button" class="btn" @click="form = null">Отмена</button>
          <button type="submit" class="btn btn-primary" :disabled="saving">
            {{ saving ? 'Сохраняем…' : 'Сохранить' }}
          </button>
        </div>
      </form>
    </div>

    <!-- результат инвайта -->
    <div v-if="inviteResult" class="modal-backdrop" @click.self="inviteResult = null">
      <div class="modal">
        <h2>Инвайт для «{{ inviteResult.studentName }}»</h2>
        <p class="hint" style="margin-top: 0">
          Отправьте ученику ссылку — она привяжет его Telegram-чат к карточке.
        </p>
        <div class="field">
          <input :value="inviteResult.botStartLink" type="text" readonly ref="linkInput" @click="selectLink" />
        </div>
        <div class="modal-actions">
          <button class="btn" @click="inviteResult = null">Закрыть</button>
          <button class="btn btn-primary" @click="copyLink">{{ copied ? 'Скопировано ✓' : 'Копировать' }}</button>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup>
import { ref, onMounted } from 'vue'
import api, { errMsg } from '../api/client'

const students = ref([])
const loading = ref(true)
const error = ref('')
const notice = ref('')

const form = ref(null) // { id?, name, contact, lessonPrice }
const formError = ref('')
const saving = ref(false)

const inviteResult = ref(null)
const copied = ref(false)
const linkInput = ref(null)

function flash(msg) {
  notice.value = msg
  setTimeout(() => (notice.value = ''), 3000)
}

function formatPrice(p) {
  const n = Number(p)
  if (!Number.isFinite(n)) return '—'
  return `${n.toLocaleString('ru-RU')} ₽`
}

async function load() {
  loading.value = true
  error.value = ''
  try {
    const { data } = await api.get('/students')
    students.value = data
  } catch (e) {
    error.value = errMsg(e, 'Не удалось загрузить учеников')
  } finally {
    loading.value = false
  }
}

function openCreate() {
  formError.value = ''
  form.value = { name: '', contact: '', lessonPrice: 1000 }
}

function openEdit(s) {
  formError.value = ''
  form.value = { id: s.id, name: s.name, contact: s.contact, lessonPrice: Number(s.lessonPrice) }
}

async function save() {
  saving.value = true
  formError.value = ''
  try {
    const f = form.value
    if (f.id) {
      await api.put(`/students/${f.id}`, {
        name: f.name, contact: f.contact, lessonPrice: f.lessonPrice,
      })
    } else {
      await api.post('/students', {
        name: f.name, contact: f.contact, lessonPrice: f.lessonPrice,
      })
    }
    form.value = null
    await load()
    flash('Сохранено')
  } catch (e) {
    formError.value = errMsg(e, 'Не удалось сохранить')
  } finally {
    saving.value = false
  }
}

async function remove(s) {
  if (!confirm(`Удалить ученика «${s.name}»?`)) return
  try {
    await api.delete(`/students/${s.id}`)
    await load()
    flash('Ученик удалён')
  } catch (e) {
    error.value = errMsg(e, 'Не удалось удалить')
  }
}

// тумблер правила отмен + cutoff
async function patchStudent(s, payload, okMsg) {
  error.value = ''
  try {
    const { data } = await api.put(`/students/${s.id}`, payload)
    Object.assign(s, data)
    if (okMsg) flash(okMsg)
  } catch (e) {
    error.value = errMsg(e, 'Не удалось обновить правило отмен')
    await load()
  }
}

function toggleRule(s, enabled) {
  patchStudent(s, { cancellationRuleEnabled: enabled }, null)
}

function saveCutoff(s) {
  const h = Math.max(1, Math.floor(Number(s.cancelCutoffHours) || 1))
  patchStudent(s, { cancelCutoffHours: h }, `Порог: ${h} ч`)
}

async function invite(s) {
  error.value = ''
  copied.value = false
  try {
    const { data } = await api.post(`/students/${s.id}/invite`)
    inviteResult.value = data
  } catch (e) {
    error.value = errMsg(e, 'Не удалось создать инвайт')
  }
}

function selectLink() {
  linkInput.value?.select()
}

async function copyLink() {
  const link = inviteResult.value?.botStartLink || ''
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(link)
    } else {
      selectLink()
      document.execCommand('copy')
    }
    copied.value = true
    setTimeout(() => (copied.value = false), 2000)
  } catch {
    selectLink()
  }
}

onMounted(load)
</script>
