import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { loadProposalOverview } from '../application/proposal-overview'
import { demoProposalReader } from '../infrastructure/memory/demo-proposal-reader'
import { App } from '../presentation/app'
import '../presentation/styles.css'

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App loadOverview={() => loadProposalOverview(demoProposalReader)} />
  </StrictMode>,
)
