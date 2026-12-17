import { Activity, ArrowLeft, ClipboardList, ListFilter, LogOut, Plus } from 'lucide-react'
import { useCallback, useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import type { ProposalPage, ProposalQuery, ProposalRepository } from '../application/ports/proposal-reader'
import { RequestError } from '../application/ports/session-gateway'
import type { ActiveSession, SessionGateway } from '../application/ports/session-gateway'
import type { OidcLogin } from '../application/ports/oidc-login'
import { permissionsByRole } from '../application/session'
import { proposalStatuses } from '../domain/proposal'
import type { Proposal, ProposalStatus } from '../domain/proposal'
import { ProposalCommandForm } from './proposal-command'
import { ProposalDetails } from './proposal-details'
import { dateFormat, statusLabels } from './proposal-format'
const maxPage = 10_000

type SignIn = { gateway: SessionGateway; oidc?: never } | { oidc: OidcLogin; gateway?: never }

export function App({ gateway, oidc, initialSession, initialNotice }: SignIn & {
  initialSession?: ActiveSession
  initialNotice?: string
}) {
  const [session, setSession] = useState<ActiveSession | null>(initialSession ?? null)
  const [notice, setNotice] = useState(initialNotice ?? '')

  const expireSession = useCallback(() => {
    setSession(null)
    setNotice('Sua sessão expirou ou ficou inválida. Entre novamente.')
  }, [])

  useEffect(() => {
    if (!session) return
    const timeout = window.setTimeout(expireSession, Math.max(0, session.identity.expiresAt - Date.now()))
    return () => window.clearTimeout(timeout)
  }, [session, expireSession])

  if (!session) {
    if (oidc) return <OidcLoginScreen login={oidc} notice={notice} />
    return <Login gateway={gateway} notice={notice} onLogin={(active) => {
      setNotice('')
      setSession(active)
    }} />
  }

  return <Workspace session={session} onSignOut={() => setSession(null)} onUnauthorized={expireSession} />
}

type ProposalView = { kind: 'list' } | { kind: 'create' } | { kind: 'detail'; id: string }

function Workspace({ session, onSignOut, onUnauthorized }: {
  session: ActiveSession
  onSignOut: () => void
  onUnauthorized: () => void
}) {
  const { identity, proposals } = session
  const [view, setView] = useState<ProposalView>({ kind: 'list' })
  const [revision, setRevision] = useState(0)
  const refreshList = () => setRevision((value) => value + 1)
  const showList = () => setView({ kind: 'list' })
  const showDetail = (id: string) => setView({ kind: 'detail', id })

  return (
    <div className="app-shell">
      <a className="skip-link" href="#conteudo">Ir para o conteúdo</a>
      <aside className="sidebar">
        <Brand />
        <nav aria-label="Navegação principal">
          <a className="nav-proposals" aria-current={view.kind === 'list' ? 'page' : undefined}
            href="#propostas" onClick={showList}><ClipboardList aria-hidden="true" size={18} /> Propostas</a>
        </nav>
        <span className="sidebar-version">CotaFlow Web · v1.9.0</span>
      </aside>
      <div className="workspace">
        <header className="workspace-bar">
          <span>Área de propostas</span>
          <div className="session-controls">
            <span className="identity">{identity.subject} <span className="role-badge">{identity.role}</span></span>
            <button type="button" onClick={onSignOut}>
              <LogOut aria-hidden="true" size={16} /> Sair
            </button>
          </div>
        </header>
        <main id="conteudo" className="main-content" tabIndex={-1}>
          <div className="page-heading heading-actions">
            <div>
              {view.kind !== 'list' && (
                <button type="button" className="back-button" onClick={showList}>
                  <ArrowLeft aria-hidden="true" size={16} /> Voltar à lista
                </button>
              )}
              <h1>{view.kind === 'list' ? 'Propostas' : view.kind === 'create' ? 'Nova proposta' : 'Detalhes da proposta'}</h1>
              {view.kind === 'list' && <p>Consulte as propostas de consórcio por situação.</p>}
            </div>
            {view.kind === 'list' && identity.role === 'Operator' && (
              <button type="button" className="primary-button" onClick={() => setView({ kind: 'create' })}>
                <Plus aria-hidden="true" size={17} /> Nova proposta
              </button>
            )}
          </div>
          <div hidden={view.kind !== 'list'}>
            <section aria-labelledby="permissions-title" className="permissions-panel">
              <h2 id="permissions-title">Permissões na API</h2>
              <ul>{permissionsByRole[identity.role].map((permission) => <li key={permission}>{permission}</li>)}</ul>
            </section>
            <ProposalList reader={proposals} revision={revision} onOpen={showDetail} onUnauthorized={onUnauthorized} />
          </div>
          {view.kind === 'create' && identity.role === 'Operator' && (
            <section className="proposal-panel detail-panel" aria-labelledby="create-heading">
              <h2 id="create-heading">Dados para cadastro</h2>
              <ProposalCommandForm action="create" repository={proposals} onUnauthorized={onUnauthorized}
                onCancel={showList} onSuccess={(created) => { refreshList(); showDetail(created.id) }} />
            </section>
          )}
          {view.kind === 'detail' && (
            <ProposalDetails key={view.id} id={view.id} role={identity.role} repository={proposals}
              onUnauthorized={onUnauthorized} onChange={refreshList} />
          )}
        </main>
      </div>
    </div>
  )
}

function Brand() {
  return (
    <div className="brand">
      <span className="brand-icon"><Activity aria-hidden="true" size={22} /></span>
      <span>CotaFlow</span>
    </div>
  )
}

function OidcLoginScreen({ login, notice }: { login: OidcLogin; notice: string }) {
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')

  async function begin() {
    setPending(true)
    setError('')
    try {
      await login.begin()
    } catch {
      setError('Não foi possível acessar o provedor de identidade. Tente novamente.')
      setPending(false)
    }
  }

  return (
    <main className="login-page">
      <div className="login-panel">
        <Brand />
        <header><h1>Entrar no CotaFlow</h1></header>
        {(error || notice) && <p className="error-message" role="alert">{error || notice}</p>}
        <button type="button" disabled={pending} onClick={begin}>
          {pending ? 'Abrindo provedor…' : 'Entrar com o provedor de identidade'}
        </button>
      </div>
    </main>
  )
}

function Login({ gateway, notice, onLogin }: {
  gateway: SessionGateway
  notice: string
  onLogin: (session: ActiveSession) => void
}) {
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending || !username.trim() || !password) return
    setPending(true)
    setError('')
    try {
      onLogin(await gateway.login({ username: username.trim(), password }))
    } catch (failure) {
      const status = failure instanceof RequestError ? failure.status : null
      if (status === 401) setError('Usuário ou senha inválidos.')
      else if (status === 403) setError('Esta conta não tem permissão para entrar.')
      else if (status === 429) setError('Muitas tentativas de login. Aguarde um minuto e tente novamente.')
      else setError('Não foi possível entrar. Confira se a API está em execução.')
    } finally {
      setPassword('')
      setPending(false)
    }
  }

  return (
    <main className="login-page">
      <div className="login-panel">
        <Brand />
        <header>
          <h1>Entrar no CotaFlow</h1>
          <p>Use sua conta de laboratório para consultar propostas.</p>
        </header>
        {(error || notice) && <p className="error-message" role="alert">{error || notice}</p>}
        <form onSubmit={submit}>
          <fieldset disabled={pending}>
            <label>Usuário
              <input name="username" autoComplete="username" value={username} maxLength={64} required
                onChange={(event) => setUsername(event.target.value)} />
            </label>
            <label>Senha
              <input name="password" type="password" autoComplete="current-password" value={password} maxLength={256} required
                onChange={(event) => setPassword(event.target.value)} />
            </label>
            <button type="submit">{pending ? 'Entrando…' : 'Entrar'}</button>
          </fieldset>
        </form>
      </div>
    </main>
  )
}

type ListResult =
  | { query: ProposalQuery; attempt: number; revision: number; page: ProposalPage }
  | { query: ProposalQuery; attempt: number; revision: number; message: string }

function ProposalList({ reader, revision, onOpen, onUnauthorized }: {
  reader: ProposalRepository
  revision: number
  onOpen: (id: string) => void
  onUnauthorized: () => void
}) {
  const [query, setQuery] = useState<ProposalQuery>({ page: 1, size: 10 })
  const [attempt, setAttempt] = useState(0)
  const [result, setResult] = useState<ListResult | null>(null)
  const current = result?.query === query && result.attempt === attempt && result.revision === revision ? result : null
  const page = current && 'page' in current ? current.page : null
  const lastPage = page ? Math.min(maxPage, Math.max(1, Math.ceil(page.total / page.size))) : null

  useEffect(() => {
    const controller = new AbortController()
    reader.list(query, controller.signal).then(
      (data) => {
        if (!controller.signal.aborted) setResult({ query, attempt, revision, page: data })
      },
      (error: unknown) => {
        if (controller.signal.aborted) return
        if (error instanceof RequestError && error.status === 401) {
          onUnauthorized()
          return
        }
        const message = error instanceof RequestError && error.status === 403
          ? 'Sua conta não tem permissão para consultar estas propostas.'
          : 'Não foi possível carregar as propostas.'
        setResult({ query, attempt, revision, message })
      },
    )
    return () => controller.abort()
  }, [reader, query, attempt, revision, onUnauthorized])

  return (
    <section id="propostas" className="proposal-panel" aria-labelledby="proposals-title">
      <div className="panel-heading">
        <div className="panel-icon"><ClipboardList aria-hidden="true" size={20} /></div>
        <div><h2 id="proposals-title">Lista de propostas</h2><p>Registros do ambiente conectado à API.</p></div>
      </div>
      <div className="filters">
        <label className="filter-field">
          <span>Situação</span>
          <span className="filter-input">
            <ListFilter aria-hidden="true" size={17} />
            <select value={query.status ?? ''} onChange={(event) => setQuery({
              ...query,
              status: (event.target.value || undefined) as ProposalStatus | undefined,
              page: 1,
            })}>
              <option value="">Todas as situações</option>
              {proposalStatuses.map((status) => <option key={status} value={status}>{statusLabels[status]}</option>)}
            </select>
          </span>
        </label>
        <label className="filter-field">
          <span>Por página</span>
          <span className="filter-input">
            <select value={query.size} onChange={(event) => setQuery({ ...query, size: Number(event.target.value), page: 1 })}>
              {[5, 10, 20, 50].map((size) => <option key={size}>{size}</option>)}
            </select>
          </span>
        </label>
      </div>
      {!current && <p className="list-feedback" role="status">Carregando propostas…</p>}
      {current && 'message' in current && (
        <div className="list-feedback">
          <p className="error-message" role="alert">{current.message}</p>
          <button type="button" onClick={() => setAttempt((value) => value + 1)}>Tentar novamente</button>
        </div>
      )}
      {page && (page.items.length > 0 ? (
        <>
          <p className="scroll-hint">Role a tabela para ver as demais colunas.</p>
          <ProposalTable proposals={page.items} onOpen={onOpen} />
        </>
      ) : <p className="list-feedback">Nenhuma proposta nesta página.</p>)}
      <div className="pagination">
        <p role="status">
          Página {query.page}{lastPage !== null ? ` de ${lastPage} · ${page?.total} propostas` : ''}
        </p>
        <div>
          <button type="button" disabled={query.page <= 1} onClick={() => setQuery({ ...query, page: query.page - 1 })}>Anterior</button>
          <button type="button" disabled={lastPage === null || query.page >= lastPage}
            onClick={() => setQuery({ ...query, page: query.page + 1 })}>Próxima</button>
        </div>
      </div>
    </section>
  )
}

function ProposalTable({ proposals, onOpen }: {
  proposals: readonly Proposal[]
  onOpen: (id: string) => void
}) {
  return (
    <div className="table-scroll" tabIndex={0} role="region" aria-label="Tabela de propostas">
      <table>
        <caption className="sr-only">Propostas da página atual</caption>
        <thead>
          <tr>
            <th scope="col">Referência</th>
            <th scope="col">Situação</th>
            <th scope="col">Grupo</th>
            <th scope="col">Candidato</th>
            <th scope="col">Atualização</th>
          </tr>
        </thead>
        <tbody>
          {proposals.map((proposal) => (
            <tr key={proposal.id}>
              <th scope="row" className="proposal-id">
                <button type="button" className="proposal-link" onClick={() => onOpen(proposal.id)}>{proposal.id}</button>
              </th>
              <td><span className={`status-pill ${proposal.status.toLowerCase()}`}><span className="status-dot" />{statusLabels[proposal.status]}</span></td>
              <td>{proposal.groupCode}</td>
              <td>{proposal.applicantCode}</td>
              <td><time dateTime={proposal.updatedAt}>{dateFormat.format(new Date(proposal.updatedAt))}</time></td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
