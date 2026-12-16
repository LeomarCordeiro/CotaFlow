import { spawn, spawnSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { existsSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { resolve } from 'node:path'
import { setTimeout } from 'node:timers/promises'
import { preview } from 'vite'

const root = fileURLToPath(new URL('../../', import.meta.url))
const frontend = resolve(root, 'frontend')
const artifacts = resolve(frontend, '.e2e-artifacts')
const localSdk = resolve(root, '.tools/dotnet/dotnet.exe')
const dotnet = existsSync(localSdk) ? localSdk : 'dotnet'
const catalogUrl = 'http://127.0.0.1:16081'
const apiUrl = 'http://127.0.0.1:16082'
const children = []
let server

function runDotnet(args, options) {
  const result = spawnSync(dotnet, args, { cwd: root, windowsHide: true, ...options })
  if (result.status !== 0) throw new Error(`Falha em dotnet ${args[0]}`)
  return result.stdout
}

function output(project) {
  return resolve(artifacts, 'bin', project, 'release', project + '.dll')
}

function start(project, url, env = {}) {
  const child = spawn(dotnet, [output(project), '--urls', url], {
    cwd: root, windowsHide: true, stdio: 'inherit',
    env: { ...process.env, ...env },
  })
  child.on('error', (error) => { console.error(error.message); void stop(1) })
  children.push(child)
  return child
}

async function waitForHealth(child, url) {
  for (let attempt = 0; attempt < 60; attempt++) {
    if (child.exitCode !== null) throw new Error(`Serviço encerrou antes de responder em ${url}`)
    if (await fetch(url, { signal: AbortSignal.timeout(500) }).then((response) => response.ok, () => false)) return
    await setTimeout(200)
  }
  throw new Error(`Serviço indisponível em ${url}`)
}

async function stop(exitCode = 0) {
  for (const child of children) child.kill()
  await server?.close()
  process.exitCode = exitCode
}

process.once('SIGTERM', () => void stop())
process.once('SIGINT', () => void stop())

try {
  runDotnet(['build', 'CotaFlow.slnx', '-c', 'Release', '--artifacts-path', artifacts, '--nologo'], { stdio: 'inherit' })
  const securityTool = output('CotaFlow.SecurityTools')
  const auth = { Auth__SigningKeyBase64: randomBytes(32).toString('base64') }
  for (const role of ['Operator', 'Reviewer', 'Auditor']) {
    const password = process.env[`COTAFLOW_E2E_${role.toUpperCase()}_PASSWORD`]
    if (!password) throw new Error('Inicie o ambiente de teste pelo Playwright.')
    auth[`Auth__${role}PasswordHash`] = runDotnet([securityTool, 'hash-password-stdin'], {
      input: password + '\n', encoding: 'utf8',
    }).trim()
  }

  const catalog = start('CotaFlow.GroupCatalog.Mock', catalogUrl)
  const api = start('CotaFlow.Api', apiUrl, {
    ...auth, Storage__Provider: 'memory', Catalog__BaseUrl: catalogUrl + '/',
  })
  await Promise.all([waitForHealth(catalog, catalogUrl + '/health'), waitForHealth(api, apiUrl + '/health/ready')])
  process.env.COTAFLOW_API_TARGET = apiUrl
  server = await preview({ root: frontend, preview: { host: '127.0.0.1', port: 16083, strictPort: true } })
} catch (error) {
  console.error(error.message)
  await stop(1)
}
