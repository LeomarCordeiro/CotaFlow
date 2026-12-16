// @vitest-environment jsdom
import '@testing-library/jest-dom/vitest'
import { cleanup, render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { App } from '../src/presentation/app'
import { createCotaFlowApi } from '../src/infrastructure/http/cotaflow-api'
import type { Role } from '../src/application/session'

afterEach(cleanup)

function loginResponse(role: Role) {
  const claims = btoa(JSON.stringify({ sub: role.toLowerCase(), role, exp: Math.floor(Date.now() / 1000) + 900 }))
    .replace(/=/g, '').replace(/\+/g, '-').replace(/\//g, '_')
  return Response.json({ accessToken: `header.${claims}.signature`, tokenType: 'Bearer', expiresIn: 900 })
}

function pageResponse(page = 1, size = 10, total = 12) {
  return Response.json({
    page, size, total,
    items: [{
      id: `CF-${page}`, groupCode: 'GRP-ALFA', applicantCode: 'CAND-1',
      status: 'Draft', updatedAt: '2026-12-16T00:00:00Z',
    }],
  })
}

async function signIn(fetchRequest: typeof fetch, username = 'operator') {
  const user = userEvent.setup()
  render(<App gateway={createCotaFlowApi(fetchRequest)} />)
  await user.type(screen.getByLabelText('Usuário'), username)
  await user.type(screen.getByLabelText('Senha'), 'test-fixture')
  await user.click(screen.getByRole('button', { name: 'Entrar' }))
  return user
}

describe('sessão e integração REST', () => {
  it('faz login, carrega a lista autenticada e envia parâmetros de paginação e filtro', async () => {
    const mockFetch = vi.fn<typeof fetch>()
      .mockImplementationOnce(async () => loginResponse('Operator'))
      .mockImplementationOnce(async () => pageResponse())
      .mockImplementationOnce(async () => pageResponse(2))
      .mockImplementationOnce(async () => pageResponse(1, 10, 1))
      .mockImplementationOnce(async () => pageResponse(1, 5, 1))
    const user = await signIn(mockFetch)
    expect(await screen.findByRole('rowheader', { name: 'CF-1' })).toBeVisible()
    expect(mockFetch).toHaveBeenNthCalledWith(1, '/api/v1/auth/login', expect.objectContaining({
      method: 'POST',
      body: JSON.stringify({ username: 'operator', password: 'test-fixture' }),
    }))
    expect(mockFetch).toHaveBeenNthCalledWith(2, '/api/v1/proposals?page=1&size=10', expect.objectContaining({
      headers: { Authorization: expect.stringMatching(/^Bearer /) },
    }))
    expect(localStorage.length).toBe(0)
    expect(sessionStorage.length).toBe(0)

    await user.click(screen.getByRole('button', { name: 'Próxima' }))
    expect(await screen.findByRole('rowheader', { name: 'CF-2' })).toBeVisible()
    expect(screen.getByRole('button', { name: 'Próxima' })).toBeDisabled()
    await user.selectOptions(screen.getByLabelText('Situação'), 'Draft')
    expect(await screen.findByRole('rowheader', { name: 'CF-1' })).toBeVisible()
    expect(mockFetch.mock.calls[3]?.[0]).toBe('/api/v1/proposals?page=1&size=10&status=Draft')
    await user.selectOptions(screen.getByLabelText('Por página'), '5')
    expect(await screen.findByRole('rowheader', { name: 'CF-1' })).toBeVisible()
    expect(mockFetch.mock.calls[4]?.[0]).toBe('/api/v1/proposals?page=1&size=5&status=Draft')
    await user.click(screen.getByRole('button', { name: 'Sair' }))
    expect(screen.getByRole('heading', { name: 'Entrar no CotaFlow' })).toBeVisible()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
  })

  it.each([
    ['Operator', 'Criar e enviar propostas para análise'],
    ['Reviewer', 'Aprovar e rejeitar propostas'],
    ['Auditor', 'Consultar a trilha de auditoria'],
  ] as const)('apresenta apenas as permissões de %s', async (role, permission) => {
    const mockFetch = vi.fn<typeof fetch>()
      .mockImplementationOnce(async () => loginResponse(role))
      .mockImplementationOnce(async () => pageResponse())
    await signIn(mockFetch, role.toLowerCase())
    const permissions = await screen.findByRole('region', { name: 'Permissões na API' })
    expect(permissions).toHaveTextContent(permission)
    expect(permissions.querySelectorAll('li')).toHaveLength(2)
  })

  it('mantém o formulário disponível após credenciais recusadas', async () => {
    await signIn(vi.fn<typeof fetch>().mockImplementation(async () => new Response(null, { status: 401 })))
    expect(await screen.findByRole('alert')).toHaveTextContent('Usuário ou senha inválidos.')
    expect(screen.getByLabelText('Senha')).toHaveValue('')
  })

  it.each([401, 403])('trata HTTP %s em uma consulta autenticada', async (status) => {
    const mockFetch = vi.fn<typeof fetch>()
      .mockImplementationOnce(async () => loginResponse('Operator'))
      .mockImplementationOnce(async () => new Response(null, { status }))
    await signIn(mockFetch)
    const alert = await screen.findByRole('alert')
    if (status === 401) {
      expect(alert).toHaveTextContent('Sua sessão expirou')
      expect(screen.getByRole('heading', { name: 'Entrar no CotaFlow' })).toBeVisible()
    } else {
      expect(alert).toHaveTextContent('não tem permissão')
      expect(screen.getByRole('button', { name: 'Sair' })).toBeVisible()
    }
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
  })
})
