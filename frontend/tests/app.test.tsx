// @vitest-environment jsdom
import '@testing-library/jest-dom/vitest'
import { cleanup, render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { App } from '../src/presentation/app'
import { createCotaFlowApi } from '../src/infrastructure/http/cotaflow-api'
import type { Role } from '../src/application/session'
import type { Proposal, ProposalStatus } from '../src/domain/proposal'

afterEach(cleanup)

function loginResponse(role: Role) {
  const claims = btoa(JSON.stringify({ sub: role.toLowerCase(), role, exp: Math.floor(Date.now() / 1000) + 900 }))
    .replace(/=/g, '').replace(/\+/g, '-').replace(/\//g, '_')
  return Response.json({ accessToken: `header.${claims}.signature`, tokenType: 'Bearer', expiresIn: 900 })
}

function proposalResponse(id = 'CF-1', status: ProposalStatus = 'Draft'): Proposal {
  return {
    id, groupCode: 'GRP-ALFA', applicantCode: 'CAND-1', status,
    version: status === 'Draft' ? 1 : status === 'Submitted' ? 2 : 3,
    rejectionReason: status === 'Rejected' ? 'Dados incompletos' : null,
    createdAt: '2026-12-16T00:00:00Z', updatedAt: '2026-12-16T00:00:00Z',
  }
}

function pageResponse(page = 1, size = 10, total = 12) {
  return Response.json({
    page, size, total,
    items: [proposalResponse(`CF-${page}`)],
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

describe('gestão de propostas e auditoria', () => {
  it('reenvia o cadastro com os mesmos dados e a mesma chave após falha de rede', async () => {
    const post = vi.fn<() => Promise<Response>>()
      .mockRejectedValueOnce(new TypeError('Rede indisponível'))
      .mockImplementationOnce(async () => Response.json(proposalResponse(), { status: 201 }))
    const fetchRequest = vi.fn<typeof fetch>().mockImplementation(async (url, options) => {
      if (String(url).endsWith('/login')) return loginResponse('Operator')
      if (String(url).includes('?')) return pageResponse()
      if (options?.method === 'POST') return post()
      return Response.json(proposalResponse())
    })
    const user = await signIn(fetchRequest)
    await user.click(await screen.findByRole('button', { name: 'Nova proposta' }))
    await user.type(screen.getByLabelText('Código do grupo'), 'GRP-ALFA')
    await user.type(screen.getByLabelText('Código do candidato'), 'CAND-1')
    await user.click(screen.getByRole('button', { name: 'Criar proposta' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('mesma chave')
    expect(screen.getByLabelText('Código do grupo')).toBeDisabled()
    await user.click(screen.getByRole('button', { name: 'Tentar novamente' }))
    expect(await screen.findByRole('heading', { name: 'Dados da proposta' })).toBeVisible()

    const writes = fetchRequest.mock.calls.filter(([url]) => url === '/api/v1/proposals')
    expect(writes).toHaveLength(2)
    expect(writes[0]?.[1]).toEqual(expect.objectContaining({
      method: 'POST',
      body: JSON.stringify({ groupCode: 'GRP-ALFA', applicantCode: 'CAND-1' }),
      headers: expect.objectContaining({ 'Idempotency-Key': expect.stringMatching(/^[a-f0-9-]{36}$/) }),
    }))
    expect(writes[1]?.[1]?.headers).toEqual(writes[0]?.[1]?.headers)
    expect(writes[1]?.[1]?.body).toEqual(writes[0]?.[1]?.body)
    expect(screen.queryByRole('heading', { name: 'Trilha de auditoria' })).not.toBeInTheDocument()
  })

  it.each([
    ['Operator', 'Draft', 'submit', 'Enviar para análise', 'Submitted'],
    ['Reviewer', 'Submitted', 'approve', 'Aprovar proposta', 'Approved'],
    ['Reviewer', 'Submitted', 'reject', 'Rejeitar proposta', 'Rejected'],
  ] as const)('permite que %s execute %s/%s com confirmação', async (role, initial, command, label, next) => {
    let status: ProposalStatus = initial
    const fetchRequest = vi.fn<typeof fetch>().mockImplementation(async (url) => {
      if (String(url).endsWith('/login')) return loginResponse(role)
      if (String(url).includes('?')) return pageResponse()
      if (String(url).endsWith('/' + command)) status = next
      return Response.json(proposalResponse('CF-1', status))
    })
    const user = await signIn(fetchRequest, role.toLowerCase())
    await user.click(await screen.findByRole('button', { name: 'CF-1' }))
    await user.click(await screen.findByRole('button', { name: label }))
    if (command === 'reject') await user.type(screen.getByLabelText('Motivo da rejeição'), 'Dados incompletos')
    await user.click(screen.getByRole('button', { name: label }))
    expect(await screen.findByText('Operação confirmada pela API.')).toBeVisible()
    expect(fetchRequest).toHaveBeenCalledWith('/api/v1/proposals/CF-1/' + command, expect.objectContaining({
      method: 'POST',
      body: command === 'reject' ? JSON.stringify({ reason: 'Dados incompletos' }) : undefined,
      headers: expect.objectContaining({ Authorization: expect.stringMatching(/^Bearer /), 'Idempotency-Key': expect.any(String) }),
    }))
    expect(screen.queryByRole('button', { name: label })).not.toBeInTheDocument()
  })

  it('carrega o histórico para Auditor e oculta os comandos', async () => {
    const fetchRequest = vi.fn<typeof fetch>().mockImplementation(async (url) => {
      if (String(url).endsWith('/login')) return loginResponse('Auditor')
      if (String(url).includes('?')) return pageResponse()
      if (String(url).endsWith('/audit')) return Response.json([{
        id: 'EV-1', action: 'Submitted', actorSubject: 'operator', actorRole: 'Operator',
        fromStatus: 'Draft', toStatus: 'Submitted', proposalVersion: 2, occurredAt: '2026-12-16T00:00:00Z',
      }])
      return Response.json(proposalResponse('CF-1', 'Submitted'))
    })
    const user = await signIn(fetchRequest, 'auditor')
    expect(screen.queryByRole('button', { name: 'Nova proposta' })).not.toBeInTheDocument()
    await user.click(await screen.findByRole('button', { name: 'CF-1' }))
    expect(await screen.findByText('operator · Operator · Versão 2')).toBeVisible()
    expect(screen.getByText('Rascunho → Em análise')).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Aprovar proposta' })).not.toBeInTheDocument()
  })
})
