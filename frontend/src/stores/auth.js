import { defineStore } from 'pinia'
import { account, handleSessionProblems, invalidateRequests, errMsg } from '../api/client'

const channel = typeof BroadcastChannel === 'function' ? new BroadcastChannel('eduflow-session') : null
let loading

export const useAuthStore = defineStore('auth', {
  state: () => ({ profile: null, ready: false, busy: false, epoch: 0, expired: false, feedback: '' }),
  getters: {
    activeWorkspace: (s) => s.profile?.memberships.find(m => m.membershipId === s.profile.activeMembershipId),
  },
  actions: {
    clear(expired = false) {
      invalidateRequests()
      this.epoch++
      this.profile = null
      this.expired = expired
    },
    async refresh() {
      const epoch = this.epoch
      try {
        const { data } = await account('GET', '/me', undefined, { session: false })
        if (epoch !== this.epoch) return
        const previous = this.profile
        if (!previous || previous.userId !== data.userId || previous.workspaceVersion !== data.workspaceVersion ||
            previous.activeMembershipId !== data.activeMembershipId) {
          this.clear()
          invalidateRequests(data.workspaceVersion)
        }
        this.profile = data
      } catch (error) {
        if (epoch !== this.epoch) return
        if (error.response?.status !== 401) throw error
        this.clear(!!this.profile)
      }
      this.ready = true
    },
    ensure() {
      if (this.ready) return Promise.resolve()
      loading ??= this.refresh().finally(() => { loading = null })
      return loading
    },
    async transition(operation) {
      if (this.busy) return
      this.busy = true
      this.feedback = ''
      this.clear()
      try {
        const result = await operation()
        channel?.postMessage('changed')
        return result
      } catch (error) {
        this.feedback = errMsg(error)
        throw error
      } finally {
        try { await this.refresh() } finally { this.busy = false }
      }
    },
    login(email, password) {
      return this.transition(() => account('POST', '/auth/login', { email, password }, { session: false }))
    },
    logout() {
      return this.transition(() => account('POST', '/auth/logout'))
    },
    select(membershipId) {
      const version = this.profile.workspaceVersion
      return this.transition(() => account('POST', '/session/workspace', { membershipId }, { version }))
    },
    create(name) {
      return this.transition(() => account('POST', '/workspaces/become-teacher', { name }))
    },
    revoke(device) {
      const revoke = () => account('POST', '/sessions/' + encodeURIComponent(device.id) + '/revoke')
      return device.current ? this.transition(revoke) : revoke()
    },
    connect(onExpired) {
      const reload = async () => {
        if (this.busy) return
        this.clear()
        try { await this.refresh() } catch { this.ready = false }
        if (!this.profile) onExpired()
      }
      handleSessionProblems((status) => {
        if (status === 401) {
          this.clear(true)
          onExpired()
        } else void reload()
      })
      if (channel) channel.onmessage = (event) => {
        if (event.data === 'changed') void reload()
      }
    },
  },
})
