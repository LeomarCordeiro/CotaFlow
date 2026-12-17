import { randomUUID } from 'node:crypto';
import { performance } from 'node:perf_hooks';

const [mode, portArg, workersArg, operationsArg, rowsArg] = process.argv.slice(2);
const port = Number(portArg);
const workers = Number(workersArg);
const operations = Number(operationsArg);
const rows = Number(rowsArg);
if (!Number.isInteger(port) || port < 1024 || port > 65535 ||
    !Number.isInteger(workers) || workers < 1 || workers > 64 ||
    !Number.isInteger(operations) || operations < 1 || operations > 5000 ||
    !Number.isInteger(rows) || rows < 1000 || rows > 200000) {
  throw new Error('Parâmetros inválidos para o laboratório local.');
}

const base = `http://127.0.0.1:${port}`;
const collection = '/api/v1/proposals';
const statuses = ['Draft', 'Submitted', 'Approved', 'Rejected'];

function fixtureId(index) {
  return `10000000-0000-4000-8000-${index.toString(16).padStart(12, '0')}`;
}

async function request(path, options = {}) {
  const { method = 'GET', token, data, key } = options;
  const headers = {};
  if (token) headers.Authorization = `Bearer ${token}`;
  if (data !== undefined) headers['Content-Type'] = 'application/json';
  if (key) headers['Idempotency-Key'] = key;
  const start = performance.now();
  const response = await fetch(base + path, {
    method, headers, body: data === undefined ? undefined : JSON.stringify(data), signal: AbortSignal.timeout(12000),
  });
  const body = await response.json();
  return { status: response.status, body, elapsed: performance.now() - start,
    replayed: response.headers.get('idempotency-replayed') === 'true' };
}

function requireStatus(response, expected, label) {
  if (response.status !== expected) throw new Error(`${label}: HTTP ${response.status}, esperado ${expected}.`);
}

async function signIn(role) {
  const password = process.env[`COTAFLOW_LOAD_${role.toUpperCase()}_PASSWORD`];
  if (!password) throw new Error('Credencial temporária de laboratório ausente.');
  const response = await request('/api/v1/auth/login', { method: 'POST', data: { username: role, password } });
  requireStatus(response, 200, 'login');
  return response.body.accessToken;
}

function pick(index) {
  if (index % 10 < 7) {
    const status = statuses[Math.floor(index / 10) % statuses.length];
    const page = 1 + Math.floor(index / 40) % 3;
    return { kind: 'list', path: `${collection}?status=${status}&page=${page}&size=20`, status, page };
  }
  const id = fixtureId(1 + Math.floor(index / 10) % 16);
  return { kind: 'detail', path: `${collection}/${id}`, id };
}

async function sample(query, token) {
  const result = await request(query.path, { token });
  requireStatus(result, 200, query.kind);
  const valid = query.kind === 'detail'
    ? result.body.id === query.id
    : result.body.page === query.page && result.body.size === 20 && result.body.items.length === 20 &&
      result.body.total >= Math.floor(rows / 4) &&
      result.body.items.every(item => item.status === query.status);
  if (!valid) throw new Error(`Resposta semanticamente inválida: ${query.kind}.`);
  return result.elapsed;
}

function statistics(samples) {
  if (!samples.length) return null;
  samples.sort((a, b) => a - b);
  const percentile = value => Number(samples[Math.ceil(samples.length * value) - 1].toFixed(3));
  return { requests: samples.length, p50_ms: percentile(0.5), p95_ms: percentile(0.95), p99_ms: percentile(0.99) };
}

async function load(token, count) {
  const start = performance.now();
  const results = await Promise.all(Array.from({ length: workers }, async (_, worker) => {
    const list = [], detail = [], errors = [];
    for (let index = 0; index < count; index++) {
      const query = pick(index + worker * 13);
      try { (query.kind === 'list' ? list : detail).push(await sample(query, token)); }
      catch (error) { if (errors.length < 3) errors.push(error.message); }
    }
    return { list, detail, errors };
  }));
  const elapsed = (performance.now() - start) / 1000;
  const list = results.flatMap(result => result.list);
  const detail = results.flatMap(result => result.detail);
  const success = list.length + detail.length;
  return {
    seconds: Number(elapsed.toFixed(3)), attempted: workers * count, errors: workers * count - success,
    requestsPerSecond: Number((success / elapsed).toFixed(2)),
    all: statistics([...list, ...detail]), list: statistics(list), detail: statistics(detail),
    errorExamples: [...new Set(results.flatMap(result => result.errors))].slice(0, 5),
  };
}

async function checkIdempotencyAndCatalog(token) {
  const data = { groupCode: 'GRP-DEMO', applicantCode: 'LOAD-RESILIENCE' };
  const key = randomUUID();
  const batch = await Promise.all(Array.from({ length: 8 },
    () => request(collection, { method: 'POST', token, data, key })));
  for (const result of batch) requireStatus(result, 201, 'criação idempotente');
  const ids = new Set(batch.map(result => result.body.id));
  const replays = batch.filter(result => result.replayed).length;
  if (ids.size !== 1 || replays !== 7) throw new Error('Criação concorrente não deduplicada.');
  const [id] = ids;
  const path = `${collection}/${id}`;
  const first = await request(path, { token });
  requireStatus(first, 200, 'consulta antes da transição');
  if (first.body.status !== 'Draft') throw new Error('Estado inicial inesperado.');
  const submitted = await request(path + '/submit', { method: 'POST', token, key: randomUUID() });
  requireStatus(submitted, 200, 'submissão durante indisponibilidade do Redis');
  const fresh = await request(path, { token });
  requireStatus(fresh, 200, 'consulta após submissão');
  if (fresh.body.status !== 'Submitted') throw new Error('Consulta retornou estado anterior.');
  const slow = await request(collection, { method: 'POST', token, key: randomUUID(),
    data: { groupCode: 'GRP-SLOW', applicantCode: 'LOAD-CATALOG-TIMEOUT' } });
  requireStatus(slow, 504, 'catálogo lento');
  return { id, replays, catalogStatus: slow.status, catalogTimeoutMs: Number(slow.elapsed.toFixed(3)) };
}

const token = process.env.COTAFLOW_LOAD_TOKEN || await signIn('operator');
let result;
switch (mode) {
  case 'steady': {
    for (let offset = 0; offset < 480; offset += workers) {
      await Promise.all(Array.from({ length: Math.min(workers, 480 - offset) },
        (_, i) => sample(pick(offset + i), token)));
    }
    result = await load(token, operations);
    break;
  }
  case 'fallback':
    result = await load(token, operations);
    break;
  case 'write':
    result = await checkIdempotencyAndCatalog(token);
    break;
  case 'probe': {
    const id = process.env.COTAFLOW_LOAD_PROBE_ID;
    if (!/^[0-9a-f-]{36}$/.test(id ?? '')) throw new Error('Proposta de recuperação ausente.');
    const response = await request(`${collection}/${id}`, { token });
    requireStatus(response, 200, 'consulta após recuperação');
    if (response.body.status !== 'Submitted') throw new Error('Estado incorreto após recuperação.');
    result = { id, state: response.body.status };
    break;
  }
  default:
    throw new Error('Modo inválido.');
}
console.log(JSON.stringify(result));
if (result.errors > 0) process.exitCode = 1;
