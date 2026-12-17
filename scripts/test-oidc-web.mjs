import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { createServer } from 'node:https'
import { createRequire } from 'node:module'
import { extname, resolve, sep } from 'node:path'

const require = createRequire(new URL('../frontend/package.json', import.meta.url))
const { chromium } = require('playwright')
const [work, reactUrl, flutterUrl, apiUrl] = process.argv.slice(2)
const tls = { key: await readFile(resolve(work, 'server.key')), cert: await readFile(resolve(work, 'server.crt')) }
const mediaTypes = new Map([
  ['.html', 'text/html'], ['.js', 'text/javascript'], ['.css', 'text/css'],
  ['.json', 'application/json'], ['.wasm', 'application/wasm'], ['.png', 'image/png'],
])

async function serve(directory, address) {
  const root = resolve(directory)
  const server = createServer(tls, async (req, res) => {
    try {
      const path = new URL(req.url, address).pathname
      const file = resolve(root, path === '/' || path === '/auth/callback' ? 'index.html' : '.' + path)
      if (!file.startsWith(root + sep)) throw new Error('Caminho inválido.')
      const body = await readFile(file)
      res.writeHead(200, { 'content-type': mediaTypes.get(extname(file)) ?? 'application/octet-stream', 'referrer-policy': 'no-referrer' })
      res.end(body)
    } catch {
      res.writeHead(404).end()
    }
  })
  await new Promise((done, fail) => server.once('error', fail).listen(new URL(address).port, '127.0.0.1', done))
  return server
}

async function authorize(page, name) {
  await page.locator('#username').fill(name)
  await page.locator('#password').fill(process.env.COTAFLOW_TEST_OIDC_PASSWORD)
  await page.locator('#kc-login').click()
}

function proposals(page) {
  return page.waitForResponse(response => {
    const url = new URL(response.url())
    return url.origin === apiUrl && url.pathname === '/api/v1/proposals' &&
      response.request().method() === 'GET'
  })
}

async function checkProposal(response) {
  assert.equal(response.status(), 200, 'A consulta autenticada deve retornar HTTP 200.')
  const page = await response.json()
  assert.equal(page.total, 1)
  assert.equal(page.items[0].applicantCode, 'LOAD-1')
}

const servers = []
let browser
try {
  servers.push(await serve('frontend/dist', reactUrl), await serve('mobile/build/web', flutterUrl))
  browser = await chromium.launch(process.platform === 'win32' ? { channel: 'msedge' } : {})
  const context = await browser.newContext({ ignoreHTTPSErrors: true })
  const requests = []
  context.on('response', response => {
    const url = new URL(response.url())
    if (url.pathname.includes('/protocol/openid-connect/') || url.pathname.includes('/login-actions/') ||
      url.pathname === '/auth/callback' || url.pathname.startsWith('/api/')) {
      requests.push(`${response.request().method()} ${url.pathname} HTTP ${response.status()}`)
    }
    if (url.pathname.endsWith('/protocol/openid-connect/auth') && response.status() === 302) {
      const location = response.headers().location
      if (location) {
        const redirect = new URL(location, url)
        const params = new URLSearchParams(redirect.hash.slice(1) || redirect.search)
        const error = params.get('error')
        if (error && /^[a-z_]+$/.test(error)) requests.push(`Authorization response: ${error}`)
      }
    }
    if (url.pathname.endsWith('/protocol/openid-connect/token') && response.ok()) {
      void response.json().then(body => {
        const claims = JSON.parse(Buffer.from(body.access_token.split('.')[1], 'base64url').toString())
        requests.push(`Access token: audience=${[].concat(claims.aud).includes('cotaflow-api')}, scope=${claims.scope?.split(' ').includes('proposals')}, subject=${Boolean(claims.sub)}, role=${['Operator', 'Reviewer', 'Auditor'].includes(claims.role)}`)
      }).catch(() => {})
    }
  })
  const react = await context.newPage()
  react.setDefaultTimeout(20000)
  await react.goto(reactUrl + '/auth/callback#code=invalido&state=sem-transacao')
  await react.getByRole('alert').filter({ hasText: 'Não foi possível concluir o login.' }).waitFor()
  assert.equal(react.url(), reactUrl + '/')
  const loginName = 'Entrar com o provedor de identidade'
  for (const [name, role] of [['operator', 'Operator'], ['reviewer', 'Reviewer'], ['auditor', 'Auditor']]) {
    const authorization = react.waitForRequest(request => request.url().includes('/protocol/openid-connect/auth?'))
    await react.getByRole('button', { name: loginName }).click()
    const query = new URL((await authorization).url()).searchParams
    assert.equal(query.get('code_challenge_method'), 'S256')
    assert.equal(query.get('response_type'), 'code')
    assert(query.get('state') && query.get('nonce') && query.get('code_challenge'))
    const [list] = await Promise.all([proposals(react), authorize(react, name)]).catch(async error => {
      console.error({
        currentPath: new URL(react.url()).pathname,
        providerLoginVisible: await react.locator('#kc-login').isVisible(),
        callbackFailure: await react.getByText('Não foi possível concluir o login. Inicie uma nova tentativa.').isVisible(),
        requests,
      })
      throw error
    })
    await checkProposal(list)
    await react.getByText(role, { exact: true }).waitFor()
    assert.equal(await react.getByRole('button', { name: 'Nova proposta' }).count(), role === 'Operator' ? 1 : 0)
    assert.equal(react.url(), reactUrl + '/')
    await react.getByRole('button', { name: 'Sair', exact: true }).click()
    await context.clearCookies()
  }
  await react.getByRole('button', { name: loginName }).waitFor()
  console.log('REACT OIDC OK: callback inválido, PKCE, três papéis, consulta autorizada e logout.')

  const flutter = await context.newPage()
  flutter.setDefaultTimeout(25000)
  await flutter.goto(flutterUrl + '/')
  const semantics = flutter.locator('flt-semantics-placeholder')
  await semantics.waitFor({ state: 'attached' })
  await semantics.evaluate(element => element.click())
  const popup = flutter.waitForEvent('popup')
  await flutter.getByRole('button', { name: loginName }).click()
  const provider = await popup
  await provider.waitForURL(/\/protocol\/openid-connect\/auth\?/)
  const query = new URL(provider.url()).searchParams
  assert.equal(query.get('code_challenge_method'), 'S256')
  assert(query.get('state') && query.get('nonce') && query.get('code_challenge'))
  const [list] = await Promise.all([proposals(flutter), authorize(provider, 'auditor')])
  await checkProposal(list)
  await flutter.getByText('1 proposta', { exact: true }).waitFor()
  await flutter.getByRole('button', { name: 'Sair' }).click()
  await flutter.getByRole('button', { name: loginName }).waitFor()
  console.log('FLUTTER WEB OIDC OK: PKCE, retorno do provedor, consulta autorizada e logout.')
} finally {
  await browser?.close()
  for (const server of servers) server.close()
}
