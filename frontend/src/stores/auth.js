import { defineStore } from 'pinia'
import api, { getToken, setToken } from '../api/client'

export const useAuthStore = defineStore('auth', {
  state: () => ({
    token: getToken(),
    tutor: null, // { name, defaultCancelCutoffHours, tutorLinked }
  }),
  getters: {
    isLoggedIn: (s) => !!s.token,
  },
  actions: {
    async login(token) {
      setToken(token)
      this.token = token
      // проверка токена через реальный запрос
      const { data } = await api.get('/settings')
      this.tutor = data
      return data
    },
    async fetchSettings() {
      const { data } = await api.get('/settings')
      this.tutor = data
      return data
    },
    logout() {
      setToken('')
      this.token = ''
      this.tutor = null
    },
  },
})
