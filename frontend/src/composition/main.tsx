import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { createCotaFlowApi } from '../infrastructure/http/cotaflow-api'
import { createOidcLogin, httpsUrl, oidcCallbackPath } from '../infrastructure/http/oidc-client'
import { App } from '../presentation/app'
import '../presentation/styles.css'

const root = createRoot(document.getElementById('root')!)

async function start() {
  const { VITE_COTAFLOW_LOGIN_MODE, VITE_COTAFLOW_OIDC_AUTHORITY, VITE_COTAFLOW_OIDC_CLIENT_ID,
    VITE_COTAFLOW_OIDC_SCOPE, VITE_COTAFLOW_API_ORIGIN } = import.meta.env
  if (!VITE_COTAFLOW_LOGIN_MODE || VITE_COTAFLOW_LOGIN_MODE === 'laboratory') {
    root.render(<StrictMode><App gateway={createCotaFlowApi()} /></StrictMode>)
    return
  }
  const callback = window.location.pathname === oidcCallbackPath ? window.location.href : undefined
  if (callback) window.history.replaceState(null, '', '/')
  try {
    if (VITE_COTAFLOW_LOGIN_MODE !== 'oidc') throw new Error('Modo de autenticação inválido.')
    const origin = VITE_COTAFLOW_API_ORIGIN ? httpsUrl(VITE_COTAFLOW_API_ORIGIN) : null
    if (origin && origin.pathname !== '/') throw new Error('Origem da API inválida.')
    const gateway = createCotaFlowApi(fetch, origin?.origin)
    const oidc = createOidcLogin(VITE_COTAFLOW_OIDC_AUTHORITY, VITE_COTAFLOW_OIDC_CLIENT_ID, VITE_COTAFLOW_OIDC_SCOPE)
    if (!callback) {
      root.render(<StrictMode><App oidc={oidc} /></StrictMode>)
      return
    }
    root.render(<main className="login-page"><p role="status">Concluindo login…</p></main>)
    try {
      const { token, displayName } = await oidc.complete(callback)
      root.render(<StrictMode><App oidc={oidc} initialSession={gateway.openSession(token, displayName)} /></StrictMode>)
    } catch {
      root.render(<StrictMode><App oidc={oidc} initialNotice="Não foi possível concluir o login. Inicie uma nova tentativa." /></StrictMode>)
    }
  } catch {
    root.render(<main className="login-page"><p role="alert">Configuração de autenticação inválida.</p></main>)
  }
}

void start()
