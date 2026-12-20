import { test, expect } from '@playwright/test'

const memberships = [
  { membershipId: 'member-a', tenantId: 'a', name: 'Пространство А', role: 'Owner' },
  { membershipId: 'member-b', tenantId: 'b', name: 'Пространство Б', role: 'Owner' },
]

async function fixture(page, signedIn = false) {
  const state = { signedIn, version: 1, member: 'member-a', sent: [], devices: 2, students: null }
  await page.route('**/api/v1/**', async (route) => {
    const req = route.request()
    const path = new URL(req.url()).pathname.slice('/api/v1'.length)
    const method = req.method()
    const auth = { userId: 'teacher', memberships, activeMembershipId: state.member, workspaceVersion: state.version }
    if (path === '/auth/csrf') {
      return route.fulfill({ json: { token: state.invalidCsrf ? 'invalid-token' : 'request-token' } })
    }
    if (method !== 'GET') {
      const data = req.postData() ? req.postDataJSON() : undefined
      state.sent.push({ path, data, csrf: req.headers()['x-csrf-token'], version: req.headers()['x-workspace-version'] })
      if (req.headers()['x-csrf-token'] !== 'request-token') return route.fulfill({ status: 400, json: { code: 'invalid_csrf' } })
    }
    switch (path) {
      case '/me': return state.signedIn ? route.fulfill({ json: auth }) : route.fulfill({ status: 401 })
      case '/auth/login':
      case '/auth/telegram/callback':
        state.signedIn = true
        return route.fulfill({ status: 204, headers: { 'Set-Cookie': '__Host-eduflow=fixture; Secure; HttpOnly; Path=/' } })
      case '/auth/logout':
        state.signedIn = false
        return route.fulfill({ status: 204 })
      case '/auth/register':
      case '/auth/forgot-password': return route.fulfill({ status: 202 })
      case '/auth/reset-password':
      case '/auth/confirm-email': return route.fulfill({ status: 204 })
      case '/auth/telegram/start':
        return route.fulfill({ json: { authorizationUrl: 'https://oauth.telegram.org/auth' } })
      case '/session/workspace':
        if (Number(req.headers()['x-workspace-version']) !== state.version)
          return route.fulfill({ status: 409, json: { code: 'workspace_changed' } })
        state.member = req.postDataJSON().membershipId
        state.version++
        return route.fulfill({ json: { workspaceVersion: state.version } })
      case '/students':
        if (state.students) return state.students(route)
        return route.fulfill({ json: [] })
      case '/auth/methods': return route.fulfill({ json: { email: true, telegram: !state.unlinked } })
      case '/auth/methods/email/reauthenticate': return route.fulfill({ json: { proof: 'a'.repeat(64) } })
      case '/auth/methods/telegram/unlink':
        state.unlinked = true
        state.member = null
        state.version = 0
        return route.fulfill({ status: 204 })
      case '/sessions': return route.fulfill({ json: [
        { id: 'current', current: true, lastSeenAt: '2026-01-01T00:00:00Z' },
        ...(state.devices === 2 ? [{ id: 'other', device: 'Firefox', lastSeenAt: '2026-01-01T00:00:00Z' }] : []),
      ] })
      case '/sessions/other/revoke':
        state.devices = 1
        return route.fulfill({ status: 204 })
      case '/sessions/current/revoke':
        state.signedIn = false
        return route.fulfill({ status: 204 })
      default: return route.fulfill({ status: 404 })
    }
  })
  return state
}

test('Email login uses CSRF and keeps the session out of web storage', async ({ page }) => {
  const state = await fixture(page)
  await page.goto('/login')
  await page.getByLabel('Email', { exact: true }).fill('teacher@example.test')
  await page.getByLabel('Пароль', { exact: true }).fill('synthetic passphrase')
  await page.getByRole('button', { name: 'Войти', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'Главная' })).toBeVisible()
  expect(state.sent[0]).toMatchObject({ path: '/auth/login', csrf: 'request-token' })
  expect(await page.evaluate(() => [localStorage.length, sessionStorage.length, document.cookie])).toEqual([0, 0, ''])
  await page.getByRole('button', { name: 'Выйти' }).click()
  await expect(page).toHaveURL(/\/login$/)
  expect(state.sent.at(-1)).toMatchObject({ path: '/auth/logout', csrf: 'request-token' })
})

test('CSRF rejection is shown without retrying the mutation', async ({ page }) => {
  const state = await fixture(page)
  state.invalidCsrf = true
  await page.goto('/login')
  await page.getByLabel('Email', { exact: true }).fill('teacher@example.test')
  await page.getByLabel('Пароль', { exact: true }).fill('synthetic passphrase')
  await page.getByRole('button', { name: 'Войти', exact: true }).click()
  await expect(page.getByRole('alert')).toContainText('Не удалось проверить запрос')
  expect(state.sent.filter(request => request.path === '/auth/login')).toHaveLength(1)
  await expect(page).toHaveURL(/\/login$/)
})

test('Telegram uses the callback once and removes the callback fragment', async ({ page }) => {
  const state = await fixture(page)
  await page.route('https://oauth.telegram.org/**', route => route.fulfill({
    status: 302, headers: { location: 'http://127.0.0.1:15174/auth/callback#state=synthetic-state&code=synthetic-code' },
  }))
  await page.goto('/login')
  await page.getByRole('button', { name: 'Войти через Telegram' }).click()
  await expect(page).toHaveURL(/\/settings$/)
  expect(state.sent.at(-1)).toMatchObject({
    path: '/auth/telegram/callback', csrf: 'request-token',
    data: { purpose: 'login', state: 'synthetic-state', code: 'synthetic-code' },
  })
  expect(await page.evaluate(() => sessionStorage.length)).toBe(0)
  await page.goto('/auth/callback#state=replay&code=replay')
  await expect(page.getByRole('alert')).toBeVisible()
  expect(state.sent.filter(r => r.path === '/auth/telegram/callback')).toHaveLength(1)
})

test('Registration and password recovery request neutral emails', async ({ page }) => {
  const state = await fixture(page)
  for (const path of ['/register', '/forgot']) {
    await page.goto(path)
    await page.getByLabel('Email', { exact: true }).fill('teacher@example.test')
    await page.getByRole('button', { name: 'Отправить письмо' }).click()
    await expect(page.getByText(/Если адрес подходит/)).toBeVisible()
  }
  expect(state.sent.map(request => [request.path, request.csrf])).toEqual([
    ['/auth/register', 'request-token'], ['/auth/forgot-password', 'request-token'],
  ])
  await page.goto('/reset#token=synthetic-reset-token')
  await page.locator('input[autocomplete="new-password"]').fill('new synthetic passphrase')
  await page.getByRole('button', { name: 'Сохранить пароль' }).click()
  await expect(page.getByText(/Пароль сохранён/)).toBeVisible()
  expect(state.sent.at(-1)).toMatchObject({ path: '/auth/reset-password', csrf: 'request-token' })
})

test('Removing Telegram requires a fresh Email proof and reloads session context', async ({ page }) => {
  const state = await fixture(page, true)
  await page.goto('/settings/security')
  await page.getByRole('button', { name: 'Отвязать Telegram' }).click()
  await page.getByLabel('Пароль от аккаунта').fill('synthetic passphrase')
  await page.getByRole('button', { name: 'Подтвердить отвязку' }).click()
  await expect(page.getByRole('button', { name: 'Привязать Telegram' })).toBeVisible()
  expect(state.sent.slice(-2).map(request => request.path)).toEqual([
    '/auth/methods/email/reauthenticate', '/auth/methods/telegram/unlink',
  ])
  expect(state.sent.at(-1).data).toEqual({ proof: 'a'.repeat(64) })
  await expect(page.getByRole('link', { name: 'Ученики' })).toHaveCount(0)
})

test('Email challenge takes the link fragment out of history before sending the password', async ({ page }) => {
  const state = await fixture(page)
  await page.goto('/verify#token=synthetic-email-token')
  await expect(page).toHaveURL(/\/verify$/)
  await page.getByLabel('Новый пароль').fill('synthetic passphrase')
  await page.getByRole('button', { name: 'Сохранить пароль' }).click()
  await expect(page.getByText('Email подтверждён. Теперь можно войти.')).toBeVisible()
  expect(state.sent.at(-1)).toMatchObject({
    path: '/auth/confirm-email', csrf: 'request-token', data: { token: 'synthetic-email-token' },
  })
})

test('Switching workspace cancels the previous data request and uses the new version', async ({ page }) => {
  const state = await fixture(page, true)
  let started
  let release
  const pending = new Promise(resolve => { started = resolve })
  const delayed = new Promise(resolve => { release = resolve })
  state.students = async route => {
    if (route.request().headers()['x-workspace-version'] === '1') {
      started()
      await delayed
      await route.fulfill({ json: [{ id: 'a', name: 'Карточка из А', lessonPrice: 100 }] }).catch(() => {})
      return
    }
    await route.fulfill({ json: [{ id: 'b', name: 'Карточка из Б', lessonPrice: 100 }] })
  }
  await page.goto('/students')
  await pending
  await page.getByRole('link', { name: 'Настройки', exact: true }).click()
  await page.evaluate(async () => {
    const { default: api } = await import('/src/api/client.js')
    window.pendingOldScope = api.get('/students').then(() => 'accepted', error => error.code)
  })
  await page.getByLabel('Доступные пространства').selectOption('member-b')
  await page.getByRole('button', { name: 'Выбрать пространство' }).click()
  await expect(page.getByText('Сейчас выбрано:')).toContainText('Пространство Б')
  release()
  expect(await page.evaluate(() => window.pendingOldScope)).toBe('ERR_CANCELED')
  await page.getByRole('link', { name: 'Ученики' }).click()
  await expect(page.getByText('Карточка из Б')).toBeVisible()
  await expect(page.getByText('Карточка из А')).toHaveCount(0)
  expect(state.sent.at(-1)).toMatchObject({ path: '/session/workspace', version: '1', csrf: 'request-token' })
})

test('Revokes another device and then the current session', async ({ page }) => {
  const state = await fixture(page, true)
  await page.goto('/settings/security')
  await page.getByRole('listitem').filter({ hasText: 'Firefox' }).getByRole('button').click()
  await page.getByRole('button', { name: 'Подтвердить отзыв' }).click()
  await expect(page.getByText('Firefox')).toHaveCount(0)
  await expect(page.getByText('Это устройство')).toBeVisible()
  await page.getByRole('button', { name: 'Отозвать сессию' }).click()
  await page.getByRole('button', { name: 'Подтвердить отзыв' }).click()
  await expect(page).toHaveURL(/\/login$/)
  expect(state.sent.slice(-2).map(x => [x.path, x.csrf])).toEqual([
    ['/sessions/other/revoke', 'request-token'], ['/sessions/current/revoke', 'request-token'],
  ])
})

for (const width of [320, 360, 390, 768, 1024, 1280, 1440]) {
  test('Auth and settings fit at ' + width + ' CSS px', async ({ page }) => {
    await fixture(page, true)
    await page.setViewportSize({ width, height: 900 })
    for (const path of ['/login', '/register', '/forgot', '/settings/security']) {
      await page.goto(path)
      await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width)
    }
    if ([320, 390, 1280, 1440].includes(width)) {
      await page.goto('/login')
      await page.screenshot({ path: test.info().outputPath('login.png') })
    }
  })
}

for (const width of [320, 390, 1280, 1440]) {
  test(`Telegram booking controls at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 })
    await fixture(page, true)
    const student = '11111111-1111-1111-1111-111111111111'
    await page.route('**/api/v1/students/' + student, r =>
      r.fulfill({ json: { id: student, name: 'Вера Демо', lessonPrice: 1500 } }))
    await page.route('**/api/v1/students/*/telegram-invite', r =>
      r.fulfill({ json: { botStartLink: 'https://t.me/demo_bot?start=inv_demo' } }))
    await page.route('**/api/v1/lessons?*', r => r.fulfill({ json: [] }))
    await page.goto('/students/' + student)
    await page.getByRole('button', { name: 'Пригласить в Telegram' }).click()
    await expect(page.getByLabel('Ссылка для ученика')).toHaveValue(/inv_demo/)
    await page.getByText('Отозвать приглашение').click()
    await expect(page.getByText('Открытые приглашения отозваны.')).toBeVisible()

    let slots = []
    let requests = [{ lessonId: 'demo', studentName: 'Вера Демо', date: '2030-10-10', startTime: '10:00', durationMinutes: 60 }]
    await page.route('**/api/v1/slots**', r => {
      if (r.request().method() === 'POST') slots = [{ ...r.request().postDataJSON(), id: 'slot' }]
      if (r.request().method() === 'DELETE') slots = []
      return r.fulfill({ json: slots })
    })
    await page.route('**/api/v1/requests**', r => {
      if (r.request().method() === 'PUT') requests = []
      return r.fulfill({ json: requests })
    })
    await page.goto('/schedule')
    await page.locator('summary').filter({ hasText: 'Заявки' }).click()
    await expect(page.locator('.booking summary')).toHaveText('Заявки (1) и свободное время')
    await page.getByRole('button', { name: 'Добавить слот' }).click()
    await expect(page.getByText('Пн · 16:00 · 60 мин')).toBeVisible()
    expect(await page.locator('.booking').evaluate(el => el.scrollWidth <= el.clientWidth)).toBeTruthy()
    await page.getByText('Убрать', { exact: true }).click()
    await page.getByRole('button', { name: 'Принять', exact: true }).click()
    await expect(page.getByText('Новых заявок нет')).toBeVisible()
  })
}
