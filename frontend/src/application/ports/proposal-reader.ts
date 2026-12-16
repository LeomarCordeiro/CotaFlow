import type { Proposal } from '../../domain/proposal'

export interface ProposalReader {
  list(): Promise<readonly Proposal[]>
}
