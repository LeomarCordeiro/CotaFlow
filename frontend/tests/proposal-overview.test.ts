import { describe, expect, it } from 'vitest'
import { filterProposals, loadProposalOverview } from '../src/application/proposal-overview'
import type { Proposal } from '../src/domain/proposal'

const proposals: readonly Proposal[] = Object.freeze([
  { id: 'CF-1', groupCode: 'GRP-ALFA', applicantCode: 'CAND-01', status: 'Draft', updatedOn: '2026-12-14' },
  { id: 'CF-2', groupCode: 'GRP-ALFA', applicantCode: 'CAND-02', status: 'Submitted', updatedOn: '2026-12-16' },
  { id: 'CF-3', groupCode: 'GRP-BETA', applicantCode: 'CAND-03', status: 'Submitted', updatedOn: '2026-12-16' },
])

describe('visão geral de propostas', () => {
  it('ordena por data e referência sem reordenar a lista do adaptador', async () => {
    const overview = await loadProposalOverview({ list: async () => proposals })

    expect(overview.proposals.map(({ id }) => id)).toEqual(['CF-3', 'CF-2', 'CF-1'])
    expect(overview.counts).toEqual({ Draft: 1, Submitted: 2, Approved: 0, Rejected: 0 })
    expect(proposals.map(({ id }) => id)).toEqual(['CF-1', 'CF-2', 'CF-3'])
  })

  it('combina busca e situação', () => {
    expect(filterProposals(proposals, '  grp-alfa  ', 'Submitted')).toEqual([proposals[1]])
  })

  it('permite buscar por referência e código de candidato', () => {
    expect(filterProposals(proposals, 'cf-1', 'all')).toEqual([proposals[0]])
    expect(filterProposals(proposals, 'cand-03', 'all')).toEqual([proposals[2]])
    expect(filterProposals(proposals, 'inexistente', 'all')).toEqual([])
  })
})
