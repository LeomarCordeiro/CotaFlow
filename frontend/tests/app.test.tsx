// @vitest-environment jsdom
import '@testing-library/jest-dom/vitest'
import { cleanup, render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { loadProposalOverview } from '../src/application/proposal-overview'
import { demoProposalReader } from '../src/infrastructure/memory/demo-proposal-reader'
import { App } from '../src/presentation/app'

const loadDemo = () => loadProposalOverview(demoProposalReader)

afterEach(cleanup)

describe('frontend CotaFlow', () => {
  it('identifica os dados fictícios e carrega a lista do adaptador', async () => {
    render(<App loadOverview={loadDemo} />)

    expect(screen.getByRole('status')).toHaveTextContent('Carregando propostas')
    expect(screen.getByText('Dados fictícios')).toBeVisible()
    const table = await screen.findByRole('table')
    expect(within(table).getAllByRole('row')).toHaveLength(9)
    expect(within(table).getByRole('rowheader', { name: 'CF-1008' })).toBeVisible()
    expect(screen.getByRole('status')).toHaveTextContent('8 de 8 propostas')
  })

  it('filtra os registros, mostra a lista vazia e limpa os filtros', async () => {
    const user = userEvent.setup()
    render(<App loadOverview={loadDemo} />)
    await screen.findByRole('table')

    await user.selectOptions(screen.getByRole('combobox', { name: 'Situação' }), 'Approved')
    expect(screen.getByRole('status')).toHaveTextContent('3 de 8 propostas')
    const search = screen.getByRole('searchbox', { name: 'Busca' })
    await user.type(search, 'cand-007')
    expect(screen.getByRole('status')).toHaveTextContent('1 de 8 propostas')
    expect(screen.getByRole('rowheader', { name: 'CF-1007' })).toBeVisible()
    await user.clear(search)
    await user.type(search, 'sem resultados')
    expect(screen.getByRole('heading', { name: 'Nenhuma proposta encontrada' })).toBeVisible()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Limpar filtros' }))
    expect(screen.getByRole('status')).toHaveTextContent('8 de 8 propostas')
  })

  it('permite tentar novamente após falha do adaptador', async () => {
    const user = userEvent.setup()
    const read = vi.fn(loadDemo).mockRejectedValueOnce(new Error('Falha simulada'))
    render(<App loadOverview={read} />)

    expect(await screen.findByRole('alert')).toHaveTextContent('Não foi possível carregar as propostas')
    await user.click(screen.getByRole('button', { name: 'Tentar novamente' }))
    expect(await screen.findByRole('table')).toBeVisible()
    expect(read).toHaveBeenCalledTimes(2)
  })
})
