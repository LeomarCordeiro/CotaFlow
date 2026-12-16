export const proposalStatuses = ['Draft', 'Submitted', 'Approved', 'Rejected'] as const

export type ProposalStatus = (typeof proposalStatuses)[number]

export interface Proposal {
  readonly id: string
  readonly groupCode: string
  readonly applicantCode: string
  readonly status: ProposalStatus
  readonly updatedAt: string
}
