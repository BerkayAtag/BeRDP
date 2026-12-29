"use strict";

const backend = new URL(window.__APP_CONFIG__?.backendBaseUrl ?? "/api", window.location.href);
const backendBaseUrl = backend.href.replace(/\/$/, "");
const REQUEST_LIMIT = 30000;
const REFRESH_INTERVAL = 30000;
const SEARCH_DELAY = 250;
const PAGE_SIZE = 100;
const MAX_PAGE_SIZE = 500;
const DEFAULT_RDP_PORT = 3389;
const ROLES = {
  user: { name: "Kullanıcı", meaning: "Makinelerine bağlanır, konsola giremez.", rights: { isAdmin: false, canAccessAdminConsole: false } },
  viewer: { name: "Görüntüleyici", meaning: "Konsolda makineleri görür, bir şey değiştiremez.", rights: { isAdmin: false, canAccessAdminConsole: true } },
  admin: { name: "Yönetici", meaning: "Makineleri, kullanıcıları ve ayarları değiştirebilir.", rights: { isAdmin: true, canAccessAdminConsole: true } }
};

/** Every element that has an ID, by that ID. */
const ui = Object.fromEntries(Array.from(document.querySelectorAll("[id]"), element => [element.id, element]));

/** The signed-in person: { token, account, isAdmin }. Every sign-in makes a new object, so late answers can be recognized. */
let session = null;
let signingIn = false;
let currentPage = "machines";
let refreshTimer;
let directory = { enabled: false };

// ---------------------------------------------------------------------------------------------- Page elements

/** Text always stays text here, so that a name from the server can never become markup. */
function element(tag, properties = {}, ...children) {
  const created = Object.assign(document.createElement(tag), properties);
  created.append(...children.filter(Boolean));
  return created;
}

/** The label is what a screen reader says instead of a text that repeats in every row. */
function button(text, label, onclick, className = "") {
  return element("button", { type: "button", ariaLabel: label, onclick, className }, text);
}

/** Runs the action shortly after the last keystroke, or at once on Enter. */
function onSearch(input, action) {
  let timer;
  input.addEventListener("input", () => {
    clearTimeout(timer);
    timer = setTimeout(action, SEARCH_DELAY);
  });
  input.addEventListener("keydown", event => {
    if (event.key !== "Enter") return;
    event.preventDefault();
    clearTimeout(timer);
    action();
  });
}

function confirmAction(question, answer) {
  ui.confirmText.textContent = question;
  ui.confirmButton.textContent = answer;
  ui.confirmDialog.returnValue = "";
  ui.confirmDialog.showModal();
  return new Promise(resolve => ui.confirmDialog.addEventListener("close",
    () => resolve(ui.confirmDialog.returnValue === "yes"), { once: true }));
}

/** Runs an action and shows what went wrong with it. */
async function run(action, errorArea = ui.error) {
  ui.notice.textContent = "";
  errorArea.textContent = "";
  try {
    await action();
    return true;
  } catch (error) {
    if (!(error instanceof SessionEnded)) errorArea.textContent = error.message;
    return false;
  }
}

// ---------------------------------------------------------------------------------------------- Requests

/** The person signed out or someone else signed in; the answer no longer belongs on the page. */
class SessionEnded extends Error {}

const isLocalBackend = ["localhost", "127.0.0.1", "[::1]"].includes(backend.hostname);

async function request(path, { method = "GET", body, credentials = "omit" } = {}) {
  if (backend.protocol !== "https:" && !isLocalBackend) {
    throw new Error("Konsol sunucuya yalnız HTTPS ile bağlanır. Sunucudaki konsol ayarında adresi düzeltin.");
  }
  const current = session;
  const headers = { "Content-Type": "application/json" };
  if (current) headers.Authorization = `Bearer ${current.token}`;

  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), REQUEST_LIMIT);
  let response;
  let content = null;
  try {
    response = await fetch(backendBaseUrl + path, { method, headers, credentials, redirect: "error", signal: controller.signal,
      body: body === undefined ? undefined : JSON.stringify(body) });
    if (response.status !== 204 && response.headers.get("Content-Type")?.includes("json")) content = await response.json();
  } catch {
    if (current !== session) throw new SessionEnded();
    throw new Error(controller.signal.aborted
      ? "Sunucu 30 saniye içinde yanıt vermedi. Biraz sonra yeniden deneyin."
      : "Sunucuya ulaşılamıyor. Ağ bağlantınızı kontrol edip yeniden deneyin.");
  } finally {
    clearTimeout(timer);
  }

  if (current !== session) throw new SessionEnded();
  if (response.ok) return content;
  if (current && (response.status === 401 || content?.code === "admin_required")) {
    signOut(content?.message ?? "Oturumunuz sona erdi. Yeniden giriş yapın.");
    throw new SessionEnded();
  }
  throw new Error(content?.message ?? (response.status === 404
    ? "Kayıt bulunamadı; bu sırada silinmiş olabilir. Sayfayı yeniden açın."
    : `Sunucu isteği kabul etmedi (HTTP ${response.status}).`));
}

const query = values => new URLSearchParams(values).toString();

// ---------------------------------------------------------------------------------------------- Sign-in

async function loadLoginOptions() {
  let windowsSso = false;
  try {
    windowsSso = (await request("/login/options")).windowsSso;
  } catch { /* The password form works without this answer. */ }
  ui.windowsLogin.hidden = !windowsSso;
  ui.ssoStatus.textContent = windowsSso
    ? "Windows hesabıyla giriş (SSO) açık: domain kullanıcıları parola yazmadan girer."
    : "Windows hesabıyla giriş (SSO) kapalı. Domain kullanıcılarına izin verilmişse ve bu sunucu domaine üyeyse kendiliğinden açılır.";
}

function showLoginMessage(text, isError = true) {
  ui.loginMessage.textContent = text;
  ui.loginMessage.classList.toggle("error", isError);
}

async function signIn(withWindows) {
  if (signingIn) return;
  signingIn = true;
  ui.loginButton.disabled = ui.windowsLoginButton.disabled = true;
  showLoginMessage("");
  try {
    const account = await (withWindows
      ? request("/login/windows", { method: "POST", credentials: "include" })
      : request("/login", { method: "POST", body: { username: ui.usernameInput.value.trim(), password: ui.passwordInput.value } }));
    if (!account.canAccessAdminConsole) {
      throw new Error("Bu hesabın konsol yetkisi yok. Makinelerinize BeRDP masaüstü uygulamasıyla bağlanın.");
    }
    startSession(account);
  } catch (error) {
    if (!(error instanceof SessionEnded)) showLoginMessage(error.message);
  } finally {
    ui.passwordInput.value = "";
    ui.loginButton.disabled = ui.windowsLoginButton.disabled = false;
    signingIn = false;
  }
}

function startSession(account) {
  session = { token: account.token, account, isAdmin: account.consoleRole === "Admin" };
  ui.accountName.textContent = account.displayName;
  ui.navigation.hidden = ui.addMachineButton.hidden = !session.isAdmin;
  ui.passwordForm.hidden = account.isActiveDirectoryUser;
  ui.loginView.hidden = true;
  ui.dashboardView.hidden = false;
  openPage("machines");
  refreshTimer = setInterval(refreshMachines, REFRESH_INTERVAL);
}

/** Also removes everything about the person and the machines from the page. */
function signOut(message = "", isError = true) {
  session = null;
  clearInterval(refreshTimer);
  directory = { enabled: false };
  document.querySelectorAll("dialog[open]").forEach(dialog => dialog.close());
  document.querySelectorAll("form").forEach(form => form.reset());
  machines.clear();
  users.clear();
  clearMachineForm();
  directoryPicker.clear();
  ui.adminGroupList.replaceChildren();
  ui.accountName.textContent = ui.notice.textContent = ui.error.textContent = "";
  ui.dashboardView.hidden = true;
  ui.loginView.hidden = false;
  showLoginMessage(message, isError);
  loadLoginOptions();
  ui.usernameInput.focus();
}

// ---------------------------------------------------------------------------------------------- Pages and lists

const pages = {
  machines: async () => {
    if (session.isAdmin) await loadDirectory();
    await machines.load();
  },
  users: () => Promise.all([users.load(), loadAdminGroups()]),
  settings: () => Promise.all([loadDirectory(), loadLoginOptions()])
};

function openPage(name) {
  currentPage = name;
  for (const page of Object.keys(pages)) ui[`page-${page}`].hidden = page !== name;
  for (const link of ui.navigation.children) link.ariaCurrent = link.dataset.page === name ? "page" : null;
  return run(pages[name]);
}

/** The first `size` records of a list. The server hands out at most MAX_PAGE_SIZE of them at a time. */
async function readFromStart(find, text, size) {
  const pageSize = Math.min(size, MAX_PAGE_SIZE);
  const pages = await Promise.all(Array.from({ length: size / pageSize }, (_, index) => find(text, index + 1, pageSize)));
  return { items: pages.flatMap(page => page.items), totalCount: pages[0].totalCount };
}

/** A searchable list that grows on demand. It is always read from the start, so rows never repeat or go missing. */
function createList({ rows, count, empty, more, search, find, row, emptyText }) {
  let size = PAGE_SIZE;
  let turn = 0;
  let shown = null;
  const list = {
    async load() {
      const current = ++turn;
      const { items, totalCount } = await readFromStart(find, search.value.trim(), size);
      if (current !== turn) return;
      more.hidden = totalCount === undefined ? items.length < size : items.length >= totalCount;
      count.textContent = totalCount ?? (more.hidden ? items.length : `${items.length}+`);
      empty.hidden = items.length > 0;
      empty.textContent = search.value.trim() ? "Aramanızla eşleşen kayıt bulunamadı." : emptyText();
      // An unchanged list stays as it is: the periodic refresh must not disturb what someone is doing in it.
      const content = JSON.stringify(items);
      if (content === shown) return;
      shown = content;
      const focused = rows.contains(document.activeElement) ? document.activeElement.closest("tr").dataset.id : null;
      rows.replaceChildren(...items.map(item => {
        const created = row(item);
        created.dataset.id = item.id;
        return created;
      }));
      if (focused) [...rows.children].find(x => x.dataset.id === focused)?.querySelector("button")?.focus();
    },
    clear() {
      turn++;
      size = PAGE_SIZE;
      shown = null;
      rows.replaceChildren();
      search.value = count.textContent = empty.textContent = "";
      more.hidden = true;
    }
  };
  onSearch(search, () => session && run(list.load));
  more.addEventListener("click", () => {
    size += size < MAX_PAGE_SIZE ? PAGE_SIZE : MAX_PAGE_SIZE;
    run(list.load);
  });
  return list;
}

// ---------------------------------------------------------------------------------------------- Machines

const machines = createList({
  rows: ui.machineList, count: ui.machineCount, empty: ui.machineEmpty, more: ui.moreMachinesButton, search: ui.machineSearch,
  find: async (search, page, pageSize) => session.isAdmin
    ? request(`/admin/machines?${query({ page, pageSize, search })}`)
    : { items: await request(`/machines?${query({ skip: (page - 1) * pageSize, take: pageSize, assignedOnly: false, search })}`) },
  row: machineRow,
  emptyText: () => !session.isAdmin ? "Henüz makine yok."
    : directory.enabled ? "Henüz makine yok. “Makine ekle” ile başlayın."
    : "Henüz makine yok. Domain kullanıcıları için önce Ayarlar'da Active Directory'yi açın, sonra “Makine ekle” ile başlayın."
});

function machineRow(machine) {
  const port = machine.rdpPort === DEFAULT_RDP_PORT ? "" : `:${machine.rdpPort}`;
  const people = [...machine.assignedAdGroups ?? [], ...machine.assignedUserDisplayNames ?? []];
  const names = people.slice(0, 3).map(name => name.split("\\").at(-1)).join(", ");
  const connect = machine.canOpenInBrowser &&
    button("Tarayıcıda aç", `${machine.name} makinesini tarayıcıda aç`, () => openInBrowser(machine.id, connect));
  return element("tr", {},
    element("td", {}, element("strong", {}, machine.name), element("span", { className: "hint" }, (machine.rdpHostName ?? machine.ipAddress) + port)),
    element("td", { title: people.join("\n") }, people.length === 0 ? element("span", { className: "hint" }, "Kimse")
      : people.length > 3 ? `${names} ve ${people.length - 3} kişi/grup daha` : names),
    element("td", {}, element("span", { className: machine.isOnline ? "status online" : "status",
      title: "BeRDP sunucusunun gördüğü durum. Kullanıcının ağından erişim farklı olabilir." }, machine.isOnline ? "Erişilebilir" : "Erişilemiyor")),
    element("td", { className: "row-actions" }, connect,
      session.isAdmin && button("Düzenle", `${machine.name} makinesini düzenle`, () => run(() => editMachine(machine.id)))));
}

let connectionLost = false;

/** Keeps the reachability up to date without disturbing whoever is using the page. */
async function refreshMachines() {
  if (currentPage !== "machines" || document.hidden || document.querySelector("dialog[open]")) return;
  try {
    await machines.load();
    if (connectionLost) ui.error.textContent = "";
    connectionLost = false;
  } catch (error) {
    if (error instanceof SessionEnded) return;
    ui.error.textContent = error.message;
    connectionLost = true;
  }
}

async function openInBrowser(machineId, connect) {
  // Browsers allow a new page only while the click is being handled, so it opens before the server has answered.
  const page = window.open("about:blank", "_blank");
  connect.disabled = true;
  await run(async () => {
    if (!page) throw new Error("Tarayıcı yeni sayfayı engelledi. Bu site için açılır pencerelere izin verin.");
    page.opener = null;
    try {
      const { launchUrl } = await request(`/machines/${machineId}/browser-session`, { method: "POST" });
      if (!launchUrl.startsWith("https://")) throw new Error("Tarayıcı bağlantısının adresi HTTPS değil. Sunucu ayarını düzeltin.");
      page.location.replace(launchUrl);
    } catch (error) {
      page.close();
      throw error;
    }
  });
  connect.disabled = false;
}

/** The machine in the form, or null for a new one, and everyone who may connect to it. */
let editedMachine = null;
const access = new Map();

function clearMachineForm() {
  editedMachine = null;
  ui.machineForm.reset();
  access.clear();
  accessPicker.clear();
  ui.machineAccess.replaceChildren();
  ui.machineError.textContent = "";
}

function openMachineForm(machine = null) {
  clearMachineForm();
  editedMachine = machine;
  ui.machineTitle.textContent = machine?.name ?? "Makine ekle";
  if (machine) {
    ui.machineAddress.value = machine.rdpHostName ?? machine.ipAddress;
    ui.machineName.value = machine.name;
    ui.machinePort.value = machine.rdpPort;
    const people = machine.entitledUsers.map(user => knownPerson({ ...user, id: user.userId }));
    for (const entry of [...machine.entitledAdGroups.map(directoryGroup), ...people]) access.set(entry.key, entry);
    showAccess();
  }
  // A name or a port that was chosen by hand should not be overlooked.
  const usualName = (machine?.rdpHostName?.split(".")[0] ?? machine?.ipAddress ?? "").toUpperCase();
  ui.machineOptions.open = !!machine && (machine.rdpPort !== DEFAULT_RDP_PORT || machine.name.toUpperCase() !== usualName);
  ui.deleteMachineButton.hidden = !machine;
  showAddressHint();
  ui.machineDialog.showModal();
}

async function editMachine(id) {
  openMachineForm(await request(`/admin/machines/${id}`));
}

function showAddressHint() {
  ui.machineAddressHint.hidden = !/^\s*(\d+\.){3}\d+\s*$|:/.test(ui.machineAddress.value);
}

function showAccess() {
  ui.machineAccess.replaceChildren(...Array.from(access.values(), entry => element("li", { title: entry.detail }, entry.name,
    button("×", `${entry.name} erişimini kaldır`, () => {
      access.delete(entry.key);
      showAccess();
      accessPicker.show();
    }))));
}

function saveMachine() {
  return run(async () => {
    // People picked from the directory become BeRDP users only now, so leaving the form changes nothing.
    for (const entry of access.values()) {
      if (entry.account) entry.id ??= (await addDirectoryUser(entry.account)).id;
    }
    const entries = [...access.values()];
    const saved = await request(editedMachine ? `/machines/${editedMachine.id}` : "/machines", {
      method: editedMachine ? "PUT" : "POST",
      body: {
        address: ui.machineAddress.value.trim(),
        name: ui.machineName.value.trim() || null,
        rdpPort: Number(ui.machinePort.value),
        entitledUserIds: entries.filter(x => x.id).map(x => x.id),
        entitledAdGroups: entries.filter(x => x.group).map(x => x.group)
      }
    });
    ui.machineDialog.close();
    await machines.load();
    ui.notice.textContent = `${saved.name ?? editedMachine.name} kaydedildi.`;
  }, ui.machineError);
}

async function deleteMachine() {
  const { id, name } = editedMachine;
  if (!await confirmAction(`${name} silinsin mi? Kimse bu makineye BeRDP ile bağlanamaz.`, "Sil")) return;
  await run(async () => {
    await request(`/machines/${id}`, { method: "DELETE" });
    ui.machineDialog.close();
    await machines.load();
    ui.notice.textContent = `${name} silindi.`;
  }, ui.machineError);
}

// ---------------------------------------------------------------------------------------------- Finding people and groups

// The key is the same for a person that BeRDP knows and for the directory account behind it.
const knownPerson = ({ id, username, displayName }) => ({ key: username.toLowerCase(), name: displayName, detail: username, id });
const directoryPerson = account => {
  const username = `${account.domainName}\\${account.samAccountName}`;
  return { key: username.toLowerCase(), name: account.displayName, detail: username, account };
};
const directoryGroup = ({ groupName, domainName }) => {
  const name = domainName ? `${domainName}\\${groupName}` : groupName;
  return { key: `group ${name}`.toLowerCase(), name: groupName, detail: `${name} (grup)`, group: { groupName, domainName } };
};

const findKnownPeople = async search => (await request(`/users?${query({ search, skip: 0, take: 20 })}`)).map(knownPerson);
const findDirectoryPeople = async search => (await request(`/ad/users?${query({ query: search, limit: 20 })}`)).map(directoryPerson);
const findDirectoryGroups = async search => (await request(`/ad/groups?${query({ query: search, limit: 20 })}`)).map(directoryGroup);
const addDirectoryUser = ({ samAccountName, displayName, domainName, userPrincipalName, sid }) =>
  request("/users/ad", { method: "POST", body: { samAccountName, displayName, domainName, userPrincipalName, sid, isAdmin: false } });

/** A search field whose results are added one by one. */
function createPicker({ input, hint, results, sources, isAdded, add }) {
  let turn = 0;
  let entries = [];
  const picker = {
    show() {
      results.replaceChildren(...entries.map(entry => element("li", {},
        element("div", {}, element("strong", {}, entry.name), element("span", { className: "hint" }, entry.detail)),
        isAdded(entry) ? element("span", { className: "hint" }, "Eklendi") : button("Ekle", `${entry.name} ekle`, () => add(entry)))));
    },
    async search() {
      const text = input.value.trim();
      const current = ++turn;
      entries = [];
      if (text.length >= 2) {
        hint.textContent = "Aranıyor…";
        const answers = await Promise.allSettled(sources().map(find => find(text)));
        if (current !== turn) return;
        for (const entry of answers.flatMap(x => x.value ?? [])) {
          if (!entries.some(x => x.key === entry.key)) entries.push(entry);
        }
        hint.textContent = answers.find(x => x.reason)?.reason.message ?? (entries.length ? "" : "Eşleşen kişi veya grup bulunamadı.");
      } else {
        hint.textContent = "";
      }
      picker.show();
    },
    clear() {
      turn++;
      entries = [];
      input.value = hint.textContent = "";
      results.replaceChildren();
    }
  };
  onSearch(input, picker.search);
  return picker;
}

const accessPicker = createPicker({
  input: ui.accessSearch, hint: ui.accessHint, results: ui.accessResults,
  sources: () => directory.enabled ? [findKnownPeople, findDirectoryPeople, findDirectoryGroups] : [findKnownPeople],
  isAdded: entry => access.has(entry.key),
  add(entry) {
    access.set(entry.key, entry);
    showAccess();
    accessPicker.show();
    ui.accessSearch.focus();
  }
});

// ---------------------------------------------------------------------------------------------- Users

const users = createList({
  rows: ui.userList, count: ui.userCount, empty: ui.userEmpty, more: ui.moreUsersButton, search: ui.userSearch,
  find: (search, page, pageSize) => request(`/admin/users?${query({ page, pageSize, search })}`),
  row: userRow,
  emptyText: () => ""
});

function userRow(user) {
  const role = user.isAdmin ? "admin" : user.canAccessAdminConsole ? "viewer" : "user";
  const isSelf = user.id === session.account.userId;
  const choice = element("select", { ariaLabel: `${user.displayName} yetkisi`, disabled: isSelf },
    ...Object.entries(ROLES).map(([value, { name }]) => element("option", { value, selected: value === role }, name)));
  choice.addEventListener("change", async () => {
    if (!await changeRole(user, ROLES[choice.value])) choice.value = role;
  });
  return element("tr", {},
    element("td", {}, element("strong", {}, user.displayName),
      element("span", { className: "hint" }, user.isActiveDirectoryUser ? user.username : `${user.username} (yerel hesap)`)),
    element("td", {}, user.lastLoginAtUtc
      ? new Date(user.lastLoginAtUtc).toLocaleString("tr-TR", { dateStyle: "short", timeStyle: "short" })
      : element("span", { className: "hint" }, "Henüz girmedi")),
    element("td", {}, choice),
    element("td", { className: "row-actions" }, isSelf
      ? element("span", { className: "hint" }, "Siz")
      : button("Sil", `${user.displayName} kullanıcısını sil`, () => deleteUser(user), "danger")));
}

async function changeRole(user, role) {
  return await confirmAction(`${user.displayName} için yetki “${role.name}” olsun mu? ${role.meaning}`, "Değiştir") && run(async () => {
    await request(`/users/${user.id}/role`, { method: "PUT", body: role.rights });
    await users.load();
    ui.notice.textContent = `${user.displayName} artık ${role.name.toLocaleLowerCase("tr")}.`;
  });
}

async function deleteUser(user) {
  if (!await confirmAction(`${user.displayName} silinsin mi? Kişiye verilen makineler de kaldırılır.`, "Sil")) return;
  await run(async () => {
    await request(`/users/${user.id}`, { method: "DELETE" });
    await users.load();
    ui.notice.textContent = `${user.displayName} silindi.`;
  });
}

/** One window for both: adding people as users, or adding groups whose members are administrators. */
let addingGroups = false;
const added = new Set();

const directoryPicker = createPicker({
  input: ui.directorySearch, hint: ui.directoryHint, results: ui.directoryResults,
  sources: () => [addingGroups ? findDirectoryGroups : findDirectoryPeople],
  isAdded: entry => added.has(entry.key),
  add: entry => run(async () => {
    if (entry.group) {
      await request("/admin/access-groups", { method: "POST", body: entry.group });
      await loadAdminGroups();
    } else {
      await addDirectoryUser(entry.account);
      await users.load();
    }
    added.add(entry.key);
    directoryPicker.show();
  }, ui.userError)
});

function openUserDialog(forGroups) {
  addingGroups = forGroups;
  added.clear();
  directoryPicker.clear();
  ui.localUserForm.reset();
  ui.userError.textContent = "";
  ui.userTitle.textContent = forGroups ? "Yönetici grubu ekle" : "Kullanıcı ekle";
  ui.directorySearch.placeholder = ui.directorySearch.ariaLabel = forGroups ? "Grup adı yazın" : "Kişinin adını yazın";
  ui.directoryPicker.hidden = !directory.enabled;
  ui.localUser.hidden = forGroups;
  ui.localUser.open = !directory.enabled;
  ui.userDialog.showModal();
}

function createLocalUser() {
  return run(async () => {
    const displayName = ui.localName.value.trim();
    try {
      await request("/users", { method: "POST", body: {
        username: ui.localUsername.value.trim(), displayName, password: ui.localPassword.value, isAdmin: ui.localAdmin.checked } });
    } finally {
      ui.localPassword.value = "";
    }
    ui.userDialog.close();
    await users.load();
    ui.notice.textContent = `${displayName} için yerel hesap oluşturuldu.`;
  }, ui.userError);
}

async function loadAdminGroups() {
  ui.adminGroups.hidden = !directory.enabled;
  const groups = await request("/admin/access-groups");
  ui.adminGroupList.replaceChildren(...groups.map(group => {
    const { name, detail } = directoryGroup(group);
    return element("li", { title: detail }, element("strong", {}, name), button("Kaldır", `${name} grubunu kaldır`, () => removeAdminGroup(group.id, name), "danger"));
  }));
}

async function removeAdminGroup(id, name) {
  if (!await confirmAction(`${name} grubunun yönetici yetkisi kaldırılsın mı?`, "Kaldır")) return;
  await run(async () => {
    await request(`/admin/access-groups/${id}`, { method: "DELETE" });
    await loadAdminGroups();
  });
}

// ---------------------------------------------------------------------------------------------- Settings

async function loadDirectory() {
  showDirectory(await request("/ad/config"));
}

function showDirectory(settings) {
  directory = settings;
  const passwordLost = settings.enabled && !settings.useMachineCredentials && !settings.hasBindPassword;
  ui.directoryStatus.textContent = !settings.enabled ? "Kapalı: yalnız yerel hesaplar girebilir."
    : passwordLost ? "Domain hesapları şu anda giremiyor: bağlantı parolası bu sunucuda okunamıyor. Yeniden yazıp kaydedin."
    : settings.isDetected ? `${settings.domainName} kullanılıyor. Sunucunun domaini kendiliğinden bulundu.`
    : `${settings.domainName} kullanılıyor.`;
  ui.directoryEnabled.checked = settings.enabled;
  ui.directoryDomain.value = settings.domainName ?? "";
  ui.directoryContainer.value = settings.ldapContainer ?? "";
  ui.directoryServerAccount.checked = settings.useMachineCredentials;
  ui.directoryBindUser.value = settings.bindUsername ?? "";
  ui.directoryBindPassword.value = "";
  ui.directoryBindPassword.placeholder = settings.hasBindPassword ? "Kayıtlı, değiştirmek için yazın" : "";
  if (settings.ldapContainer || (settings.enabled && !settings.useMachineCredentials)) ui.directoryAdvanced.open = true;
  showBindFields();
}

function showBindFields() {
  ui.directoryBind.hidden = ui.directoryServerAccount.checked;
}

const readDirectoryForm = () => ({
  enabled: ui.directoryEnabled.checked,
  domainName: ui.directoryDomain.value.trim(),
  ldapContainer: ui.directoryContainer.value.trim(),
  useMachineCredentials: ui.directoryServerAccount.checked,
  bindUsername: ui.directoryBindUser.value.trim(),
  bindPassword: ui.directoryBindPassword.value || null
});

function saveDirectory() {
  return run(async () => {
    showDirectory(await request("/ad/config", { method: "PUT", body: readDirectoryForm() }));
    await loadLoginOptions();
    ui.notice.textContent = "Active Directory ayarları kaydedildi.";
  });
}

async function testDirectory() {
  ui.testDirectoryButton.disabled = true;
  await run(async () => {
    const { message } = await request("/ad/test", { method: "POST", body: readDirectoryForm() });
    ui.notice.textContent = message;
  });
  ui.testDirectoryButton.disabled = false;
}

function changePassword() {
  return run(async () => {
    const { message } = await request("/account/password", { method: "POST",
      body: { currentPassword: ui.currentPassword.value, newPassword: ui.newPassword.value } });
    signOut(message, false);
  });
}

function showClientSetup() {
  ui.clientDownload.href = `${backendBaseUrl}/download/client-setup`;
  // On the server itself the console uses a local address, which would send other computers to themselves.
  const address = isLocalBackend ? "https://berdp.firma.local/api" : backendBaseUrl;
  ui.clientCommand.textContent = `BeRDP.Client.Setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /BACKENDURL="${address}"`;
}

// ---------------------------------------------------------------------------------------------- Theme

function showTheme() {
  ui.themeButton.title = ui.themeButton.ariaLabel =
    document.documentElement.dataset.theme === "dark" ? "Aydınlık temaya geç" : "Karanlık temaya geç";
}

function toggleTheme() {
  const theme = document.documentElement.dataset.theme === "dark" ? "light" : "dark";
  document.documentElement.dataset.theme = theme;
  showTheme();
  try {
    localStorage.setItem("berdp-admin-theme", theme);
  } catch { /* Storage can be blocked by policy; the theme still applies to this page. */ }
}

// ---------------------------------------------------------------------------------------------- Start

/** Pressing a button again while its action is still running does nothing. */
function onSubmit(form, action) {
  const submit = form.querySelector("[type=submit]");
  form.addEventListener("submit", async event => {
    event.preventDefault();
    if (submit.disabled) return;
    submit.disabled = true;
    await action();
    submit.disabled = false;
  });
}

ui.loginForm.addEventListener("submit", event => {
  event.preventDefault();
  signIn(false);
});
ui.windowsLoginButton.addEventListener("click", () => signIn(true));
ui.logoutButton.addEventListener("click", () => signOut());
ui.themeButton.addEventListener("click", toggleTheme);
for (const link of ui.navigation.children) link.addEventListener("click", () => openPage(link.dataset.page));
for (const close of document.querySelectorAll("[data-close]")) close.addEventListener("click", () => close.closest("dialog").close());
ui.confirmButton.addEventListener("click", () => ui.confirmDialog.close("yes"));

ui.addMachineButton.addEventListener("click", () => openMachineForm());
ui.machineAddress.addEventListener("input", showAddressHint);
ui.deleteMachineButton.addEventListener("click", deleteMachine);
// The browser can point at a wrong value only while the part of the form that holds it is open.
ui.machineForm.addEventListener("invalid", event => event.target.closest("details")?.setAttribute("open", ""), true);
onSubmit(ui.machineForm, saveMachine);

ui.addUserButton.addEventListener("click", () => openUserDialog(false));
ui.addGroupButton.addEventListener("click", () => openUserDialog(true));
onSubmit(ui.localUserForm, createLocalUser);

ui.directoryServerAccount.addEventListener("change", showBindFields);
ui.testDirectoryButton.addEventListener("click", testDirectory);
onSubmit(ui.directoryForm, saveDirectory);
onSubmit(ui.passwordForm, changePassword);

showTheme();
showClientSetup();
loadLoginOptions();
