import { useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import type { ProposalCommand, ProposalRepository } from '../application/ports/proposal-reader'
import { RequestError } from '../application/ports/session-gateway'
import type { Proposal } from '../domain/proposal'

export type ProposalAction = ProposalCommand['kind']

export const actionLabels: Record<ProposalAction, string> = {
  create: 'Criar proposta',
  submit: 'Enviar para análise',
  approve: 'Aprovar proposta',
  reject: 'Rejeitar proposta',
}

interface Attempt {
  command: ProposalCommand
  key: string
}

function errorMessage(status: number | undefined) {
  if (status === 400) return 'Confira os dados informados.'
  if (status === 403) return 'Sua conta não tem permissão para executar esta ação.'
  if (status === 404) return 'A proposta não está disponível.'
  if (status === 409) return 'A operação entrou em conflito com o estado atual. Atualize a proposta antes de tentar novamente.'
  if (status === 422) return 'O grupo está indisponível para novas propostas. Confira o código informado.'
  return 'O resultado da operação não foi confirmado. Tente novamente para reutilizar a mesma chave.'
}

export function ProposalCommandForm({ repository, action, proposalId, onSuccess, onUnauthorized, onCancel }: {
  repository: ProposalRepository
  action: ProposalAction
  proposalId?: string
  onSuccess: (proposal: Proposal) => void
  onUnauthorized: () => void
  onCancel: () => void
}) {
  const [attempt, setAttempt] = useState<Attempt | null>(null)
  const [pending, setPending] = useState(false)
  const [group, setGroup] = useState('')
  const [applicant, setApplicant] = useState('')
  const [reason, setReason] = useState('')
  const [error, setError] = useState('')
  const active = useRef(false)

  useEffect(() => {
    active.current = true
    return () => { active.current = false }
  }, [])

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending) return
    let command = attempt?.command
    if (!command) {
      if (action === 'create') {
        command = { kind: action, groupCode: group.trim(), applicantCode: applicant.trim() }
      } else {
        if (!proposalId) return
        if (action === 'reject' && !reason.trim()) {
          setError('Informe o motivo da rejeição.')
          return
        }
        command = action === 'reject'
          ? { kind: action, id: proposalId, reason: reason.trim() }
          : { kind: action, id: proposalId }
      }
    }
    const operation = attempt ?? { command, key: crypto.randomUUID() }
    setAttempt(operation)
    setError('')
    setPending(true)
    try {
      const proposal = await repository.execute(operation.command, operation.key)
      if (active.current) onSuccess(proposal)
    } catch (failure) {
      if (!active.current) return
      const status = failure instanceof RequestError ? failure.status : undefined
      if (status === 401) {
        onUnauthorized()
        return
      }
      if (status !== undefined && [400, 403, 404, 409, 422].includes(status)) setAttempt(null)
      setError(errorMessage(status))
    } finally {
      if (active.current) setPending(false)
    }
  }

  return (
    <form className="command-form" onSubmit={submit}>
      {action === 'create' && (
        <fieldset disabled={attempt !== null}>
          <label>Código do grupo
            <input required maxLength={64} value={group} pattern="[A-Za-z0-9_\-]+" placeholder="GRP-DEMO"
              onChange={(event) => setGroup(event.target.value)} />
          </label>
          <label>Código do candidato
            <input required maxLength={64} value={applicant} pattern="[A-Za-z0-9_\-]+"
              onChange={(event) => setApplicant(event.target.value)} />
          </label>
        </fieldset>
      )}
      {action === 'reject' && (
        <fieldset disabled={attempt !== null}>
          <label>Motivo da rejeição
            <textarea required maxLength={240} rows={3} value={reason} onChange={(event) => setReason(event.target.value)} />
          </label>
        </fieldset>
      )}
      {error && <p className="error-message" role="alert">{error}</p>}
      <div className="action-buttons">
        <button className={action === 'reject' ? 'danger-button' : 'primary-button'} type="submit" disabled={pending}>
          {pending ? 'Enviando…' : attempt ? 'Tentar novamente' : actionLabels[action]}
        </button>
        <button type="button" disabled={pending} onClick={onCancel}>
          {attempt ? 'Voltar sem reenviar' : 'Cancelar'}
        </button>
      </div>
    </form>
  )
}
