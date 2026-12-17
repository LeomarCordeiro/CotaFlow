import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const require = createRequire(new URL('../frontend/package.json', import.meta.url));
const { chromium } = require('playwright');
const port = Number(process.argv[2]);
const password = process.env.COTAFLOW_TEST_AUDITOR_PASSWORD;
assert(Number.isInteger(port) && port >= 1024 && port <= 65535 && password, 'Ambiente de teste local inválido.');

const browser = await chromium.launch(process.platform === 'win32' ? { channel: 'msedge' } : {});
const page = await browser.newPage({ viewport: { width: 428, height: 900 } });
try {
  page.setDefaultTimeout(15000);
  await page.goto(`http://127.0.0.1:${port}`);
  const accessibility = page.locator('flt-semantics-placeholder');
  await accessibility.waitFor({ state: 'attached' });
  await accessibility.evaluate(element => element.click());
  const proposal = code => page.getByRole('button', { name: new RegExp(code) })
    .or(page.locator(`[aria-label*="${code}"]`))
    .or(page.getByText(code, { exact: true })).first();

  async function signIn(secret) {
    for (const [field, value] of [['Usuário', 'auditor'], ['Senha', secret]]) {
      await page.getByRole('textbox', { name: field, exact: true }).click();
      await page.keyboard.press('Control+A');
      await page.keyboard.type(value);
    }
    const response = page.waitForResponse(res => res.url().endsWith('/api/v1/auth/login'));
    await page.getByRole('button', { name: 'Entrar', exact: true }).click();
    return (await response).status();
  }

  assert.equal(await signIn('senha-incorreta-de-teste'), 401);
  await page.locator('[id^="flt-semantic-node-"]')
    .getByText('Usuário ou senha inválidos.', { exact: true }).waitFor();
  assert.equal(await signIn(password), 200);
  await proposal('LOAD-24').waitFor();
  await page.getByText('24 propostas', { exact: true }).waitFor();
  await page.getByRole('button', { name: 'Próxima página' }).click();
  await page.getByText('Página 2', { exact: true }).waitFor();
  await proposal('LOAD-4').waitFor();
  await page.getByText('Todas as situações', { exact: true }).click();
  const filtered = page.waitForResponse(res => new URL(res.url()).searchParams.get('status') === 'Approved');
  await page.getByRole('menuitem', { name: 'Aprovada', exact: true }).click();
  assert.equal((await filtered).status(), 200);
  await page.getByText('6 propostas', { exact: true }).waitFor();
  const id = '10000000-0000-4000-8000-000000000017';
  const detail = page.waitForResponse(res => res.url().endsWith(`/api/v1/proposals/${id}`));
  await proposal('LOAD-23').click();
  const response = await detail;
  assert.equal(response.status(), 200);
  assert.equal((await response.json()).id, id);
  await page.getByText('Detalhes da proposta', { exact: true }).waitFor();
  await page.getByRole('group', { name: /LOAD-23.*Identificador/ }).waitFor();
  await page.getByRole('button', { name: 'Sair' }).click();
  await page.getByRole('button', { name: 'Entrar', exact: true }).waitFor();
  console.log('FLUTTER WEB OK: login 401/200, listagem, paginação, filtro, detalhe e logout com a API local.');
} catch (error) {
  const snapshot = await page.locator('body').ariaSnapshot();
  console.error(snapshot.replaceAll(password, '[redigido]'));
  throw error;
} finally {
  await browser.close();
}
