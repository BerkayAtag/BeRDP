// Run after Release builds. Requires Playwright; all data lives in a temporary directory.
const { chromium } = require('playwright');
const { spawn, spawnSync } = require('node:child_process');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const os = require('node:os');
const crypto = require('node:crypto');
const root = path.resolve(__dirname, '..');
const temp = fs.mkdtempSync(path.join(os.tmpdir(), 'BeRDP-web-'));
const password = crypto.randomBytes(24).toString('base64');
const env = { ...process.env, ASPNETCORE_ENVIRONMENT: 'Production',
  Storage__DataDirectory: temp, Jwt__Key: crypto.randomBytes(48).toString('base64'),
  Cors__AllowedOrigins__0: 'http://127.0.0.1:5517',
  // Installers up to 1.8.0 added clear-text network origins like this one.
  Cors__AllowedOrigins__1: 'http://server01:5173' };
const backend = path.join(root, 'src/BeRdp.Backend');
const portal = path.join(root, 'src/BeRdp.AdminConsole');
const dll = path.join(backend, 'bin/Release/net10.0/BeRdp.Backend.dll');
const bootstrap = spawnSync('dotnet', [dll, '--bootstrap-admin', 'qa-admin'],
  { cwd: backend, env, input: password + '\n', windowsHide: true });
if (bootstrap.status !== 0) throw new Error('Bootstrap failed: ' + bootstrap.stderr);
const children = [];
let browser;
let passed = 0;
const failures = [];
function check(condition, message) {
  if (condition) passed++; else failures.push(message);
  console.log((condition ? 'PASS ' : 'FAIL ') + message);
}
async function api(route, token, method = 'GET', body, headers = {}) {
  const response = await fetch('http://127.0.0.1:5501' + route, { method,
    headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}), ...headers },
    body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await response.text();
  return { status: response.status, body: text ? JSON.parse(text) : null, headers: response.headers };
}
// The published service behind its TLS proxy: every request arrives from this computer.
async function securityChecks(token) {
  const cors = async origin => (await api('/health', null, 'GET', undefined, { Origin: origin })).headers.get('access-control-allow-origin');
  check(await cors('http://127.0.0.1:5517') === 'http://127.0.0.1:5517' && await cors('http://server01:5173') === null,
    'A clear-text network origin gets no access even when an old configuration lists it');
  const from = (address, name = 'qa-guess') => api('/login', null, 'POST', { username: name, password: 'wrong' }, { 'X-Forwarded-For': address });
  for (let i = 0; i < 5; i++) await from('203.0.113.7');
  const blocked = await from('203.0.113.7');
  check(blocked.status === 429 && (await from('203.0.113.8')).status === 401,
    'Guessing is limited per account and real client address, not per proxy');
  for (let i = 0; i < 4; i++) await from('203.0.113.9', 'qa-spoof');
  await from('198.51.100.1, 203.0.113.9', 'qa-spoof');
  check((await from('198.51.100.2, 203.0.113.9', 'qa-spoof')).status === 429, 'A client cannot pick its own address through a forged header');
  const ntlm = 'Negotiate ' + Buffer.from('NTLMSSP\0\x01\0\0\0').toString('base64');
  const refused = await api('/login/windows', null, 'POST', {}, { Authorization: ntlm });
  check(refused.status === 401 && refused.body?.code === 'kerberos_required' && !refused.headers.get('www-authenticate'),
    'Windows SSO refuses NTLM without starting a handshake');
  // Windows allows tickets of 48,000 bytes; they grow with the number of groups.
  const largeTicket = 'Negotiate ' + Buffer.alloc(48000, 1).toString('base64');
  check((await api('/login/windows', null, 'POST', {}, { Authorization: largeTicket })).body?.code === 'sso_disabled',
    'A Windows ticket is never refused for its size, however many groups someone has');
  check((await api('/login/options')).body?.windowsSso === false, 'The login screen learns that Windows SSO is off on this server');
  const negotiate = '/hubs/assignments/negotiate?negotiateVersion=1';
  check((await api(negotiate + '&access_token=' + token, null, 'POST')).status === 401 && (await api(negotiate, token, 'POST')).status === 200,
    'Session tokens are accepted in the header only, never in an address that proxies write to their logs');
  const health = await api('/health');
  check(!health.headers.get('server') && health.headers.get('x-content-type-options') === 'nosniff', 'Answers do not advertise the server software');
  check((await api('/users', token, 'POST', { username: 'big', displayName: 'x'.repeat(1100000), password })).status === 413, 'Oversized requests are refused');
}
// A console file as a proxy fetches it for a browser that opened the given host name.
const consoleFile = (file, host) => new Promise((resolve, reject) => http.get({ host: '127.0.0.1', port: 5517, path: file, headers: { Host: host } },
  response => { let body = ''; response.on('data', part => { body += part; }).on('end', () => resolve({ headers: response.headers, body })); }).on('error', reject));
let serverLog = '';
async function logged(pattern) {
  for (let i = 0; i < 50 && !pattern.test(serverLog); i++) await new Promise(r => setTimeout(r, 100));
  return pattern.test(serverLog);
}
async function ready(url) {
  for (let i = 0; i < 100; i++) {
    try { if ((await fetch(url)).ok) return; } catch {}
    await new Promise(r => setTimeout(r, 100));
  }
  throw new Error('Server did not become ready: ' + url);
}
(async () => {
  try {
    children.push(spawn('dotnet', [dll, '--urls', 'http://127.0.0.1:5501'], { cwd: backend, env, windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'] }));
    children[0].stdout.on('data', part => { serverLog += part; });
    children.push(spawn('dotnet', [path.join(portal, 'bin/Release/net10.0/BeRdp.AdminConsole.dll'), '--urls', 'http://127.0.0.1:5517'],
      { cwd: portal, env: { ...env, AdminConsole__BackendBaseUrl: 'http://127.0.0.1:5501' }, windowsHide: true, stdio: 'ignore' }));
    await Promise.all([ready('http://127.0.0.1:5501/health'), ready('http://127.0.0.1:5517/health')]);
    check((await api('/admin/users')).status === 401, 'Anonymous administration is rejected');
    check((await api('/login', null, 'POST', { username: 'admin', password: 'Admin123!' })).status === 401, 'No default admin login exists');
    const login = await api('/login', null, 'POST', { username: 'qa-admin', password });
    check(login.status === 200 && login.body.isAdmin, 'Explicit bootstrap login works');
    const token = login.body.token;
    check((await api('/machines', token)).body.length === 0, 'Fresh installation contains no demo machines');
    const user = await api('/users', token, 'POST', { username: 'qa-member', displayName: 'Example Operator', password });
    check(user.status === 200 || user.status === 201, 'Administrator creates a local user');
    await api('/users', token, 'POST', { username: 'qa-second', displayName: 'Ömer Çağrı IŞIK', password });
    const finds = async text => (await api('/admin/users?search=' + encodeURIComponent(text), token)).body.items.map(x => x.username).join() === 'qa-second';
    check(await finds('ömer çağrı') && await finds('ışık') && await finds('omer cagri isik'),
      'A person is found by a Turkish name in small letters, with or without the Turkish characters');
    const memberLogin = await api('/login', null, 'POST', { username: 'qa-member', password });
    const member = memberLogin.body.token;
    check((await api('/admin/users', member)).status === 403, 'Member cannot enumerate administrator data');
    const data = { name: 'Engineering Desktop', address: '192.0.2.10', rdpPort: 3389, entitledUserIds: [user.body.id] };
    const machine = await api('/machines', token, 'POST', data);
    check(machine.status === 200 || machine.status === 201, 'Administrator creates an entitled machine');
    check((await api('/machines/' + machine.body.id, member)).status === 200, 'Assigned member can refresh launch authorization');
    await api('/machines/' + machine.body.id, token, 'PUT', { ...data, entitledUserIds: [] });
    check((await api('/machines/' + machine.body.id, member)).status === 404, 'Revoked assignment blocks next native launch lookup');
    check((await api('/users/' + login.body.userId + '/role', token, 'PUT', { isAdmin: false, canAccessAdminConsole: false })).status === 400, 'Last local administrator is protected');
    await api('/machines/' + machine.body.id + '/browser-session', member, 'POST');
    check(await logged(/qa-member from \S+: POST \/machines\/\S+\/browser-session -> 403/), 'The audit trail names the account, which only one person has, and not the display name');
    await securityChecks(token);
    // Documentation screenshots come from Screenshots.Web.cjs; smoke captures stay in the temp folder.
    const screenshotDir = path.join(temp, 'screenshots'); fs.mkdirSync(screenshotDir, { recursive: true });
    browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE || undefined });
    const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    // Content that the security policy blocks is reported here as well.
    page.on('console', message => { if (message.type() === 'error') errors.push(message.text()); });
    const policy = (await page.goto('http://127.0.0.1:5517')).headers()['content-security-policy'] ?? '';
    check(!/unsafe|\*|https?:(?!\/\/127\.0\.0\.1:5501)/.test(policy) && policy.includes("connect-src http://127.0.0.1:5501;"),
      'The console may only talk to its own server and run its own files');
    const published = await Promise.all(['/config.js', '/'].map(file => consoleFile(file, 'berdp.example.test')));
    check(published[0].body.includes('backendBaseUrl: "/api"') && published[1].headers['content-security-policy'].includes("connect-src 'self';"),
      'Behind the documented proxy the console finds the API without any configuration');
    const files = await Promise.all(['/', '/js/app.js', '/css/site.css'].map(file => fetch('http://127.0.0.1:5517' + file)));
    check(files.every(file => file.headers.get('cache-control') === 'no-cache' && !file.headers.get('server')),
      'Browsers pick up a new console version at once');
    await page.screenshot({ path: path.join(screenshotDir, 'login.png'), fullPage: true });
    check(!await page.locator('#windowsLoginButton').isVisible(), 'Windows sign-in is not offered where the server cannot do it');
    await page.locator('#usernameInput').fill('qa-admin');
    await page.locator('#passwordInput').fill(password);
    await page.locator('#loginForm button[type=submit]').click();
    const row = page.locator('#machineList tr').filter({ hasText: 'Engineering Desktop' });
    await row.waitFor();
    await page.locator('#addMachineButton').click();
    await page.locator('#machineAddress').fill('192.0.2.11');
    await page.locator('#accessSearch').fill('operator');
    await page.locator('#accessResults').getByRole('button', { name: 'Ekle' }).click();
    await page.screenshot({ path: path.join(screenshotDir, 'machine-form.png') });
    await page.locator('#saveMachineButton').click();
    const added = page.locator('#machineList tr').filter({ hasText: '192.0.2.11' });
    await added.filter({ hasText: 'Example Operator' }).waitFor();
    check((await api('/machines', member)).body.length === 1, 'A machine added in the console is assigned to the chosen person');
    await page.screenshot({ path: path.join(screenshotDir, 'machines.png'), fullPage: true });
    await added.getByRole('button', { name: 'Düzenle' }).click();
    await page.locator('#deleteMachineButton').click();
    await page.locator('#confirmButton').click();
    await added.waitFor({ state: 'detached' });
    check((await api('/machines', member)).body.length === 0, 'A machine deleted in the console is gone for its users');
    await page.locator('[data-page=users]').click();
    await page.locator('#userList tr').filter({ hasText: 'Example Operator' }).locator('select').selectOption('viewer');
    await page.locator('#confirmButton').click();
    await page.locator('#notice').filter({ hasText: 'Example Operator' }).waitFor();
    check((await api('/login', null, 'POST', { username: 'qa-member', password })).body.canAccessAdminConsole, 'A permission chosen in the console takes effect');
    await page.screenshot({ path: path.join(screenshotDir, 'users.png'), fullPage: true });
    await page.locator('[data-page=settings]').click();
    await page.locator('#directoryDomain').waitFor();
    check(!(await page.locator('#clientCommand').textContent()).includes('127.0.0.1'), 'The installation command never points other computers at themselves');
    await page.screenshot({ path: path.join(screenshotDir, 'settings.png'), fullPage: true });
    check(errors.length === 0, 'The console works under its security policy without errors' + errors.map(error => '\n    ' + error).join(''));
    for (const [name, open] of Object.entries({ machines: '[data-page=machines]', users: '[data-page=users]', settings: '[data-page=settings]', login: '#logoutButton' })) {
      await page.setViewportSize({ width: 390, height: 844 });
      await page.locator(open).click();
      await page.screenshot({ path: path.join(screenshotDir, name + '-mobile.png'), fullPage: true });
      check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `The ${name} screen fits a phone`);
    }
    const mock = await browser.newPage({ bypassCSP: true, viewport: { width: 1440, height: 1000 } });
    // As installed: the server is behind an HTTPS address with a path. No request leaves this computer.
    await mock.route('**/config.js', route => route.fulfill({ contentType: 'text/javascript',
      body: 'window.__APP_CONFIG__ = { backendBaseUrl: "https://berdp.example.test/api" };' }));
    await mock.route('https://berdp.example.test/**', route => route.abort());
    await mock.goto('http://127.0.0.1:5517');
    await mock.addScriptTag({ path: path.join(__dirname, 'AdminConsole.Regression.js') });
    const regression = await mock.evaluate(() => window.runBeRdpAdminRegression());
    regression.results.forEach(result => console.log('  ' + result));
    failures.push(...regression.failed.map(name => 'Console: ' + name));
    if (failures.length) throw new Error(`${failures.length} checks failed:\n  - ` + failures.join('\n  - '));
    console.log(`SUCCESS: ${passed} live checks, ${regression.passed} console checks.`);
  } finally {
    if (browser) await browser.close();
    for (const child of children) child.kill();
    // Temporary DB stays outside the release tree; no fixture enters published installers.
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
