import { expect } from '@playwright/test'

interface TraceBatch {
  resource?: { attributes?: { key: string; value: { stringValue?: string } }[] }
}

export async function verifyMonitoring(traceId: string) {
  const password = process.env.COTAFLOW_GRAFANA_PASSWORD
  if (!password) throw new Error('Configure COTAFLOW_GRAFANA_PASSWORD para verificar o monitoramento.')

  const grafana = 'http://127.0.0.1:13000'
  const prometheus = 'http://127.0.0.1:19090'
  const authorization = 'Basic ' + Buffer.from(`cotaflow:${password}`).toString('base64')

  await expect.poll(async () => {
    const response = await fetch(`${grafana}/api/datasources/proxy/uid/cotaflow-tempo/api/traces/${traceId}`, {
      headers: { Authorization: authorization },
      signal: AbortSignal.timeout(3_000),
    })
    if (!response.ok) return []
    const { batches } = await response.json() as { batches: TraceBatch[] }
    return batches.flatMap(({ resource }) =>
      resource?.attributes?.filter(({ key }) => key === 'service.name').map(({ value }) => value.stringValue) ?? [],
    )
  }, { timeout: 20_000, message: 'Trace do timeout com spans da API e do catálogo no Tempo' })
    .toEqual(expect.arrayContaining(['cotaflow-api', 'cotaflow-group-catalog']))

  await expect.poll(async () => {
    const query = new URLSearchParams({
      query: 'sum by (http_response_status_code) (cotaflow_http_requests_total{job="cotaflow-api",http_response_status_code=~"403|504"})',
    })
    const response = await fetch(`${prometheus}/api/v1/query?${query}`, { signal: AbortSignal.timeout(3_000) })
    if (!response.ok) return []
    const { data } = await response.json() as {
      data: { result: { metric: { http_response_status_code: string }; value: [number, string] }[] }
    }
    return data.result.filter(({ value }) => Number(value[1]) > 0).map(({ metric }) => metric.http_response_status_code)
  }, { timeout: 15_000, message: 'Respostas 403 e 504 exportadas para o Prometheus' })
    .toEqual(expect.arrayContaining(['403', '504']))
}
