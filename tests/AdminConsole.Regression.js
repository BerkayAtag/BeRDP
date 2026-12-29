// Runs inside the real console page against a simulated server (see Smoke.Web.cjs). Every check goes through
// what a person sees and does, so the script behind the page can change without changing the checks.
window.runBeRdpAdminRegression = async function () {
  const original = { fetch: window.fetch, open: window.open, setInterval: window.setInterval, setTimeout: window.setTimeout };
  const results = [];
  let calls = [];
  let routes = {};
  let server;
  let refresh = () => {};

  // --- What a person sees and does ---
  const $ = selector => document.querySelector(selector);
  const all = selector => [...document.querySelectorAll(selector)];
  const shown = element => !!element && element.checkVisibility();
  const read = element => (typeof element === "string" ? $(element) : element)?.textContent.trim().replace(/\s+/g, " ") ?? "";
  const press = (root, label) => {
    const button = [...(typeof root === "string" ? $(root) : root).querySelectorAll("button")].find(x => read(x) === label && shown(x));
    if (!button) throw new Error(`no "${label}" button to press`);
    button.click();
  };
  const type = (selector, value) => {
    $(selector).value = value;
    $(selector).dispatchEvent(new Event("input", { bubbles: true }));
  };
  const choose = (element, value) => {
    element.value = value;
    element.dispatchEvent(new Event("change", { bubbles: true }));
  };
  const rowOf = (list, label) => {
    const row = [...$(list).children].find(x => read(x).includes(label));
    if (!row) throw new Error(`no row for "${label}" in ${list}`);
    return row;
  };
  const wait = milliseconds => new Promise(resolve => original.setTimeout.call(window, resolve, milliseconds));
  const until = async (condition, name) => {
    for (let i = 0; i < 200; i++) {
      if (condition()) return;
      await wait(10);
    }
    throw new Error(`timed out waiting for ${name}`);
  };
  const check = (condition, name) => results.push({ passed: !!condition, name });
  const scenario = async (name, steps) => {
    try {
      calls = [];
      routes = {};
      server = freshServer();
      await steps();
    } catch (error) {
      check(false, `${name}: ${error.message}`);
    } finally {
      routes = {};
      if (shown($("#logoutButton"))) await signOut();
    }
  };

  // --- The simulated server ---
  const reply = (status, body) => status === 204 ? new Response(null, { status })
    : new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
  const domainUser = (id, sam, displayName, more = {}) => ({ id, username: `corp.example\\${sam}`, displayName, isActiveDirectoryUser: true,
    isAdmin: false, canAccessAdminConsole: false, consoleRole: "Standard", domainName: "corp.example", lastLoginAtUtc: null, ...more });
  const freshServer = () => ({
    windowsSso: true,
    account: { userId: "u-admin", username: "admin", displayName: "Yerel Yönetici", isActiveDirectoryUser: false, isAdmin: true,
      canAccessAdminConsole: true, consoleRole: "Admin", token: "admin-token" },
    machines: [
      { id: "m-1", name: "<VM & Domain>", rdpHostName: "vm01.corp.example", ipAddress: "192.0.2.10", rdpPort: 3389, isOnline: true,
        canOpenInBrowser: true, users: ["u-ayse"], groups: [{ groupName: "vdi", domainName: "corp.example" }] },
      { id: "m-2", name: "Kasa", rdpHostName: null, ipAddress: "192.0.2.20", rdpPort: 3390, isOnline: false, users: [], groups: [] }],
    users: [
      { id: "u-admin", username: "admin", displayName: "Yerel Yönetici", isActiveDirectoryUser: false, isAdmin: true,
        canAccessAdminConsole: true, consoleRole: "Admin", lastLoginAtUtc: "2026-12-29T15:00:00Z" },
      domainUser("u-ayse", "ayse", "Ayşe Yılmaz"),
      domainUser("u-zeynep", "zeynep", "Zeynep Demir", { canAccessAdminConsole: true })],
    people: [
      { samAccountName: "ayse", displayName: "Ayşe Yılmaz", domainName: "corp.example", userPrincipalName: "ayse@corp.example", sid: "S-1-5-21-1-1-1-1001" },
      { samAccountName: "mehmet", displayName: "Mehmet Kaya", domainName: "corp.example", userPrincipalName: "mehmet@corp.example", sid: "S-1-5-21-1-1-1-1002" }],
    groups: [{ groupName: "finans", domainName: "corp.example" }, { groupName: "vdi", domainName: "corp.example" }],
    adminGroups: [{ id: "g-1", groupName: "vdi-admins", domainName: "corp.example" }],
    directory: { enabled: true, domainName: "corp.example", ldapContainer: null, useMachineCredentials: true, bindUsername: null,
      hasBindPassword: false, isDetected: true }
  });
  const nameOf = id => server.users.find(x => x.id === id)?.displayName;
  const listed = ({ users, groups, ...machine }) => ({ ...machine, assignedUserCount: users.length, assignedAdGroupCount: groups.length,
    assignedUserDisplayNames: users.map(nameOf), assignedAdGroups: groups.map(x => `${x.domainName}\\${x.groupName}`) });
  const matching = (items, query, ...fields) => items.filter(item =>
    fields.some(field => String(item[field] ?? "").toLocaleLowerCase("tr").includes((query ?? "").toLocaleLowerCase("tr"))));
  const page = (items, query) => {
    const size = Math.min(query.get("pageSize"), 500);
    return { items: items.slice((query.get("page") - 1) * size, query.get("page") * size), totalCount: items.length, page: Number(query.get("page")), pageSize: size };
  };
  const answer = ({ method, path, query, body }) => {
    const id = path.split("/").at(-1) === "role" ? path.split("/").at(-2) : path.split("/").at(-1);
    const found = matching(server.machines, query.get("search"), "name", "rdpHostName", "ipAddress").map(listed);
    switch (`${method} ${path.replace(/\/(m|u|g)-[^/]+/, "/*")}`) {
      case "GET /login/options": return [200, { windowsSso: server.windowsSso }];
      case "POST /login": case "POST /login/windows": return [200, server.account];
      case "GET /machines": return [200, found.slice(query.get("skip")).slice(0, query.get("take"))];
      case "GET /admin/machines": return [200, page(found, query)];
      case "GET /admin/machines/*": {
        const { users, groups, ...machine } = server.machines.find(x => x.id === id);
        return [200, { ...machine, entitledAdGroups: groups,
          entitledUsers: users.map(userId => ({ userId, displayName: nameOf(userId), username: server.users.find(x => x.id === userId).username })) }];
      }
      case "POST /machines": case "PUT /machines/*": {
        const machine = server.machines.find(x => x.id === id) ?? { id: `m-${server.machines.length + 1}`, isOnline: true };
        const isAddress = /^[0-9.]+$/.test(body.address);
        Object.assign(machine, { name: body.name || body.address.split(".")[0].toUpperCase(), rdpHostName: isAddress ? null : body.address,
          ipAddress: isAddress ? body.address : "192.0.2.99", rdpPort: body.rdpPort, users: body.entitledUserIds, groups: body.entitledAdGroups });
        if (!server.machines.includes(machine)) server.machines.push(machine);
        return [200, listed(machine)];
      }
      case "DELETE /machines/*": server.machines = server.machines.filter(x => x.id !== id); return [204];
      case "POST /machines/*/browser-session": return [200, { launchUrl: "https://gateway.invalid/guacamole/?data=test-only-ticket" }];
      case "GET /users": return [200, matching(server.users, query.get("search"), "displayName", "username")];
      case "GET /admin/users": return [200, page(matching(server.users, query.get("search"), "displayName", "username"), query)];
      case "POST /users": server.users.push({ id: "u-new", lastLoginAtUtc: null, isActiveDirectoryUser: false, canAccessAdminConsole: body.isAdmin, ...body }); return [201, server.users.at(-1)];
      case "POST /users/ad": {
        const known = server.users.find(x => x.username === `${body.domainName}\\${body.samAccountName}`);
        if (!known) server.users.push(domainUser(`u-${body.samAccountName}`, body.samAccountName, body.displayName));
        return [200, known ?? server.users.at(-1)];
      }
      case "PUT /users/*/role": return [200, Object.assign(server.users.find(x => x.id === id), body)];
      case "DELETE /users/*": server.users = server.users.filter(x => x.id !== id); return [204];
      case "GET /ad/users": return [200, matching(server.people, query.get("query"), "displayName", "samAccountName")];
      case "GET /ad/groups": return [200, matching(server.groups, query.get("query"), "groupName")];
      case "GET /admin/access-groups": return [200, server.adminGroups];
      case "POST /admin/access-groups": server.adminGroups.push({ id: "g-2", ...body }); return [201, server.adminGroups.at(-1)];
      case "DELETE /admin/access-groups/*": server.adminGroups = server.adminGroups.filter(x => x.id !== id); return [204];
      case "GET /ad/config": return [200, server.directory];
      case "PUT /ad/config": Object.assign(server.directory, body, { isDetected: false }); return [200, server.directory];
      case "POST /ad/test": return [200, { message: "Active Directory bağlantısı başarılı." }];
      case "POST /account/password": return [200, { message: "Parola değiştirildi. Yeniden giriş yapın." }];
      default: return [404, { message: `Unexpected request: ${method} ${path}` }];
    }
  };
  window.fetch = async (url, options = {}) => {
    const address = new URL(url, location.href);
    const call = { method: options.method ?? "GET", path: address.pathname.replace(/^\/api/, ""), query: address.searchParams, credentials: options.credentials,
      redirect: options.redirect, authorization: options.headers?.Authorization, body: options.body ? JSON.parse(options.body) : undefined };
    calls.push(call);
    const result = await (routes[`${call.method} ${call.path}`] ?? answer)(call, options);
    return result instanceof Response ? result : reply(...result);
  };
  const sent = (method, path) => calls.filter(call => call.method === method && call.path === path);
  // Answers a request only when the returned function is called.
  const hold = route => {
    let release;
    const later = new Promise(resolve => { release = resolve; });
    routes[route] = () => later;
    return (...result) => { delete routes[route]; release(result); };
  };

  const signIn = async (account = {}) => {
    server.account = { ...server.account, ...account };
    type("#usernameInput", "admin");
    type("#passwordInput", "regression-only-password");
    $("#loginForm").requestSubmit();
    await until(() => shown($("#dashboardView")) && $("#machineList").children.length > 0, "the machine list after sign-in");
  };
  const signOut = async () => {
    all("dialog[open]").reverse().forEach(dialog => dialog.close());
    $("#logoutButton").click();
    await until(() => shown($("#loginView")), "the sign-in screen after sign-out");
  };
  const viewer = { userId: "u-zeynep", username: "corp.example\\zeynep", displayName: "Zeynep Demir", isActiveDirectoryUser: true,
    isAdmin: false, consoleRole: "Standard", token: "viewer-token" };
  const open = async (name, ready) => {
    $(`[data-page=${name}]`).click();
    await until(ready, `the ${name} page`);
  };

  window.setInterval = (callback, delay) => {
    if (delay === 30000) refresh = callback;
    return original.setInterval.call(window, () => {}, 1e9);
  };

  try {
    await scenario("Signing in", async () => {
      await signIn();
      check(shown($("#page-machines")) && !shown($("#loginView")), "Administrators start on the machine list");
      check(all("nav [data-page]").filter(shown).map(read).join() === "Makineler,Kullanıcılar,Ayarlar", "The console has three pages");
      check($("#passwordInput").value === "", "The password does not stay in the sign-in form");
      const login = sent("POST", "/login")[0];
      check(!login.authorization && login.credentials === "omit" && login.redirect === "error",
        "Signing in with a password sends no Windows credentials and follows no redirect");
      check(calls.filter(x => !x.path.startsWith("/login")).every(x => x.authorization === "Bearer admin-token" && x.credentials === "omit"),
        "Every other request carries the session");
      await signOut();
      await until(() => shown($("#windowsLoginButton")), "the Windows button");
      check(true, "Windows sign-in is offered when the server has it");
      server.windowsSso = false;
      await signIn();
      await signOut();
      await until(() => !shown($("#windowsLoginButton")), "the Windows button to disappear");
      check(shown($("#loginForm")), "Without Windows sign-in only the password form is left");
    });

    await scenario("Refused sign-in", async () => {
      routes["POST /login"] = () => [401, { message: "Kullanıcı adı veya parola hatalı." }];
      type("#usernameInput", "admin");
      type("#passwordInput", "wrong");
      $("#loginForm").requestSubmit();
      await until(() => read("#loginMessage") === "Kullanıcı adı veya parola hatalı.", "the refusal");
      check(!$("#loginButton").disabled && $("#passwordInput").value === "" && $("#usernameInput").value === "admin",
        "After a refused sign-in only the password has to be typed again");
      routes["POST /login"] = () => [200, { ...server.account, isAdmin: false, canAccessAdminConsole: false }];
      type("#passwordInput", "regression-only-password");
      $("#loginForm").requestSubmit();
      await until(() => read("#loginMessage").includes("masaüstü uygulaması"), "the hint to use the desktop application");
      check(!shown($("#dashboardView")), "People without console access are sent to the desktop application");
    });

    await scenario("Windows sign-in", async () => {
      await signIn();
      await signOut();
      await until(() => shown($("#windowsLoginButton")), "the Windows button");
      routes["POST /login/windows"] = () => [401, { code: "kerberos_required", message: "Kerberos gerekli." }];
      $("#windowsLoginButton").click();
      await until(() => read("#loginMessage") === "Kerberos gerekli.", "the Windows sign-in error");
      check(!$("#windowsLoginButton").disabled, "A failed Windows sign-in can be repeated");
      delete routes["POST /login/windows"];
      server.account = { ...server.account, ...viewer };
      $("#windowsLoginButton").click();
      await until(() => shown($("#dashboardView")), "the console after Windows sign-in");
      const call = sent("POST", "/login/windows").at(-1);
      check(call.credentials === "include" && call.body === undefined, "Windows sign-in uses the browser's Windows identity and sends no password");
      check(read("#accountName").includes("Zeynep Demir"), "The console shows who is signed in");
      await signOut();
      const release = hold("POST /login");
      type("#usernameInput", "admin");
      type("#passwordInput", "regression-only-password");
      calls = [];
      $("#loginForm").requestSubmit();
      $("#loginForm").requestSubmit();
      $("#windowsLoginButton").click();
      check(calls.length === 1, "Two sign-ins cannot run at the same time");
      release(200, server.account);
      await until(() => shown($("#dashboardView")), "the console");
    });

    await scenario("Machine list", async () => {
      await signIn();
      const row = rowOf("#machineList", "<VM & Domain>");
      check(!row.querySelector("vm") && read(row).includes("vm01.corp.example"), "Names from the server are shown as text, never as markup");
      check(read(row).includes("Ayşe Yılmaz") && read(row).includes("vdi") && read(row).includes("Erişilebilir"),
        "A row shows who may connect and whether the machine answers");
      check(read(rowOf("#machineList", "Kasa")).includes("192.0.2.20:3390") && read(rowOf("#machineList", "Kasa")).includes("Erişilemiyor"),
        "An unusual port is shown with the address");
      type("#machineSearch", "kasa");
      await until(() => $("#machineList").children.length === 1, "the search result");
      check(sent("GET", "/admin/machines").at(-1).query.get("search") === "kasa", "Searching starts while typing");
      const releaseOld = hold("GET /admin/machines");
      type("#machineSearch", "vm");
      await until(() => sent("GET", "/admin/machines").at(-1).query.get("search") === "vm", "the first search");
      delete routes["GET /admin/machines"];
      type("#machineSearch", "");
      await until(() => $("#machineList").children.length === 2, "the full list");
      releaseOld(200, { items: [], totalCount: 0, page: 1, pageSize: 100 });
      await wait(30);
      check($("#machineList").children.length === 2, "A slow answer to an earlier search does not replace the newer list");

      server.machines.push(...Array.from({ length: 118 }, (_, i) => ({ id: `m-x${i}`, name: `PC${i}`, rdpHostName: `pc${i}.corp.example`,
        ipAddress: `198.51.100.${i}`, rdpPort: 3389, isOnline: true, users: [], groups: [] })));
      refresh();
      await until(() => $("#machineList").children.length === 100, "the refreshed list");
      check(read("#machineCount") === "120" && shown($("#moreMachinesButton")), "The list refreshes by itself and offers the rest");
      $("#moreMachinesButton").click();
      await until(() => $("#machineList").children.length === 120, "the rest of the list");
      check(!shown($("#moreMachinesButton")), "All machines can be listed");
      calls = [];
      refresh();
      $("#addMachineButton").click();
      await until(() => sent("GET", "/admin/machines").length === 1, "one refresh");
      refresh();
      await wait(30);
      check(sent("GET", "/admin/machines").length === 1, "The list does not refresh behind an open form");
    });

    await scenario("Long list", async () => {
      const showAll = async (list, more) => {
        const rows = $(list).children;
        await until(() => rows.length === 100, "the first rows");
        while (shown($(more))) {
          const before = rows.length;
          $(more).click();
          await until(() => rows.length > before, `more than ${before} rows`);
        }
        return new Set(Array.from(rows, line => line.dataset.id)).size;
      };
      await signIn();
      server.machines = Array.from({ length: 1201 }, (_, i) => ({ id: `m-x${i}`, name: `PC${i}`, rdpHostName: `pc${i}.corp.example`,
        ipAddress: "198.51.100.1", rdpPort: 3389, isOnline: true, users: [], groups: [] }));
      refresh();
      check(await showAll("#machineList", "#moreMachinesButton") === 1201, "An administrator can open all machines, however many there are");
      server.users.push(...Array.from({ length: 1198 }, (_, i) => domainUser(`u-x${i}`, `user${i}`, `User ${i}`)));
      $("[data-page=users]").click();
      check(await showAll("#userList", "#moreUsersButton") === 1201, "An administrator can open all users, however many there are");
      await signOut();
      await signIn(viewer);
      refresh();
      await until(() => read("#machineCount") !== "0" && $("#machineList").children.length === 100, "the first rows");
      check(read("#machineCount") === "100+", "A list whose length is not known yet does not pretend to be complete");
      check(await showAll("#machineList", "#moreMachinesButton") === 1201, "Read-only access can open all machines, however many there are");
    });

    await scenario("Empty list", async () => {
      await signIn();
      server.machines = [];
      refresh();
      await until(() => shown($("#machineEmpty")), "the empty list");
      check(read("#machineEmpty").includes("Henüz makine yok"), "An empty installation says what to do first");
      type("#machineSearch", "yok");
      await until(() => read("#machineEmpty").includes("bulunamadı"), "the empty search");
      check(true, "A search without results says so");
    });

    await scenario("Adding a machine", async () => {
      await signIn();
      $("#addMachineButton").click();
      check($("#machineDialog").open && document.activeElement === $("#machineAddress"), "Adding a machine starts at its address");
      check(all("#machineDialog input").filter(shown).length === 2, "Only the address and the people have to be filled in");
      type("#machineAddress", "192.0.2.44");
      check(shown($("#machineAddressHint")), "An IP address brings up the advice to use the computer name");
      type("#machineAddress", "pc44.corp.example");
      check(!shown($("#machineAddressHint")), "A computer name needs no advice");
      type("#accessSearch", "a");
      await wait(400);
      check(sent("GET", "/ad/users").length === 0, "One letter does not search the whole directory");
      type("#accessSearch", "ayşe");
      await until(() => $("#accessResults").children.length > 0, "the search results");
      check($("#accessResults").children.length === 1 && read("#accessResults").includes("Ayşe Yılmaz"), "A person known to BeRDP and to the directory is listed once");
      press("#accessResults", "Ekle");
      type("#accessSearch", "me");
      await until(() => read("#accessResults").includes("Mehmet Kaya"), "the directory search");
      press(rowOf("#accessResults", "Mehmet Kaya"), "Ekle");
      type("#accessSearch", "fin");
      await until(() => read("#accessResults").includes("finans"), "the group search");
      press(rowOf("#accessResults", "finans"), "Ekle");
      check($("#machineAccess").children.length === 3 && sent("POST", "/users/ad").length === 0, "People and groups are picked in one place, and nothing is saved yet");
      $("#machineForm").requestSubmit();
      await until(() => !$("#machineDialog").open, "the saved machine");
      check(sent("POST", "/users/ad").length === 1 && sent("POST", "/users/ad")[0].body.sid === "S-1-5-21-1-1-1-1002",
        "A person new to BeRDP is added together with the machine, by security ID");
      const saved = sent("POST", "/machines")[0].body;
      check(saved.address === "pc44.corp.example" && !saved.name && saved.rdpPort === 3389 && saved.entitledUserIds.join() === "u-ayse,u-mehmet" &&
        saved.entitledAdGroups.length === 1 && saved.entitledAdGroups[0].groupName === "finans", "The machine is saved with everyone who was picked");
      await until(() => read("#machineList").includes("PC44"), "the new row");
      check(read("#notice").includes("PC44"), "Saving is confirmed by name");
    });

    await scenario("Machine that cannot be saved", async () => {
      await signIn();
      $("#addMachineButton").click();
      type("#machineAddress", "pc99");
      routes["POST /machines"] = () => [400, { message: "pc99.corp.example DNS'te bulunamadı." }];
      $("#machineForm").requestSubmit();
      await until(() => read("#machineError").includes("DNS'te bulunamadı"), "the error");
      check($("#machineDialog").open && $("#machineAddress").value === "pc99" && !$("#saveMachineButton").disabled, "An error keeps the form and what was typed");
      press("#machineDialog", "Vazgeç");
      check(!$("#machineDialog").open, "The form can be left");
      $("#addMachineButton").click();
      check($("#machineAddress").value === "" && read("#machineError") === "", "The next form starts empty");
      $("#machineAddress").value = "";
      $("#machineForm").requestSubmit();
      await wait(30);
      check(sent("POST", "/machines").length === 1, "An empty address is not sent");
    });

    await scenario("Changing a machine", async () => {
      await signIn();
      press(rowOf("#machineList", "<VM & Domain>"), "Düzenle");
      await until(() => $("#machineDialog").open, "the form");
      check($("#machineAddress").value === "vm01.corp.example" && read("#machineAccess").includes("Ayşe Yılmaz") && read("#machineAccess").includes("vdi"),
        "Editing starts with the current address and access");
      const release = hold("PUT /machines/m-1");
      $("#machineForm").requestSubmit();
      $("#machineForm").requestSubmit();
      await until(() => sent("PUT", "/machines/m-1").length > 0, "the update");
      await wait(30);
      const [update, ...repeated] = sent("PUT", "/machines/m-1");
      check(repeated.length === 0 && sent("POST", "/machines").length === 0, "Pressing save twice changes the machine once");
      check(update.body.name === "<VM & Domain>" && update.body.entitledUserIds.join() === "u-ayse" && update.body.entitledAdGroups[0].groupName === "vdi",
        "Saving without changes keeps the name and the access");
      release(200, {});
      await until(() => !$("#machineDialog").open, "the closed form");

      press(rowOf("#machineList", "<VM & Domain>"), "Düzenle");
      await until(() => $("#machineDialog").open, "the form");
      rowOf("#machineAccess", "vdi").querySelector("button").click();
      $("#machineForm").requestSubmit();
      await until(() => !$("#machineDialog").open, "the second update");
      check(sent("PUT", "/machines/m-1").at(-1).body.entitledAdGroups.length === 0 && !read(rowOf("#machineList", "<VM & Domain>")).includes("vdi"),
        "Access is taken away by removing it from the list");

      press(rowOf("#machineList", "Kasa"), "Düzenle");
      await until(() => $("#machineDialog").open, "the form of a machine with a port");
      check(shown($("#machinePort")) && $("#machinePort").value === "3390" && $("#machineAddress").value === "192.0.2.20",
        "A name or port that was set by hand is not hidden");
    });

    await scenario("Deleting a machine", async () => {
      await signIn();
      press(rowOf("#machineList", "Kasa"), "Düzenle");
      await until(() => $("#machineDialog").open, "the form");
      press("#machineDialog", "Makineyi sil");
      check($("#confirmDialog").open && read("#confirmText").includes("Kasa"), "Deleting asks first and names the machine");
      press("#confirmDialog", "Vazgeç");
      await wait(30);
      check($("#machineDialog").open && sent("DELETE", "/machines/m-2").length === 0, "Deleting can be called off");
      press("#machineDialog", "Makineyi sil");
      $("#confirmButton").click();
      await until(() => !read("#machineList").includes("Kasa"), "the deleted row");
      check(sent("DELETE", "/machines/m-2").length === 1 && !$("#machineDialog").open, "A confirmed deletion removes the machine");
      $("#addMachineButton").click();
      check(!shown($("#deleteMachineButton")), "A new machine has nothing to delete");
    });

    await scenario("Connecting in the browser", async () => {
      await signIn();
      check(!read(rowOf("#machineList", "Kasa")).includes("Tarayıcıda aç"), "A browser connection is offered only where the server allows it");
      const popup = { closed: false, opener: window, location: { replace(url) { popup.destination = url; } }, close() { popup.closed = true; } };
      window.open = () => popup;
      const connect = () => press(rowOf("#machineList", "<VM & Domain>"), "Tarayıcıda aç");
      const path = "/machines/m-1/browser-session";
      connect();
      await until(() => popup.destination, "the gateway page");
      check(popup.destination === "https://gateway.invalid/guacamole/?data=test-only-ticket" && popup.opener === null, "The gateway opens without access to the console");
      check(sent("POST", path)[0].body === undefined, "The browser sends neither a password nor an address of its own");
      for (const [name, result] of Object.entries({
        "A missing gateway": [503, { message: "Guacamole gateway yapılandırılmalıdır." }],
        "Access that was taken away": [404, { message: "Erişim atamanız kaldırılmış." }],
        "An address without encryption": [200, { launchUrl: "http://insecure.invalid/?data=test" }]
      })) {
        popup.closed = false;
        popup.destination = null;
        routes[`POST ${path}`] = () => result;
        connect();
        await until(() => popup.closed, "the closed page");
        check(!popup.destination && read("#error") !== "", `${name} closes the empty page and shows why`);
      }
      delete routes[`POST ${path}`];
      calls = [];
      window.open = () => null;
      connect();
      await until(() => read("#error").includes("engelledi"), "the popup hint");
      check(calls.length === 0, "A blocked page does not use up a ticket");
      window.open = () => popup;
      popup.closed = false;
      const release = hold(`POST ${path}`);
      connect();
      await signOut();
      release(200, { launchUrl: "https://gateway.invalid/guacamole/?data=stale-ticket" });
      await until(() => popup.closed, "the closed page");
      check(!popup.destination, "Signing out stops a connection that is still being prepared");
    });

    await scenario("Users", async () => {
      await signIn();
      await open("users", () => $("#userList").children.length === 3 && $("#adminGroupList").children.length === 1);
      const row = name => rowOf("#userList", name);
      check(row("Ayşe Yılmaz").querySelector("select").value === "user" && row("Zeynep Demir").querySelector("select").value === "viewer",
        "Every person has one permission, shown in plain words");
      check(row("Yerel Yönetici").querySelector("select").disabled && !row("Yerel Yönetici").querySelector("button"),
        "Nobody can lock themselves out by accident");
      check(read(row("Yerel Yönetici")).includes(new Date("2026-12-29T15:00:00Z").toLocaleString("tr-TR", { dateStyle: "short", timeStyle: "short" })),
        "The last sign-in is shown in local time");
      choose(row("Ayşe Yılmaz").querySelector("select"), "admin");
      check($("#confirmDialog").open && read("#confirmText").includes("Ayşe Yılmaz"), "A new permission is confirmed first");
      press("#confirmDialog", "Vazgeç");
      await wait(30);
      check(row("Ayşe Yılmaz").querySelector("select").value === "user" && sent("PUT", "/users/u-ayse/role").length === 0, "Calling it off leaves the permission unchanged");
      choose(row("Ayşe Yılmaz").querySelector("select"), "admin");
      $("#confirmButton").click();
      await until(() => sent("PUT", "/users/u-ayse/role").length === 1, "the new permission");
      check(sent("PUT", "/users/u-ayse/role")[0].body.isAdmin && sent("PUT", "/users/u-ayse/role")[0].body.canAccessAdminConsole, "An administrator gets console access as well");
      await until(() => row("Ayşe Yılmaz").querySelector("select").value === "admin", "the updated row");
      choose(row("Zeynep Demir").querySelector("select"), "user");
      $("#confirmButton").click();
      await until(() => sent("PUT", "/users/u-zeynep/role").length === 1, "the removed permission");
      check(!sent("PUT", "/users/u-zeynep/role")[0].body.canAccessAdminConsole, "A normal user has no console access");
      routes["PUT /users/u-zeynep/role"] = () => [400, { message: "Yetki değiştirilemedi." }];
      await until(() => row("Zeynep Demir").querySelector("select").value === "user", "the updated row");
      choose(row("Zeynep Demir").querySelector("select"), "admin");
      $("#confirmButton").click();
      await until(() => read("#error") === "Yetki değiştirilemedi.", "the refusal");
      check(row("Zeynep Demir").querySelector("select").value === "user", "A refused change is not shown as done");
      press(row("Zeynep Demir"), "Sil");
      $("#confirmButton").click();
      await until(() => !read("#userList").includes("Zeynep Demir"), "the deleted user");
      check(sent("DELETE", "/users/u-zeynep").length === 1, "A user is deleted after confirmation");
      type("#userSearch", "ayşe");
      await until(() => $("#userList").children.length === 1, "the user search");
      check(sent("GET", "/admin/users").at(-1).query.get("search") === "ayşe", "Users can be searched");
    });

    await scenario("Adding users", async () => {
      await signIn();
      await open("users", () => $("#userList").children.length === 3);
      $("#addUserButton").click();
      check($("#userDialog").open && document.activeElement === $("#directorySearch") && !shown($("#localUsername")), "Adding a user starts with the company directory");
      type("#directorySearch", "mehmet");
      await until(() => $("#directoryResults").children.length === 1, "the directory result");
      press("#directoryResults", "Ekle");
      await until(() => sent("POST", "/users/ad").length === 1, "the new user");
      check(sent("POST", "/users/ad")[0].body.sid === "S-1-5-21-1-1-1-1002" && !sent("POST", "/users/ad")[0].body.isAdmin, "A domain user is added by security ID and without rights");
      await until(() => read("#userList").includes("Mehmet Kaya"), "the new row");
      check(read("#directoryResults").includes("Eklendi"), "An added person is marked, so that several can be added in a row");
      $("#localUser summary").click();
      type("#localName", "Kurtarma Hesabı");
      type("#localUsername", "kurtarma");
      type("#localPassword", "short");
      $("#localUserForm").requestSubmit();
      await wait(30);
      check(sent("POST", "/users").length === 0, "A short password is not accepted");
      type("#localPassword", "regression-only-password");
      $("#localAdmin").checked = true;
      $("#localUserForm").requestSubmit();
      await until(() => sent("POST", "/users").length === 1 && !$("#userDialog").open, "the local account");
      check(sent("POST", "/users")[0].body.username === "kurtarma" && sent("POST", "/users")[0].body.isAdmin && $("#localPassword").value === "",
        "A local account can be created, and its password is not kept in the form");
      server.directory.enabled = false;
      await signOut();
      await signIn();
      await open("users", () => $("#userList").children.length > 0);
      $("#addUserButton").click();
      check(!shown($("#directorySearch")) && shown($("#localUsername")), "Without a directory only a local account is offered");
    });

    await scenario("Administrator groups", async () => {
      await signIn();
      await open("users", () => $("#adminGroupList").children.length === 1);
      check(read("#adminGroupList").includes("vdi-admins"), "Groups whose members are administrators are listed");
      $("#addGroupButton").click();
      type("#directorySearch", "finans");
      await until(() => $("#directoryResults").children.length === 1, "the group result");
      check(!shown($("#localUser")) && sent("GET", "/ad/users").length === 0, "Adding a group searches groups only");
      press("#directoryResults", "Ekle");
      await until(() => $("#adminGroupList").children.length === 2, "the new group");
      check(sent("POST", "/admin/access-groups")[0].body.domainName === "corp.example", "A group is added with its domain");
      press("#userDialog", "Kapat");
      press(rowOf("#adminGroupList", "vdi-admins"), "Kaldır");
      check($("#confirmDialog").open, "Taking administrator rights from a group asks first");
      $("#confirmButton").click();
      await until(() => $("#adminGroupList").children.length === 1, "the removed group");
      check(sent("DELETE", "/admin/access-groups/g-1").length === 1, "A group can be removed");
    });

    await scenario("Settings", async () => {
      await signIn();
      await open("settings", () => $("#directoryDomain").value !== "");
      check(read("#directoryStatus").includes("corp.example") && read("#directoryStatus").includes("kendiliğinden"), "A domain that BeRDP found by itself is named");
      check(read("#ssoStatus").includes("açık"), "The settings say whether Windows sign-in is on");
      check(!shown($("#directoryBindUser")), "Settings that are rarely needed stay out of sight");
      $("#directoryAdvanced summary").click();
      check(!shown($("#directoryBindUser")), "A connection account is asked for only when it is used");
      $("#directoryServerAccount").click();
      check(shown($("#directoryBindUser")) && shown($("#directoryBindPassword")), "A separate connection account can be entered");
      $("#directoryServerAccount").click();
      $("#testDirectoryButton").click();
      await until(() => read("#notice") === "Active Directory bağlantısı başarılı.", "the connection test");
      check(sent("POST", "/ad/test")[0].body.domainName === "corp.example", "The connection can be tried before saving");
      routes["POST /ad/test"] = () => [400, { message: "LDAP yolu bulunamadı." }];
      $("#testDirectoryButton").click();
      await until(() => read("#error") === "LDAP yolu bulunamadı.", "the failed test");
      check(read("#notice") === "" && !$("#testDirectoryButton").disabled, "A failed test replaces the earlier result and can be repeated");
      $("#directoryForm").requestSubmit();
      await until(() => sent("PUT", "/ad/config").length === 1 && read("#notice") !== "", "the saved settings");
      check(sent("PUT", "/ad/config")[0].body.bindPassword === null && sent("PUT", "/ad/config")[0].body.useMachineCredentials && !read("#directoryStatus").includes("kendiliğinden"),
        "Saving leaves an untouched connection password alone");
      check(read("#clientCommand").includes('/BACKENDURL="https://berdp.example.test/api"'), "The installation command contains the address of this server");
      check($("#clientDownload").href === "https://berdp.example.test/api/download/client-setup", "The client can be downloaded");
      type("#currentPassword", "regression-only-password");
      type("#newPassword", "another-regression-password");
      $("#passwordForm").requestSubmit();
      await until(() => shown($("#loginView")), "the sign-in screen");
      check(read("#loginMessage").includes("Parola değiştirildi") && $("#currentPassword").value === "" && $("#newPassword").value === "",
        "Changing the password ends the session and keeps no password in the page");
      await signIn({ isActiveDirectoryUser: true });
      await open("settings", () => $("#directoryDomain").value !== "");
      check(!shown($("#passwordForm")), "Domain accounts change their password in Windows, not here");
      await signOut();
      server.directory = { ...server.directory, isDetected: false, useMachineCredentials: false, bindUsername: "svc-bind@corp.example", hasBindPassword: false };
      await signIn();
      await open("settings", () => $("#directoryDomain").value !== "");
      check(read("#directoryStatus").includes("parola") && shown($("#directoryBindPassword")), "A connection password that the server can no longer read is asked for again");
      $("#directoryEnabled").click();
      server.windowsSso = false;
      $("#directoryForm").requestSubmit();
      await until(() => read("#directoryStatus").includes("Kapalı"), "the switched-off directory");
      await until(() => read("#notice") !== "", "the end of saving");
      check(read("#ssoStatus").includes("kapalı"), "Switching the directory off also updates what the settings say about Windows sign-in");
    });

    await scenario("Read-only access", async () => {
      await signIn(viewer);
      check(all("nav [data-page]").filter(shown).length === 0 && !shown($("#addMachineButton")) && !read("#machineList").includes("Düzenle"),
        "Read-only access shows the machines and nothing to change");
      check(calls.every(x => !x.path.startsWith("/admin/") && !x.path.startsWith("/ad/")), "Read-only access requests no administrator data");
      check(sent("GET", "/machines")[0].query.get("assignedOnly") === "false", "Read-only access lists every machine");
      check(read(rowOf("#machineList", "<VM & Domain>")).includes("Tarayıcıda aç"), "Assigned machines can be opened in the browser");
    });

    await scenario("Lost rights", async () => {
      await signIn();
      routes["GET /admin/users"] = () => [403, { code: "admin_required", message: "Yönetici yetkiniz kaldırıldı." }];
      $("[data-page=users]").click();
      await until(() => shown($("#loginView")), "the sign-in screen");
      check(read("#loginMessage") === "Yönetici yetkiniz kaldırıldı." && !shown($("#dashboardView")), "Losing administrator rights returns to the sign-in screen");
      delete routes["GET /admin/users"];
      await signIn();
      $("#addMachineButton").click();
      type("#machineAddress", "pc55");
      routes["POST /machines"] = () => [401, { code: "session_expired", message: "Oturum sona erdi." }];
      $("#machineForm").requestSubmit();
      await until(() => shown($("#loginView")), "the sign-in screen");
      check(read("#loginMessage") === "Oturum sona erdi." && !$("#machineDialog").open, "An expired session returns to the sign-in screen from any form");
    });

    await scenario("Signing out", async () => {
      await signIn();
      await open("users", () => $("#userList").children.length === 3);
      $("[data-page=machines]").click();
      await until(() => $("#machineList").children.length === 2, "the machine list");
      type("#machineSearch", "vm");
      const releaseOld = hold("GET /admin/machines");
      await until(() => sent("GET", "/admin/machines").at(-1).query.get("search") === "vm", "the running search");
      await signOut();
      check(["#machineList", "#userList", "#adminGroupList"].every(list => $(list).children.length === 0) && $("#machineSearch").value === "" && read("#accountName") === "",
        "Signing out leaves nothing on the page");
      delete routes["GET /admin/machines"];
      server.machines = server.machines.filter(x => x.name === "Kasa");
      await signIn(viewer);
      releaseOld(200, { items: [listed({ id: "m-9", name: "Previous user's machine", users: [], groups: [] })], totalCount: 1, page: 1, pageSize: 100 });
      await wait(30);
      check(read("#machineList").includes("Kasa") && !read("#machineList").includes("Previous user's machine"), "An answer for the previous person is never shown to the next one");
    });

    await scenario("Server that does not answer", async () => {
      await signIn();
      await open("settings", () => $("#directoryDomain").value !== "");
      routes["POST /ad/test"] = (call, options) => new Promise((resolve, reject) =>
        options.signal.addEventListener("abort", () => reject(new DOMException("Aborted", "AbortError"))));
      let limit;
      window.setTimeout = (callback, delay) => { limit = delay; return original.setTimeout.call(window, callback, 0); };
      try {
        $("#testDirectoryButton").click();
        await until(() => read("#error").includes("yanıt vermedi"), "the time limit");
      } finally {
        window.setTimeout = original.setTimeout;
      }
      check(limit === 30000 && !$("#testDirectoryButton").disabled, "A request ends after 30 seconds and can be repeated");
      routes["POST /ad/test"] = () => Promise.reject(new TypeError("Failed to fetch"));
      $("#testDirectoryButton").click();
      await until(() => read("#error").includes("ulaşılamıyor"), "the connection error");
      check(!read("#error").includes("fetch"), "A lost connection is explained in plain words");
    });

    const ids = all("[id]").map(element => element.id);
    check(new Set(ids).size === ids.length, "Element IDs are unique");
    check(all("input, select").every(field => field.labels?.length || field.getAttribute("aria-label")), "Every field has a label");
    check(all("[style], [onclick], style").length === 0, "The page has no inline styles or handlers");
    return { passed: results.filter(x => x.passed).length, failed: results.filter(x => !x.passed).map(x => x.name), results: results.map(x => `${x.passed ? "PASS" : "FAIL"}: ${x.name}`) };
  } finally {
    window.fetch = original.fetch;
    window.open = original.open;
    window.setInterval = original.setInterval;
    window.setTimeout = original.setTimeout;
  }
};
