import type { AuditEvent, Proposal, ProposalStatus } from '../../domain/proposal'

export interface ProposalQuery {
  page: number
  size: number
  status?: ProposalStatus
}

export interface ProposalPage {
  readonly items: readonly Proposal[]
  readonly page: number
  readonly size: number
  readonly total: number
}

export type ProposalCommand =
  | { kind: 'create'; groupCode: string; applicantCode: string }
  | { kind: 'submit' | 'approve'; id: string }
  | { kind: 'reject'; id: string; reason: string }

export interface ProposalRepository {
  list(query: ProposalQuery, signal: AbortSignal): Promise<ProposalPage>
  get(id: string, signal: AbortSignal): Promise<Proposal>
  audit(id: string, signal: AbortSignal): Promise<readonly AuditEvent[]>
  execute(command: ProposalCommand, key: string): Promise<Proposal>
}
