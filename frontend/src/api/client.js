import axios from 'axios'

export const TOKEN_KEY = 'eduflow_admin_token'

export function getToken() {
  return localStorage.getItem(TOKEN_KEY) || ''
}

export function setToken(token) {
  if (token) localStorage.setItem(TOKEN_KEY, token)
  else localStorage.removeItem(TOKEN_KEY)
}

const api = axios.create({
  // base URL http://localhost:5000/api (в dev vite проксирует /api туда же)
  baseURL: import.meta.env.VITE_API_BASE || 'http://localhost:5000/api',
  timeout: 10000,
})

// Авторизация веб-кабинета: заголовок X-Admin-Token (вводится на экране логина)
api.interceptors.request.use((config) => {
  const token = getToken()
  if (token) config.headers['X-Admin-Token'] = token
  return config
})

api.interceptors.response.use(
  (r) => r,
  (err) => {
    if (err.response && err.response.status === 401) {
      setToken('')
      if (window.location.pathname !== '/login') {
        window.location.href = '/login'
      }
    }
    return Promise.reject(err)
  }
)

/** Человекочитаемая ошибка из тела ответа бэкенда ({ error: "..." }) */
export function errMsg(e, fallback = 'Что-то пошло не так') {
  return (e?.response?.data?.error) || e?.message || fallback
}

export default api
