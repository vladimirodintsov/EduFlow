import { account } from './client'

const key = 'eduflow.telegram-flow'
const purposes = ['login', 'recovery', 'link', 'reauthenticate']

export function takeFragment() {
  const fields = new URLSearchParams(window.location.hash.slice(1))
  window.history.replaceState(window.history.state, '', window.location.pathname + window.location.search)
  return fields
}

export async function startTelegram(purpose, freshProof, channel) {
  const { data } = await account('POST', '/auth/telegram/start', { purpose, freshProof },
    { session: purpose === 'link' || purpose === 'reauthenticate' })
  const url = new URL(data.authorizationUrl)
  if (url.origin !== 'https://oauth.telegram.org') throw new Error('Invalid Telegram origin')
  sessionStorage.setItem(key, JSON.stringify({ purpose, channel }))
  window.location.assign(url.href)
}

export async function finishTelegram(fields, auth) {
  const saved = sessionStorage.getItem(key)
  sessionStorage.removeItem(key)
  const flow = JSON.parse(saved || '{}')
  const { purpose, channel } = flow
  const code = fields.get('code')
  const state = fields.get('state')
  if (!purposes.includes(purpose) || !code || !state) throw new Error('Missing Telegram flow')
  const complete = () => account('POST', '/auth/telegram/callback', { code, state, purpose },
    { session: purpose === 'link' || purpose === 'reauthenticate' })
  if (purpose === 'login' || purpose === 'recovery') {
    await auth.transition(async () => {
      const { data } = await complete()
      if (purpose === 'recovery') await account('POST', '/auth/telegram/recover', { proof: data.proof })
    })
    return {}
  }
  const { data } = await complete()
  return { purpose, proof: data.proof, channel }
}
