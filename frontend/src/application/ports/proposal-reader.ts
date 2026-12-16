import type { Proposal, ProposalStatus } from '../../domain/proposal'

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

export interface ProposalReader {
  list(query: ProposalQuery, signal: AbortSignal): Promise<ProposalPage>
}
