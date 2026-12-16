import type { ProposalReader } from '../../application/ports/proposal-reader'
import type { Proposal } from '../../domain/proposal'

const demoProposals: readonly Proposal[] = [
  { id: 'CF-1008', groupCode: 'GRP-ALFA', applicantCode: 'CAND-008', status: 'Submitted', updatedOn: '2026-12-16' },
  { id: 'CF-1007', groupCode: 'GRP-BETA', applicantCode: 'CAND-007', status: 'Approved', updatedOn: '2026-12-16' },
  { id: 'CF-1006', groupCode: 'GRP-GAMA', applicantCode: 'CAND-006', status: 'Draft', updatedOn: '2026-12-15' },
  { id: 'CF-1005', groupCode: 'GRP-ALFA', applicantCode: 'CAND-005', status: 'Rejected', updatedOn: '2026-12-14' },
  { id: 'CF-1004', groupCode: 'GRP-DELTA', applicantCode: 'CAND-004', status: 'Submitted', updatedOn: '2026-12-14' },
  { id: 'CF-1003', groupCode: 'GRP-BETA', applicantCode: 'CAND-003', status: 'Approved', updatedOn: '2026-12-13' },
  { id: 'CF-1002', groupCode: 'GRP-DELTA', applicantCode: 'CAND-002', status: 'Draft', updatedOn: '2026-12-13' },
  { id: 'CF-1001', groupCode: 'GRP-GAMA', applicantCode: 'CAND-001', status: 'Approved', updatedOn: '2026-12-12' },
]

export const demoProposalReader: ProposalReader = {
  async list() {
    return demoProposals
  },
}
