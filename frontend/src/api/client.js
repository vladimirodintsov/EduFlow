import axios from 'axios'

let scope = new AbortController()
let workspaceVersion = null
let onSessionProblem = () => {}

export function invalidateRequests(version = null) {
  scope.abort()
  scope = new AbortController()
  workspaceVersion = version
}

export function handleSessionProblems(handler) {
  onSessionProblem = handler
}

const transport = axios.create({
  baseURL: '/api/v1',
  timeout: 15000,
  withCredentials: true,
})

async function request(method, url, { data, params, workspace = false, session = true, version } = {}) {
  const { signal } = scope
  const headers = {}
  if (workspace || version !== undefined) {
    headers['X-Workspace-Version'] = version ?? workspaceVersion
  }
  try {
    if (method !== 'GET') {
      const csrf = await transport.get('/auth/csrf', { signal })
      headers['X-CSRF-Token'] = csrf.data.token
    }
    const response = await transport.request({ method, url, data, params, headers, signal })
    if (signal.aborted) throw new axios.CanceledError()
    return response
  } catch (error) {
    if (signal.aborted) throw new axios.CanceledError()
    const status = error.response?.status
    if ((session && status === 401) || (workspace && error.response?.data?.code === 'workspace_changed')) {
      onSessionProblem(status)
    }
    throw error
  }
}

export function account(method, url, data, options) {
  return request(method, url, { data, ...options })
}

export default {
  get: (url, { params } = {}) => request('GET', url, { params, workspace: true }),
  post: (url, data) => request('POST', url, { data, workspace: true }),
  put: (url, data) => request('PUT', url, { data, workspace: true }),
  delete: (url) => request('DELETE', url, { workspace: true }),
}

export function errMsg(error, fallback = 'Не удалось выполнить запрос. Попробуйте ещё раз.') {
  const status = error?.response?.status
  const code = error?.response?.data?.code
  if (code === 'invalid_csrf') return 'Не удалось проверить запрос. Повторите действие.'
  if (code === 'invalid_credentials') return 'Проверьте Email и пароль.'
  if (code === 'invalid_challenge') return 'Ссылка недействительна или истекла. Запросите новое письмо в этом браузере.'
  if (code === 'invalid_credential_proof') return 'Подтверждение недействительно или истекло. Начните действие заново.'
  if (status === 401) return 'Сессия истекла. Войдите снова.'
  if (status === 403) return 'У вас нет прав для этого действия.'
  if (status === 409) return 'Рабочее пространство изменилось. Проверьте текущий выбор.'
  if (status === 429) return 'Слишком много запросов. Попробуйте позже.'
  if (status === 503) return 'Способ временно недоступен. Попробуйте позже.'
  if (!error?.response && !axios.isCancel(error)) return 'Нет связи с сервером. Проверьте подключение и повторите.'
  return error?.response?.data?.error || fallback
}
