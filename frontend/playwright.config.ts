import { randomBytes } from 'node:crypto'
import { defineConfig, devices } from '@playwright/test'

for (const role of ['OPERATOR', 'REVIEWER', 'AUDITOR']) {
  process.env[`COTAFLOW_E2E_${role}_PASSWORD`] ??= randomBytes(18).toString('base64url')
}

export default defineConfig({
  testDir: './e2e',
  workers: 1,
  retries: 0,
  reporter: 'list',
  use: {
    ...devices['Desktop Chrome'],
    baseURL: 'http://127.0.0.1:16083',
    channel: process.env.COTAFLOW_E2E_BROWSER || undefined,
  },
  webServer: {
    command: 'node e2e/start-stack.mjs',
    url: 'http://127.0.0.1:16083/',
    reuseExistingServer: false,
    timeout: 120_000,
    stdout: 'pipe',
    gracefulShutdown: { signal: 'SIGTERM', timeout: 5_000 },
  },
})
