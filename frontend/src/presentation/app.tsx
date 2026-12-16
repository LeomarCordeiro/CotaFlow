import { Activity, ClipboardList, LayoutGrid, ListFilter, Search } from 'lucide-react'
import { useEffect, useState } from 'react'
import { filterProposals } from '../application/proposal-overview'
import type { ProposalOverview } from '../application/proposal-overview'
import { proposalStatuses } from '../domain/proposal'
import type { Proposal, ProposalStatus } from '../domain/proposal'

const statusLabels: Record<ProposalStatus, string> = {
  Draft: 'Rascunho',
  Submitted: 'Em análise',
  Approved: 'Aprovada',
  Rejected: 'Rejeitada',
}

const dateFormat = new Intl.DateTimeFormat('pt-BR', { dateStyle: 'medium', timeZone: 'UTC' })

type OverviewState =
  | { kind: 'loading' }
  | { kind: 'loaded'; overview: ProposalOverview }
  | { kind: 'error' }

interface AppProps {
  loadOverview: () => Promise<ProposalOverview>
}

export function App({ loadOverview }: AppProps) {
  const [state, setState] = useState<OverviewState>({ kind: 'loading' })
  const [attempt, setAttempt] = useState(0)

  useEffect(() => {
    let active = true
    loadOverview().then(
      (overview) => { if (active) setState({ kind: 'loaded', overview }) },
      () => { if (active) setState({ kind: 'error' }) },
    )
    return () => { active = false }
  }, [attempt, loadOverview])

  function retry() {
    setState({ kind: 'loading' })
    setAttempt((previous) => previous + 1)
  }

  return (
    <div className="app-shell">
      <a className="skip-link" href="#conteudo">Ir para o conteúdo</a>
      <aside className="sidebar">
        <a href="#visao-geral" className="brand">
          <span className="brand-icon"><Activity aria-hidden="true" size={22} /></span>
          <span>CotaFlow</span>
        </a>
        <nav aria-label="Navegação principal">
          <a className="nav-overview" href="#visao-geral"><LayoutGrid aria-hidden="true" size={18} /> Visão geral</a>
          {state.kind === 'loaded' && (
            <a className="nav-proposals" href="#propostas"><ClipboardList aria-hidden="true" size={18} /> Propostas</a>
          )}
        </nav>
        <span className="sidebar-version">CotaFlow Web · v0.7.0</span>
      </aside>
      <div className="workspace">
        <header className="workspace-bar">
          <span>Área de propostas</span>
          <span className="demo-badge">Dados fictícios</span>
        </header>
        <main id="conteudo" className="main-content" tabIndex={-1}>
          <div className="page-heading" id="visao-geral">
            <h1>Visão geral</h1>
            <p>Explore os estados do fluxo de propostas de consórcio.</p>
          </div>
          {state.kind === 'loading' && <p className="feedback" role="status">Carregando propostas…</p>}
          {state.kind === 'error' && (
            <div className="feedback">
              <p role="alert">Não foi possível carregar as propostas.</p>
              <button type="button" onClick={retry}>Tentar novamente</button>
            </div>
          )}
          {state.kind === 'loaded' && <Overview overview={state.overview} />}
        </main>
      </div>
    </div>
  )
}

function Overview({ overview }: { overview: ProposalOverview }) {
  const [query, setQuery] = useState('')
  const [status, setStatus] = useState<ProposalStatus | 'all'>('all')
  const visibleProposals = filterProposals(overview.proposals, query, status)

  function clearFilters() {
    setQuery('')
    setStatus('all')
  }

  return (
    <>
      <dl className="summary" aria-label="Resumo das propostas de demonstração">
        <div className="summary-card summary-total">
          <dt><span className="summary-icon"><ClipboardList aria-hidden="true" size={17} /></span> Total de propostas</dt>
          <dd>{overview.proposals.length}</dd>
        </div>
        {proposalStatuses.map((item) => (
          <div className="summary-card" key={item}>
            <dt><span className={`status-dot ${item.toLowerCase()}`} />{statusLabels[item]}</dt>
            <dd>{overview.counts[item]}</dd>
          </div>
        ))}
      </dl>
      <section id="propostas" className="proposal-panel" aria-labelledby="proposals-title">
        <div className="panel-heading">
          <div className="panel-icon"><ClipboardList aria-hidden="true" size={20} /></div>
          <div>
            <h2 id="proposals-title">Propostas de demonstração</h2>
            <p>Pesquise por referência, grupo ou código do candidato.</p>
          </div>
        </div>
        <div className="filters">
          <label className="filter-field">
            <span>Busca</span>
            <span className="filter-input">
              <Search aria-hidden="true" size={17} />
              <input type="search" value={query} onChange={(event) => setQuery(event.target.value)} placeholder="Ex. CF-1008" />
            </span>
          </label>
          <label className="filter-field">
            <span>Situação</span>
            <span className="filter-input">
              <ListFilter aria-hidden="true" size={17} />
              <select value={status} onChange={(event) => setStatus(event.target.value as ProposalStatus | 'all')}>
                <option value="all">Todas as situações</option>
                {proposalStatuses.map((item) => <option key={item} value={item}>{statusLabels[item]}</option>)}
              </select>
            </span>
          </label>
          {(query !== '' || status !== 'all') && <button type="button" className="clear-button" onClick={clearFilters}>Limpar filtros</button>}
        </div>
        {visibleProposals.length > 0 ? (
          <>
            <p className="scroll-hint">Role a tabela para ver as demais colunas.</p>
            <ProposalTable proposals={visibleProposals} />
          </>
        ) : (
          <div className="empty-state">
            <Search aria-hidden="true" size={23} />
            <h3>Nenhuma proposta encontrada</h3>
            <p>{overview.proposals.length ? 'Altere a busca ou a situação selecionada.' : 'A lista de demonstração está vazia.'}</p>
          </div>
        )}
        <p className="result-count" role="status">
          {visibleProposals.length} de {overview.proposals.length} propostas
        </p>
      </section>
    </>
  )
}

function ProposalTable({ proposals }: { proposals: readonly Proposal[] }) {
  return (
    <div className="table-scroll" tabIndex={0} role="region" aria-label="Tabela de propostas">
      <table>
        <caption className="sr-only">Propostas da demonstração que correspondem aos filtros</caption>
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
              <th scope="row">{proposal.id}</th>
              <td><span className={`status-pill ${proposal.status.toLowerCase()}`}><span className="status-dot" />{statusLabels[proposal.status]}</span></td>
              <td>{proposal.groupCode}</td>
              <td>{proposal.applicantCode}</td>
              <td><time dateTime={proposal.updatedOn}>{dateFormat.format(new Date(proposal.updatedOn))}</time></td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
