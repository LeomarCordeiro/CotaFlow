import { useEffect, useState } from 'react'
import type { ProposalRepository } from '../application/ports/proposal-reader'
import { RequestError } from '../application/ports/session-gateway'
import type { Role } from '../application/session'
import type { AuditEvent, Proposal } from '../domain/proposal'
import { actionLabels, ProposalCommandForm } from './proposal-command'
import type { ProposalAction } from './proposal-command'
import { eventDateFormat, statusLabels } from './proposal-format'

function availableActions(role: Role, proposal: Proposal): readonly ProposalAction[] {
  if (role === 'Operator' && proposal.status === 'Draft') return ['submit']
  if (role === 'Reviewer' && proposal.status === 'Submitted') return ['approve', 'reject']
  return []
}

type LoadResult<T> = { value: T } | { error: string }

export function ProposalDetails({ id, role, repository, onUnauthorized, onChange }: {
  id: string
  role: Role
  repository: ProposalRepository
  onUnauthorized: () => void
  onChange: () => void
}) {
  const [result, setResult] = useState<LoadResult<Proposal> | null>(null)
  const [revision, setRevision] = useState(0)
  const [action, setAction] = useState<ProposalAction | null>(null)
  const [notice, setNotice] = useState('')

  useEffect(() => {
    const controller = new AbortController()
    repository.get(id, controller.signal).then(
      (value) => { if (!controller.signal.aborted) setResult({ value }) },
      (error: unknown) => {
        if (controller.signal.aborted) return
        if (error instanceof RequestError && error.status === 401) return onUnauthorized()
        const message = error instanceof RequestError && error.status === 404
          ? 'Proposta não encontrada.'
          : error instanceof RequestError && error.status === 403
            ? 'Sua conta não tem permissão para consultar esta proposta.'
            : 'Não foi possível consultar a proposta.'
        setResult({ error: message })
      },
    )
    return () => controller.abort()
  }, [id, repository, revision, onUnauthorized])

  function reload() {
    setResult(null)
    setRevision((previous) => previous + 1)
  }

  if (!result) return <p className="list-feedback" role="status">Carregando proposta…</p>
  if ('error' in result) return (
    <div className="list-feedback">
      <p className="error-message" role="alert">{result.error}</p>
      <button type="button" onClick={reload}>Tentar novamente</button>
    </div>
  )

  const { value: proposal } = result
  const actions = availableActions(role, proposal)
  return (
    <div className="detail-stack">
      <section className="proposal-panel detail-panel" aria-labelledby="detail-heading">
        <h2 id="detail-heading">Dados da proposta</h2>
        {notice && <p className="success-message" role="status">{notice}</p>}
        <dl className="proposal-fields">
          <div><dt>Referência</dt><dd>{proposal.id}</dd></div>
          <div><dt>Situação</dt><dd><span className={`status-pill ${proposal.status.toLowerCase()}`}>{statusLabels[proposal.status]}</span></dd></div>
          <div><dt>Grupo</dt><dd>{proposal.groupCode}</dd></div>
          <div><dt>Candidato</dt><dd>{proposal.applicantCode}</dd></div>
          <div><dt>Criada em</dt><dd>{eventDateFormat.format(new Date(proposal.createdAt))}</dd></div>
          <div><dt>Atualizada em</dt><dd>{eventDateFormat.format(new Date(proposal.updatedAt))}</dd></div>
          <div><dt>Versão</dt><dd>{proposal.version}</dd></div>
          {proposal.rejectionReason && <div className="wide-field"><dt>Motivo da rejeição</dt><dd>{proposal.rejectionReason}</dd></div>}
        </dl>
        {action ? (
          <div className="detail-actions">
            <h3>Confirmar ação</h3>
            <ProposalCommandForm action={action} proposalId={id} repository={repository}
              onUnauthorized={onUnauthorized} onCancel={() => setAction(null)}
              onSuccess={() => {
                setAction(null)
                setNotice('Operação confirmada pela API.')
                onChange()
                reload()
              }} />
          </div>
        ) : (
          <div className="action-buttons">
            {actions.map((item) => (
              <button type="button" key={item} className={item === 'reject' ? 'danger-button' : 'primary-button'}
                onClick={() => { setAction(item); setNotice('') }}>{actionLabels[item]}</button>
            ))}
            <button type="button" onClick={() => { setNotice(''); reload() }}>Atualizar proposta</button>
          </div>
        )}
      </section>
      {role === 'Auditor' && <AuditHistory id={id} repository={repository} onUnauthorized={onUnauthorized} />}
    </div>
  )
}

const auditLabels: Record<AuditEvent['action'], string> = {
  Created: 'Criação',
  Submitted: 'Envio para análise',
  Approved: 'Aprovação',
  Rejected: 'Rejeição',
}

function AuditHistory({ id, repository, onUnauthorized }: {
  id: string
  repository: ProposalRepository
  onUnauthorized: () => void
}) {
  const [result, setResult] = useState<LoadResult<readonly AuditEvent[]> | null>(null)
  const [attempt, setAttempt] = useState(0)
  useEffect(() => {
    const controller = new AbortController()
    repository.audit(id, controller.signal).then(
      (value) => { if (!controller.signal.aborted) setResult({ value }) },
      (error: unknown) => {
        if (controller.signal.aborted) return
        if (error instanceof RequestError && error.status === 401) return onUnauthorized()
        setResult({ error: error instanceof RequestError && error.status === 403
          ? 'Sua conta não tem permissão para consultar a auditoria.'
          : 'Não foi possível carregar o histórico.' })
      },
    )
    return () => controller.abort()
  }, [id, repository, attempt, onUnauthorized])

  return (
    <section className="proposal-panel detail-panel" aria-labelledby="audit-heading">
      <h2 id="audit-heading">Trilha de auditoria</h2>
      {!result && <p role="status">Carregando histórico…</p>}
      {result && 'error' in result && (
        <div>
          <p className="error-message" role="alert">{result.error}</p>
          <button type="button" onClick={() => { setResult(null); setAttempt((value) => value + 1) }}>
            Recarregar histórico
          </button>
        </div>
      )}
      {result && 'value' in result && (result.value.length === 0 ? <p>Nenhum evento registrado nesta proposta.</p> : (
        <ol className="audit-list">
          {result.value.map((event) => (
            <li key={event.id}>
              <div className="audit-heading">
                <strong>{auditLabels[event.action]}</strong>
                <time dateTime={event.occurredAt}>{eventDateFormat.format(new Date(event.occurredAt))}</time>
              </div>
              <p>{event.actorSubject} · {event.actorRole} · Versão {event.proposalVersion}</p>
              <p>{event.fromStatus ? `${statusLabels[event.fromStatus]} → ` : ''}{statusLabels[event.toStatus]}</p>
            </li>
          ))}
        </ol>
      ))}
    </section>
  )
}
