// Wire protocol v2 from package:oidc_web_core for a login opened in a new tab.
const callback = window.location.href
window.history.replaceState(null, '', window.location.pathname)
if (typeof BroadcastChannel !== 'undefined') {
  const channel = new BroadcastChannel('oidc_flutter_web/redirect')
  const timer = window.setTimeout(() => channel.close(), 10_000)
  channel.onmessage = (event) => {
    if (typeof event.data !== 'string') return
    let reply
    try { reply = JSON.parse(event.data) } catch { return }
    if (reply?.v !== 2 || reply.type !== 'ack') return
    window.clearTimeout(timer)
    channel.close()
    if (reply.status === 'ok') window.close()
    else document.getElementById('status').textContent = 'Login não concluído. Volte ao CotaFlow para tentar novamente.'
  }
  channel.postMessage(JSON.stringify({ v: 2, type: 'redirect', uri: callback }))
}
