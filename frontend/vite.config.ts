import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

export default defineConfig({
  plugins: [react()],
  server: {
    proxy: {
      '/api/': process.env.COTAFLOW_API_TARGET ?? 'http://127.0.0.1:15082',
    },
  },
  test: {
    pool: 'threads',
    include: ['tests/**/*.test.{ts,tsx}'],
  },
})
