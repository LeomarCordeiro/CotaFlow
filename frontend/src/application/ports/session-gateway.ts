import type { Credentials, Session } from '../session'
import type { ProposalRepository } from './proposal-reader'

export interface ActiveSession {
  readonly identity: Session
  readonly proposals: ProposalRepository
}

export interface SessionGateway {
  login(credentials: Credentials): Promise<ActiveSession>
}

export class RequestError extends Error {
  constructor(readonly status: number) {
    super(`API request failed (HTTP ${status})`)
    this.name = 'RequestError'
  }
}
