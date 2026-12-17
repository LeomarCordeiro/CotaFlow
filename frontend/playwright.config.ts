import { randomBytes } from 'node:crypto'
import { defineConfig, devices } from '@playwright/test'

const composeUrl = process.env.COTAFLOW_E2E_URL
if (composeUrl) {
  const url = new URL(composeUrl)
  if (url.protocol !== 'http:' || url.hostname !== '127.0.0.1' || url.pathname !== '/' || url.username || url.password || url.search || url.hash) {
    throw new Error('COTAFLOW_E2E_URL deve ser a origem HTTP da pilha local em 127.0.0.1.')
  }
}
for (const role of ['OPERATOR', 'REVIEWER', 'AUDITOR']) {
  const key = `COTAFLOW_E2E_${role}_PASSWORD`
  if (composeUrl && !process.env[key]) throw new Error(`Configure ${key} para a pilha de teste local.`)
  process.env[key] ??= randomBytes(18).toString('base64url')
}

export default defineConfig({
  testDir: './e2e',
  workers: 1,
  retries: 0,
  reporter: 'list',
  use: {
    ...devices['Desktop Chrome'],
    baseURL: composeUrl ?? 'http://127.0.0.1:16083',
    channel: process.env.COTAFLOW_E2E_BROWSER || undefined,
  },
  webServer: composeUrl ? undefined : {
    command: 'node e2e/start-stack.mjs',
    url: 'http://127.0.0.1:16083/',
    reuseExistingServer: false,
    timeout: 120_000,
    stdout: 'pipe',
    gracefulShutdown: { signal: 'SIGTERM', timeout: 5_000 },
  },
})
