import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { verifyMonitoring } from './monitoring'

type User = 'operator' | 'reviewer' | 'auditor'
let approvalId: string
let rejectionId: string

async function signIn(page: Page, user: User) {
  const password = process.env[`COTAFLOW_E2E_${user.toUpperCase()}_PASSWORD`]
  if (!password) throw new Error('Conta temporária indisponível.')
  await page.goto('/')
  await page.getByLabel('Usuário').fill(user)
  await page.getByLabel('Senha').fill(password)
  await page.getByRole('button', { name: 'Entrar', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'Propostas', exact: true })).toBeVisible()
}

async function createAndSubmit(page: Page, applicant: string) {
  await page.getByRole('button', { name: 'Nova proposta' }).click()
  await page.getByLabel('Código do grupo').fill('GRP-DEMO')
  await page.getByLabel('Código do candidato').fill(applicant)
  const created = page.waitForResponse((response) =>
    new URL(response.url()).pathname === '/api/v1/proposals' && response.request().method() === 'POST')
  await page.getByRole('button', { name: 'Criar proposta' }).click()
  const response = await created
  expect(response.status()).toBe(201)
  const { id } = await response.json() as { id: string }
  const send = page.getByRole('button', { name: 'Enviar para análise', exact: true })
  await send.click()
  await send.click()
  await expect(page.getByText('Operação confirmada pela API.')).toBeVisible()
  await expect(page.getByRole('region', { name: 'Dados da proposta' }).getByText('Em análise')).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Trilha de auditoria' })).toHaveCount(0)
  await page.getByRole('button', { name: 'Voltar à lista' }).click()
  return id
}

test.describe('fluxo completo de propostas', () => {
  test.describe.configure({ mode: 'serial' })

  test('Operator cria duas propostas e envia ambas para análise', async ({ page }) => {
    await signIn(page, 'operator')
    approvalId = await createAndSubmit(page, 'CAND-E2E-APROVAR')
    rejectionId = await createAndSubmit(page, 'CAND-E2E-REJEITAR')
  })

  test('Reviewer aprova uma proposta e rejeita a outra com motivo', async ({ page }) => {
    await signIn(page, 'reviewer')
    await expect(page.getByRole('button', { name: 'Nova proposta' })).toHaveCount(0)

    await page.getByRole('button', { name: approvalId, exact: true }).click()
    const approve = page.getByRole('button', { name: 'Aprovar proposta', exact: true })
    await approve.click()
    await approve.click()
    await expect(page.getByRole('region', { name: 'Dados da proposta' }).getByText('Aprovada')).toBeVisible()
    await page.getByRole('button', { name: 'Voltar à lista' }).click()

    await page.getByRole('button', { name: rejectionId, exact: true }).click()
    const reject = page.getByRole('button', { name: 'Rejeitar proposta', exact: true })
    await reject.click()
    await page.getByLabel('Motivo da rejeição').fill('Documentação fictícia incompleta')
    await reject.click()
    await expect(page.getByText('Documentação fictícia incompleta', { exact: true })).toBeVisible()
    await expect(page.getByRole('region', { name: 'Dados da proposta' }).getByText('Rejeitada')).toBeVisible()
  })

  test('Auditor consulta os históricos e recebe 403 em uma tentativa de aprovação', async ({ page }) => {
    await signIn(page, 'auditor')
    await expect(page.getByRole('button', { name: 'Nova proposta' })).toHaveCount(0)

    for (const [id, transition] of [
      [approvalId, 'Em análise → Aprovada'],
      [rejectionId, 'Em análise → Rejeitada'],
    ]) {
      const auditResponse = page.waitForResponse((response) =>
        new URL(response.url()).pathname === `/api/v1/proposals/${id}/audit`)
      await page.getByRole('button', { name: id, exact: true }).click()
      const response = await auditResponse
      expect(response.status()).toBe(200)
      const history = page.getByRole('region', { name: 'Trilha de auditoria' })
      await expect(history.getByRole('listitem')).toHaveCount(3)
      await expect(history.getByText('operator · Operator · Versão 1')).toBeVisible()
      await expect(history.getByText('reviewer · Reviewer · Versão 3')).toBeVisible()
      await expect(history.getByText(transition)).toBeVisible()
      await expect(page.getByRole('button', { name: 'Aprovar proposta' })).toHaveCount(0)

      const authorization = await response.request().headerValue('authorization')
      expect(Boolean(authorization)).toBe(true)
      const restricted = await page.request.post(`/api/v1/proposals/${id}/approve`, {
        headers: { Authorization: authorization!, 'Idempotency-Key': crypto.randomUUID() },
      })
      expect(restricted.status()).toBe(403)
      await page.getByRole('button', { name: 'Voltar à lista' }).click()
    }
  })

  test('Operator vê uma falha correlacionável quando o catálogo excede o tempo limite', async ({ page }) => {
    const verifyTelemetry = process.env.COTAFLOW_MONITORING_VERIFY === '1'
    if (verifyTelemetry) test.setTimeout(50_000)
    await signIn(page, 'operator')
    await page.getByRole('button', { name: 'Nova proposta' }).click()
    await page.getByLabel('Código do grupo').fill('GRP-SLOW')
    await page.getByLabel('Código do candidato').fill('CAND-E2E-TIMEOUT')
    const failure = page.waitForResponse((response) =>
      new URL(response.url()).pathname === '/api/v1/proposals' && response.request().method() === 'POST')
    await page.getByRole('button', { name: 'Criar proposta' }).click()
    const response = await failure
    expect(response.status()).toBe(504)
    const traceId = (await response.allHeaders())['x-trace-id']
    expect(traceId).toMatch(/^[0-9a-f]{32}$/)
    await expect(page.getByRole('alert')).toContainText('resultado da operação não foi confirmado')
    console.log(`Trace ID do HTTP 504: ${traceId}`)
    if (verifyTelemetry) await verifyMonitoring(traceId)
  })
})
