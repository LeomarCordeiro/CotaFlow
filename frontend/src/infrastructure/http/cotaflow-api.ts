import type { ProposalPage } from '../../application/ports/proposal-reader'
import { RequestError } from '../../application/ports/session-gateway'
import type { SessionGateway } from '../../application/ports/session-gateway'
import { roles } from '../../application/session'
import type { Session } from '../../application/session'
import type { AuditEvent, Proposal } from '../../domain/proposal'

function readIdentity(token: string): Session {
  const encoded = token.split('.')[1]
  if (!encoded) throw new Error('Token inválido.')

  // The claims personalize the interface. The API validates signatures and permissions.
  const { sub, role, exp } = JSON.parse(atob(encoded.replace(/-/g, '+').replace(/_/g, '/')))
  if (
    typeof sub !== 'string' || !sub ||
    !roles.some((item) => item === role) ||
    !Number.isSafeInteger(exp) || exp * 1000 <= Date.now()
  ) throw new Error('Identidade da sessão inválida.')

  return { subject: sub, role, expiresAt: exp * 1000 }
}

export function createCotaFlowApi(fetchRequest: typeof fetch = fetch): SessionGateway {
  async function request<T>(path: string, options: RequestInit): Promise<T> {
    const response = await fetchRequest(`/api/v1/${path}`, {
      ...options,
      cache: 'no-store',
      credentials: 'omit',
      redirect: 'error',
    })
    if (!response.ok) throw new RequestError(response.status)
    return response.json() as Promise<T>
  }

  return {
    async login(credentials) {
      const { accessToken } = await request<{ accessToken: string }>('auth/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(credentials),
      })
      const identity = readIdentity(accessToken)
      const auth = { Authorization: `Bearer ${accessToken}` }
      return {
        identity,
        proposals: {
          list({ page, size, status }, signal) {
            const params = new URLSearchParams({ page: String(page), size: String(size) })
            if (status) params.set('status', status)
            return request<ProposalPage>(`proposals?${params}`, {
              headers: auth,
              signal,
            })
          },
          get(id, signal) {
            return request<Proposal>(`proposals/${encodeURIComponent(id)}`, { headers: auth, signal })
          },
          audit(id, signal) {
            return request<readonly AuditEvent[]>(`proposals/${encodeURIComponent(id)}/audit`, { headers: auth, signal })
          },
          execute(command, key) {
            const path = command.kind === 'create'
              ? 'proposals'
              : `proposals/${encodeURIComponent(command.id)}/${command.kind}`
            const body = command.kind === 'create'
              ? { groupCode: command.groupCode, applicantCode: command.applicantCode }
              : command.kind === 'reject' ? { reason: command.reason } : undefined

            return request<Proposal>(path, {
              method: 'POST',
              headers: { ...auth, 'Idempotency-Key': key, ...(body && { 'Content-Type': 'application/json' }) },
              body: body && JSON.stringify(body),
              signal: AbortSignal.timeout(15_000),
            })
          },
        },
      }
    },
  }
}
