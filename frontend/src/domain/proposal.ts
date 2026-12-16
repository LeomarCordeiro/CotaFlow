export const proposalStatuses = ['Draft', 'Submitted', 'Approved', 'Rejected'] as const

export type ProposalStatus = (typeof proposalStatuses)[number]

export interface Proposal {
  readonly id: string
  readonly groupCode: string
  readonly applicantCode: string
  readonly status: ProposalStatus
  readonly updatedAt: string
  readonly createdAt: string
  readonly rejectionReason: string | null
  readonly version: number
}

export interface AuditEvent {
  readonly id: string
  readonly actorSubject: string
  readonly actorRole: string
  readonly action: 'Created' | 'Submitted' | 'Approved' | 'Rejected'
  readonly fromStatus: ProposalStatus | null
  readonly toStatus: ProposalStatus
  readonly proposalVersion: number
  readonly occurredAt: string
}
