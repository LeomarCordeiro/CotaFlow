import type { ProposalStatus } from '../domain/proposal'

export const statusLabels: Record<ProposalStatus, string> = {
  Draft: 'Rascunho',
  Submitted: 'Em análise',
  Approved: 'Aprovada',
  Rejected: 'Rejeitada',
}

export const dateFormat = new Intl.DateTimeFormat('pt-BR', { dateStyle: 'medium', timeZone: 'UTC' })
export const eventDateFormat = new Intl.DateTimeFormat('pt-BR', { dateStyle: 'short', timeStyle: 'short' })
