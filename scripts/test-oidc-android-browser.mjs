import assert from 'node:assert/strict'
import { setTimeout as delay } from 'node:timers/promises'

const port = Number(process.argv[2])
const secret = process.env.COTAFLOW_TEST_OIDC_PASSWORD
assert(Number.isInteger(port) && port > 0 && secret)

let target
for (let attempt = 0; attempt < 20; attempt++) {
  const targets = await (await fetch(`http://127.0.0.1:${port}/json/list`, { signal: AbortSignal.timeout(2000) })).json()
  target = targets.find(item => {
    const url = URL.parse(item.url)
    return url?.origin === 'https://localhost:16443' && url.pathname === '/realms/cotaflow/protocol/openid-connect/auth'
  })
  if (target) break
  await delay(500)
}
assert(target, 'A aba do Keycloak precisa estar aberta no Chrome do emulador.')
const params = new URL(target.url).searchParams
assert.equal(params.get('response_type'), 'code')
assert.equal(params.get('code_challenge_method'), 'S256')
assert.equal(params.get('redirect_uri'), 'br.com.leomarcordeiro.cotaflow:/oauth2redirect')
assert(params.get('state') && params.get('nonce') && params.get('code_challenge'))

// Chromium 124 lists Custom Tabs in /json/list but omits them from the
// browser-level targets exposed to Playwright. Attach to the tab directly.
const ws = new URL(target.webSocketDebuggerUrl)
ws.host = `127.0.0.1:${port}`
const socket = new WebSocket(ws)
await new Promise((resolve, reject) => {
  socket.addEventListener('open', resolve, { once: true })
  socket.addEventListener('error', () => reject(new Error('A conexão com a aba do Chrome falhou.')), { once: true })
})

let sequence = 0
function send(method, params) {
  const id = ++sequence
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      socket.removeEventListener('message', receive)
      reject(new Error(`O Chrome não respondeu ao comando ${method}.`))
    }, 5000)
    function receive(event) {
      const reply = JSON.parse(event.data)
      if (reply.id !== id) return
      clearTimeout(timer)
      socket.removeEventListener('message', receive)
      if (reply.error || reply.result?.exceptionDetails) reject(new Error(`O Chrome rejeitou o comando ${method}.`))
      else resolve(reply.result)
    }
    socket.addEventListener('message', receive)
    socket.send(JSON.stringify({ id, method, params }))
  })
}

async function evaluate(expression) {
  return (await send('Runtime.evaluate', { expression, returnByValue: true, userGesture: true })).result.value
}

try {
  let ready = false
  for (let attempt = 0; attempt < 20; attempt++) {
    ready = await evaluate("Boolean(document.querySelector('#username') && document.querySelector('#password') && document.querySelector('#kc-login'))")
    if (ready) break
    await delay(500)
  }
  if (!ready) {
    const details = await evaluate(`({
      title: document.title,
      state: document.readyState,
      fields: Array.from(document.querySelectorAll('input')).map(input => input.id),
      certificateError: document.body?.innerText?.match(/NET::ERR_[A-Z_]+/)?.[0],
      message: document.body?.innerText?.replace(/https?:\\/\\/\\S+/g, '[URL]')
        .replace(/[A-Za-z0-9_-]{20,}/g, '[redigido]').slice(0, 300)
    })`)
    console.error('Estado da aba antes de preencher credenciais:', details)
    throw new Error('O formulário Keycloak não apareceu na aba Android.')
  }
  await evaluate("document.querySelector('#username').focus()")
  await send('Input.insertText', { text: 'auditor' })
  await evaluate("document.querySelector('#password').focus()")
  await send('Input.insertText', { text: secret })
  assert(await evaluate(`document.querySelector('#username').value === 'auditor' &&
    document.querySelector('#password').value.length === ${secret.length}`),
  'O Chrome precisa preencher os dois campos do formulário.')

  await send('Network.enable')
  let submitted = false
  socket.addEventListener('message', event => {
    const message = JSON.parse(event.data)
    const request = message.method === 'Network.requestWillBeSent' && message.params.request
    if (request?.method === 'POST' && new URL(request.url).pathname.endsWith('/login-actions/authenticate')) submitted = true
  })
  await evaluate("document.querySelector('#kc-login').click(); true")
  for (let attempt = 0; attempt < 20 && !submitted; attempt++) await delay(250)
  assert(submitted, 'O Chrome não enviou o formulário ao Keycloak.')
  console.log('ANDROID BROWSER OK: formulário Keycloak submetido por Authorization Code com PKCE.')
} finally {
  socket.close()
}
