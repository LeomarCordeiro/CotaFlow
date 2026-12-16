import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { createCotaFlowApi } from '../infrastructure/http/cotaflow-api'
import { App } from '../presentation/app'
import '../presentation/styles.css'

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App gateway={createCotaFlowApi()} />
  </StrictMode>,
)
