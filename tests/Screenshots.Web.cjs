// Regenerates the light/dark product screenshots in docs/ui from a real Release
// build. All accounts, machines and groups are synthetic and live in a temporary
// database; nothing here enters the installers. Requires Playwright (or
// playwright-core with PLAYWRIGHT_CHROMIUM_EXECUTABLE pointing at Edge/Chrome).
let playwright;
try { playwright = require('playwright'); } catch { playwright = require('playwright-core'); }
const { spawn, spawnSync } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const crypto = require('node:crypto');

const root = path.resolve(__dirname, '..');
const temp = fs.mkdtempSync(path.join(os.tmpdir(), 'BeRDP-shots-'));
const password = crypto.randomBytes(24).toString('base64');
const env = { ...process.env, ASPNETCORE_ENVIRONMENT: 'Production',
  Storage__DataDirectory: temp, Jwt__Key: crypto.randomBytes(48).toString('base64'),
  Cors__AllowedOrigins__0: 'http://127.0.0.1:5517' };
const backend = path.join(root, 'src/BeRdp.Backend');
const portal = path.join(root, 'src/BeRdp.AdminConsole');
const dll = path.join(backend, 'bin/Release/net10.0/BeRdp.Backend.dll');
const output = path.join(root, 'docs/ui');
const bootstrap = spawnSync('dotnet', [dll, '--bootstrap-admin', 'admin'],
  { cwd: backend, env, input: password + '\n', windowsHide: true });
if (bootstrap.status !== 0) throw new Error('Bootstrap failed: ' + bootstrap.stderr);

async function api(route, token, method = 'GET', body) {
  const response = await fetch('http://127.0.0.1:5501' + route, { method,
    headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}) },
    body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await response.text();
  if (!response.ok) throw new Error(`${method} ${route} -> ${response.status} ${text}`);
  return text ? JSON.parse(text) : null;
}
async function ready(url) {
  for (let i = 0; i < 100; i++) {
    try { if ((await fetch(url)).ok) return; } catch {}
    await new Promise(r => setTimeout(r, 100));
  }
  throw new Error('Server did not become ready: ' + url);
}

// Synthetic directory of a company, for the parts that need a domain.
const domain = 'firma.local';
const people = [
  ['ayse.yilmaz', 'Ayşe Yılmaz'], ['mehmet.kaya', 'Mehmet Kaya'], ['zeynep.demir', 'Zeynep Demir'],
  ['can.ozturk', 'Can Öztürk'], ['elif.sahin', 'Elif Şahin'], ['burak.celik', 'Burak Çelik']]
  .map(([samAccountName, displayName], index) => ({ samAccountName, displayName, domainName: domain,
    userPrincipalName: `${samAccountName}@${domain}`, sid: `S-1-5-21-1111111111-2222222222-3333333333-${1101 + index}` }));
const groups = ['rdp-muhasebe', 'rdp-muhendislik', 'rdp-ik', 'bt-yoneticileri'].map(groupName => ({ groupName, domainName: domain }));

async function seed(token) {
  const ids = {};
  for (const person of people) ids[person.samAccountName] = (await api('/users/ad', token, 'POST', person)).id;
  await api(`/users/${ids['zeynep.demir']}/role`, token, 'PUT', { isAdmin: false, canAccessAdminConsole: true });
  await api(`/users/${ids['can.ozturk']}/role`, token, 'PUT', { isAdmin: true, canAccessAdminConsole: true });
  await api('/admin/access-groups', token, 'POST', groups[3]);
  const machines = [
    ['MUH-PC01', '10.20.30.11', ['rdp-muhasebe'], ['ayse.yilmaz']],
    ['MUH-PC02', '10.20.30.12', ['rdp-muhasebe'], []],
    ['CAD-01', '10.20.40.21', ['rdp-muhendislik'], ['mehmet.kaya', 'can.ozturk']],
    ['CAD-02', '10.20.40.22', ['rdp-muhendislik'], []],
    ['IK-PC01', '10.20.50.31', ['rdp-ik'], ['elif.sahin']],
    ['TEST-WIN11', '10.20.60.41', [], ['burak.celik', 'zeynep.demir']]];
  for (const [name, ipAddress, groupNames, users] of machines) {
    await api('/machines', token, 'POST', { name, ipAddress, rdpHostName: `${name.toLowerCase()}.${domain}`, rdpPort: 3389,
      entitledUserIds: users.map(sam => ids[sam]), entitledAdGroups: groupNames.map(groupName => ({ groupName, domainName: domain })) });
  }
}

// This computer has no domain and cannot reach the synthetic addresses; these answers come from the script instead.
async function simulateDomain(context) {
  const json = (pattern, body) => context.route(pattern, route => route.fulfill({ json: typeof body === 'function' ? body(new URL(route.request().url())) : body }));
  const matching = (items, field) => url => items.filter(x => x[field].toLocaleLowerCase('tr').includes(url.searchParams.get('query').toLocaleLowerCase('tr')));
  await json('**/login/options', { windowsSso: true });
  await json('**/ad/config', { enabled: true, domainName: domain, useMachineCredentials: true, hasBindPassword: false, isDetected: true });
  await json('**/ad/users?*', matching(people, 'displayName'));
  await json('**/ad/groups?*', matching(groups, 'groupName'));
  await context.route('**/admin/machines?*', async route => {
    const response = await route.fetch();
    const body = await response.json();
    await route.fulfill({ response, json: { ...body, items: body.items.map(item => ({ ...item, isOnline: item.name !== 'CAD-02' })) } });
  });
  await context.route('**/admin/users?*', async route => {
    const response = await route.fetch();
    const body = await response.json();
    await route.fulfill({ response, json: { ...body, items: body.items.map((item, index) => ({ ...item,
      lastLoginAtUtc: item.username.includes('burak') ? null : new Date(Date.UTC(2026, 11, 29 - index % 3, 6 + index, 7 * index)).toISOString() })) } });
  });
}

const children = [];
let browser;
(async () => {
  try {
    children.push(spawn('dotnet', [dll, '--urls', 'http://127.0.0.1:5501'], { cwd: backend, env, windowsHide: true, stdio: 'ignore' }));
    children.push(spawn('dotnet', [path.join(portal, 'bin/Release/net10.0/BeRdp.AdminConsole.dll'), '--urls', 'http://127.0.0.1:5517'],
      { cwd: portal, env: { ...env, AdminConsole__BackendBaseUrl: 'http://127.0.0.1:5501' }, windowsHide: true, stdio: 'ignore' }));
    await Promise.all([ready('http://127.0.0.1:5501/health'), ready('http://127.0.0.1:5517/health')]);
    await seed((await api('/login', null, 'POST', { username: 'admin', password })).token);
    fs.mkdirSync(output, { recursive: true });
    browser = await playwright.chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE || undefined });
    await Promise.all(['light', 'dark'].map(async theme => {
      const context = await browser.newContext({ viewport: { width: 1200, height: 750 }, deviceScaleFactor: 2, colorScheme: theme,
        locale: 'tr-TR', timezoneId: 'Europe/Istanbul' });
      await simulateDomain(context);
      const page = await context.newPage();
      const errors = [];
      page.on('pageerror', error => errors.push(error.message));
      const shoot = name => page.screenshot({ path: path.join(output, `${name}${theme === 'dark' ? '-dark' : ''}.png`) });
      await page.goto('http://127.0.0.1:5517');
      await page.locator('#windowsLoginButton').waitFor();
      await shoot('login');
      if (theme === 'light') {
        await page.setViewportSize({ width: 390, height: 844 });
        await shoot('login-mobile');
        await page.setViewportSize({ width: 1200, height: 750 });
      }
      await page.locator('#usernameInput').fill('admin');
      await page.locator('#passwordInput').fill(password);
      await page.locator('#loginForm button[type=submit]').click();
      await page.locator('#machineList').getByText('CAD-01', { exact: true }).waitFor();
      await shoot('machines');
      await page.locator('#machineList tr').filter({ hasText: 'MUH-PC01' }).getByRole('button').click();
      await page.locator('#accessSearch').fill('mu');
      await page.locator('#accessResults').getByText('rdp-muhendislik', { exact: true }).waitFor();
      await shoot('machine-form');
      await page.locator('#machineDialog [data-close]').click();
      await page.locator('[data-page=users]').click();
      await page.locator('#userList').getByText('Ayşe Yılmaz').waitFor();
      await page.locator('#adminGroupList li').first().waitFor();
      await shoot('users');
      await page.locator('[data-page=settings]').click();
      await page.locator('#directoryStatus').getByText(domain).waitFor();
      await shoot('settings');
      if (errors.length) throw new Error('Page errors: ' + errors.join('; '));
      await context.close();
    }));
    console.log('SUCCESS: screenshots written to ' + output);
  } finally {
    if (browser) await browser.close();
    for (const child of children) child.kill();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
