import { OidcClient, WebStorageStateStore } from 'oidc-client-ts'
import type { OidcLogin } from '../../application/ports/oidc-login'

export function httpsUrl(value: string | undefined): URL {
  const url = new URL(value ?? '')
  if (url.protocol !== 'https:' || url.username || url.password || url.search || url.hash) {
    throw new Error('URL OIDC inválida.')
  }
  return url
}

export const oidcCallbackPath = '/auth/callback'

export function createOidcLogin(authority: string, clientId: string, apiScope: string): OidcLogin & {
  complete(callback: string): Promise<{ token: string; displayName?: string }>
} {
  if (window.location.protocol !== 'https:' || !clientId || !apiScope || /\s/.test(apiScope)) {
    throw new Error('Configuração OIDC inválida.')
  }
  httpsUrl(authority)
  const client = new OidcClient({
    authority,
    client_id: clientId,
    redirect_uri: window.location.origin + oidcCallbackPath,
    response_type: 'code',
    response_mode: 'fragment',
    scope: `openid profile ${apiScope}`,
    stateStore: new WebStorageStateStore({ store: sessionStorage }),
    staleStateAgeInSeconds: 300,
    loadUserInfo: false,
    filterProtocolClaims: false,
  })

  async function verifyDiscovery() {
    const metadata = await client.metadataService.getMetadata()
    if (metadata.issuer !== authority) throw new Error('Emissor OIDC inválido.')
    httpsUrl(metadata.authorization_endpoint)
    httpsUrl(metadata.token_endpoint)
  }

  return {
    async begin() {
      await verifyDiscovery()
      const request = await client.createSigninRequest({ nonce: crypto.randomUUID(), prompt: 'login' })
      window.location.assign(request.url)
    },
    async complete(callback) {
      await verifyDiscovery()
      const response = await client.processSigninResponse(callback)
      const { iss, aud, azp, exp, preferred_username } = response.profile
      const audiences = Array.isArray(aud) ? aud : [aud]
      if (!response.id_token || !response.access_token || response.token_type?.toLowerCase() !== 'bearer' ||
        iss !== authority || !audiences.includes(clientId) ||
        ((azp !== undefined || audiences.length > 1) && azp !== clientId) ||
        !Number.isSafeInteger(exp) || exp * 1000 <= Date.now()) {
        throw new Error('Resposta OIDC inválida.')
      }
      return { token: response.access_token, displayName: typeof preferred_username === 'string' ? preferred_username : undefined }
    },
  }
}
