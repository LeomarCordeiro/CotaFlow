import type { Proposal, ProposalStatus } from '../domain/proposal'
import type { ProposalReader } from './ports/proposal-reader'

export interface ProposalOverview {
  readonly proposals: readonly Proposal[]
  readonly counts: Readonly<Record<ProposalStatus, number>>
}

export async function loadProposalOverview(reader: ProposalReader): Promise<ProposalOverview> {
  const proposals = [...await reader.list()].sort((left, right) =>
    right.updatedOn.localeCompare(left.updatedOn) || right.id.localeCompare(left.id),
  )
  const counts: Record<ProposalStatus, number> = { Draft: 0, Submitted: 0, Approved: 0, Rejected: 0 }

  for (const proposal of proposals) {
    counts[proposal.status]++
  }

  return { proposals, counts }
}

export function filterProposals(
  proposals: readonly Proposal[],
  query: string,
  status: ProposalStatus | 'all',
): readonly Proposal[] {
  const search = query.trim().toLowerCase()
  return proposals.filter((proposal) =>
    (status === 'all' || proposal.status === status)
    && [proposal.id, proposal.groupCode, proposal.applicantCode]
      .some((field) => field.toLowerCase().includes(search)),
  )
}
