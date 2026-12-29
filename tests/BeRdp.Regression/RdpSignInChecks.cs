using System.IO;
using System.Net;
using System.Text.Json;
using BeRdp.Client.Models;
using BeRdp.Client.RdpSignIn;
using BeRdp.Client.Services;
using Microsoft.Win32;

/// <summary>The module that signs the user in to Remote Desktop: which proof is used, where a password lives and what mstsc is told.</summary>
static class RdpSignInChecks
{
    private const string Host = "vm01.corp.example";
    private static readonly RdpLogin Ayse = new("ayse@corp.example", "Parola-ğüş-1");
    private static readonly RdpAccount AyseAccount = new("ayse@corp.example", "100", "S-1-5-21-1-1-1-1001");
    private static readonly Uri Server = new("https://berdp.corp.example/api/");
    private static readonly RdpHostPolicy Plain = new(false, false, SavedPasswordSupport.Allowed);

    public static async Task RunAsync(Action<bool, string> check)
    {
        // A group that breaks is one failed check, so that it does not hide the other groups.
        foreach (var group in new Func<Task>[]
        {
            () => { Policies(check); return Task.CompletedTask; },
            () => { Plans(check); return Task.CompletedTask; },
            () => { Passwords(check); return Task.CompletedTask; },
            () => { Leases(check); return Task.CompletedTask; },
            () => { WindowsVault(check); return Task.CompletedTask; },
            () => { Options(check); return Task.CompletedTask; },
            () => { Launches(check); return Task.CompletedTask; },
            () => HostNamesAsync(check),
            () => ConnectionsAsync(check)
        })
        {
            try { await group(); }
            catch (Exception ex) { check(false, "Remote Desktop sign-in: " + ex); }
        }
    }

    private static void Policies(Action<bool, string> check)
    {
        const string path = @"Software\BeRDP-Regression-Policy";
        const string delegation = @"SOFTWARE\Policies\Microsoft\Windows\CredentialsDelegation";
        const string terminal = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";
        void With(Action<RegistryKey> prepare, Action<Func<string, bool, bool, RdpHostPolicy>> verify)
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            try
            {
                using var root = Registry.CurrentUser.CreateSubKey(path);
                using var machine = root.CreateSubKey("machine");
                using var user = root.CreateSubKey("user");
                prepare(root);
                verify((host, joined, guard) => new WindowsCredentialPolicy(machine, user, joined, guard).For(host));
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false); }
        }
        void Set(RegistryKey root, string key, string name, object value)
        {
            using var target = root.CreateSubKey(key);
            target.SetValue(name, value);
        }
        void Allow(RegistryKey root, string name, params string[] targets)
        {
            Set(root, $@"machine\{delegation}", name, 1);
            for (var i = 0; i < targets.Length; i++) Set(root, $@"machine\{delegation}\{name}", (i + 1).ToString(), targets[i]);
        }

        check(!WindowsCredentialPolicy.Read(Host).RequiresProtectedDelegation, "The policies of this computer can be read");
        With(_ => { }, policy =>
        {
            check(policy(Host, true, false) == Plain, "Without policies Windows accepts a saved password for a computer name");
            check(policy("192.0.2.5", true, false).SavedPassword == SavedPasswordSupport.NeedsHostName,
                "On a domain computer Windows does not send a saved password to an IP address");
            check(policy("192.0.2.5", false, false).SavedPassword == SavedPasswordSupport.Allowed,
                "Outside a domain Windows accepts a saved password for an IP address");
        });
        With(root => Allow(root, "AllowSavedCredentialsWhenNTLMOnly", "TERMSRV/192.0.2.*"), policy =>
            check(policy("192.0.2.5", true, false).SavedPassword == SavedPasswordSupport.Allowed &&
                  policy("198.51.100.5", true, false).SavedPassword == SavedPasswordSupport.NeedsHostName,
                "The organization can allow saved passwords for its own addresses"));
        With(root => Set(root, $@"machine\{delegation}", "AllowSavedCredentials", 0), policy =>
            check(policy(Host, true, false).SavedPassword == SavedPasswordSupport.Forbidden, "A policy against saved passwords is respected"));
        With(root => Allow(root, "AllowSavedCredentials", "TERMSRV/*.other.example"), policy =>
            check(policy(Host, true, false).SavedPassword == SavedPasswordSupport.Forbidden &&
                  policy("a.other.example", true, false).SavedPassword == SavedPasswordSupport.Allowed,
                "A list of permitted hosts is respected"));
        With(root =>
        {
            Allow(root, "AllowSavedCredentials", "TERMSRV/*.other.example");
            Set(root, $@"machine\{delegation}", "ConcatenateDefaults_AllowSaved", 1);
        }, policy => check(policy(Host, true, false).SavedPassword == SavedPasswordSupport.Allowed, "A list can extend the Windows default"));
        With(root => Allow(root, "DenySavedCredentials", "termsrv/VM01.corp.example"), policy =>
            check(policy(Host, true, false).SavedPassword == SavedPasswordSupport.Forbidden &&
                  policy("vm02.corp.example", true, false).SavedPassword == SavedPasswordSupport.Allowed,
                "A denied host never gets a saved password"));
        foreach (var hive in new[] { "machine", "user" })
            With(root => Set(root, $@"{hive}\{terminal}", "DisablePasswordSaving", 1), policy =>
                check(policy(Host, true, false).SavedPassword == SavedPasswordSupport.Forbidden,
                    $"\"Do not allow passwords to be saved\" is respected ({hive} policy)"));
        With(root => Allow(root, "AllowDefaultCredentials", "TERMSRV/*.corp.example"), policy =>
        {
            check(policy(Host, true, false).DelegatesWindowsSession && !policy("vm01.other.example", true, false).DelegatesWindowsSession,
                "Windows signs in by itself where the organization allows it");
            check(!policy("192.0.2.5", true, false).DelegatesWindowsSession, "An IP address does not get the Windows session");
            check(!policy(Host, true, true).DelegatesWindowsSession, "With Credential Guard Windows cannot pass the session on");
        });
        With(root => Set(root, $@"machine\{delegation}", "RestrictedRemoteAdministration", 1), policy =>
            check(policy(Host, true, false).RequiresProtectedDelegation, "Required Remote Credential Guard is recognised"));
    }

    private static void Plans(Action<bool, string> check)
    {
        RdpSignInRoute Route(RdpSignInMethod method, RdpHostPolicy policy, bool sameUser = true, string host = Host) =>
            RdpSignInPlanner.Choose(method, host, sameUser, policy).Route;
        var delegated = Plain with { DelegatesWindowsSession = true };

        check(Route(RdpSignInMethod.Automatic, delegated) == RdpSignInRoute.Windows, "Automatic sign-in prefers the Windows session");
        check(Route(RdpSignInMethod.Automatic, delegated, sameUser: false) == RdpSignInRoute.Password,
            "Another person's BeRDP account never uses the Windows session of this computer");
        check(Route(RdpSignInMethod.Automatic, Plain) == RdpSignInRoute.Password, "Automatic sign-in enters the password where Windows cannot sign in by itself");
        check(Route(RdpSignInMethod.AlwaysAsk, delegated) == RdpSignInRoute.Prompt, "Windows asks every time if the user wants that");
        check(Route(RdpSignInMethod.WindowsSession, Plain) == RdpSignInRoute.RemoteGuard, "Sign-in without a password uses Remote Credential Guard");
        check(Route(RdpSignInMethod.Automatic, Plain with { RequiresProtectedDelegation = true }, sameUser: false) == RdpSignInRoute.Windows,
            "Where the organization requires Remote Credential Guard, no password is asked for");
        foreach (var host in new[] { "192.0.2.5", "2001:db8::1", "localhost", "vm01" })
        {
            var refused = false;
            try { Route(RdpSignInMethod.WindowsSession, Plain, host: host); }
            catch (InvalidOperationException) { refused = true; }
            check(refused, $"Sign-in without a password is refused for {host} instead of falling back to NTLM");
        }
        var byAddress = RdpSignInPlanner.Choose(RdpSignInMethod.Automatic, "192.0.2.5", true, Plain with { SavedPassword = SavedPasswordSupport.NeedsHostName });
        var forbidden = RdpSignInPlanner.Choose(RdpSignInMethod.Automatic, Host, true, Plain with { SavedPassword = SavedPasswordSupport.Forbidden });
        check(byAddress.Route == RdpSignInRoute.Prompt && forbidden.Route == RdpSignInRoute.Prompt &&
              !string.IsNullOrEmpty(byAddress.Notice) && !string.IsNullOrEmpty(forbidden.Notice) && byAddress.Notice != forbidden.Notice,
            "When Windows would not use the password, the user hears why and types it only once");
    }

    private static void Passwords(Action<bool, string> check)
    {
        var vault = new FakeVault();
        var user = Guid.NewGuid();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        RdpPasswordStore Store(Guid? who = null, Uri? server = null) => new(vault, server ?? Server, who ?? user);

        var store = Store();
        check(store.Find(first, AyseAccount) is null, "Nothing is entered before the user has given a password");
        store.Save(first, Ayse, AyseAccount, remember: false);
        check(store.Find(second, AyseAccount)?.Password == Ayse.Password && vault.Entries.Count == 0 && Store().Find(first, AyseAccount) is null,
            "A password that is not remembered stays in memory until BeRDP is closed");
        store.Save(first, Ayse, AyseAccount, remember: true);
        check(Store().Find(second, AyseAccount) is { Username: "ayse@corp.example" } found && found.Password == Ayse.Password &&
              vault.Entries.Single() is { Persistent: true },
            "A remembered password works for every machine and after a restart");
        check(Store(Guid.NewGuid()).Find(first, AyseAccount) is null && Store(server: new Uri("https://other.example/")).Find(first, AyseAccount) is null,
            "Another BeRDP user or server on the same Windows account does not get the password");
        check(Store().Find(first, AyseAccount with { PasswordVersion = null }) is not null, "The password is still used while the server cannot tell its version");
        check(Store().Find(first, AyseAccount with { PasswordVersion = "200" }) is null && vault.Entries.Count == 0,
            "A password that changed in the domain is deleted instead of tried, so it cannot lock the account");
        store.Save(first, Ayse, AyseAccount, remember: true);
        check(Store().Find(first, AyseAccount with { Username = "ayse.yilmaz@corp.example" }) is null, "A renamed account asks again");

        var typedAtLogin = Store();
        typedAtLogin.Save(null, Ayse, AyseAccount with { PasswordVersion = null }, remember: false);
        check(typedAtLogin.Find(first, AyseAccount) is not null && typedAtLogin.Find(first, AyseAccount with { PasswordVersion = "200" }) is null,
            "The password typed at the BeRDP login works until it changes in the domain");

        vault.Entries.Clear();
        store = Store();
        var administrator = new RdpLogin(@"CORP\ayse.admin", "Other-1");
        store.Save(null, Ayse, AyseAccount, remember: true);
        store.Save(first, administrator, AyseAccount, remember: true);
        check(Store().Find(first, AyseAccount)?.Username == administrator.Username && Store().Find(second, AyseAccount)?.Username == Ayse.Username,
            "Another account is kept for one machine only");
        check(store.UsernameFor(first) == administrator.Username && store.UsernameFor(second) == Ayse.Username && store.HasOtherAccount(first) && !store.HasOtherAccount(second),
            "The settings can show which account is saved for a machine");
        store.Save(first, Ayse, AyseAccount, remember: true);
        check(Store().Find(first, AyseAccount)?.Username == Ayse.Username && !store.HasOtherAccount(first), "A machine can go back to the user's own account");
        store.Forget(first);
        check(Store().Find(first, AyseAccount) is null && store.UsernameFor(first) is null, "Deleting a saved password leaves nothing behind for the machine");
        var local = new RdpAccount();
        store.Save(second, new RdpLogin(@"PC02\operator", "Local-1"), local, remember: true);
        check(Store().Find(second, local)?.Username == @"PC02\operator" && Store().Find(first, local) is null, "Without a domain an account is kept per machine");
        check(Ayse.ToString()?.Contains(Ayse.Password) == false && vault.Entries[0].ToString()?.Contains(vault.Entries[0].Password) == false, "A password does not appear in logs");
        vault.Refuses = true;
        store.Save(first, Ayse, AyseAccount, remember: true);
        check(store.Find(first, AyseAccount) is not null, "If Windows refuses to store the password, it still works until BeRDP is closed");
    }

    private static void Leases(Action<bool, string> check)
    {
        var vault = new FakeVault();
        var leases = new RdpCredentialLeases(vault);
        var one = leases.TryAcquire(Host, 3389, Ayse);
        check(vault.Entries.Single() is { Target: "TERMSRV/" + Host, Username: "ayse@corp.example", Persistent: false } entry && entry.Password == Ayse.Password,
            "Remote Desktop finds the password under the name of the host, for this Windows session only");
        var two = leases.TryAcquire(Host, 3389, Ayse);
        one!.Dispose();
        one.Dispose();
        check(vault.Entries.Count == 1, "A second session to the same host keeps its password");
        two!.Dispose();
        check(vault.Entries.Count == 0, "The password is removed from Remote Desktop when the last session closes");
        using (leases.TryAcquire(Host, 3390, Ayse))
            check(vault.Entries.Select(x => x.Target).Order().SequenceEqual(["TERMSRV/" + Host, "TERMSRV/" + Host + ":3390"]), "Another port is covered as well");

        vault.Write(new VaultCredential("TERMSRV/own.corp.example", @"CORP\own", "Own-1", null, true));
        check(leases.IsManagedByUser("own.corp.example") && !leases.IsManagedByUser(Host), "A credential that the user saved in Windows is recognised");
        leases.TryAcquire(Host, 3389, Ayse);
        new RdpCredentialLeases(vault).RemoveLeftovers();
        check(vault.Entries.Single().Target == "TERMSRV/own.corp.example", "What a crash left behind is removed at the next start, and nothing else");
        leases.TryAcquire("vm02.corp.example", 3389, Ayse);
        leases.ReleaseAll();
        check(vault.Entries.Single().Target == "TERMSRV/own.corp.example", "Leaving BeRDP removes every temporary password");
        vault.Refuses = true;
        check(leases.TryAcquire(Host, 3389, Ayse) is null && vault.Entries.Count == 1, "The caller learns that Windows does not accept a password");
    }

    private static void WindowsVault(Action<bool, string> check)
    {
        var vault = new WindowsCredentialVault();
        var target = "BeRDP-Regression/" + Guid.NewGuid();
        try
        {
            check(vault.Read(target) is null, "A missing Windows credential is not an error");
            check(vault.Write(new VaultCredential(target, Ayse.Username, Ayse.Password, "BeRDP 100", false)), "Windows Credential Manager accepts the password");
            var stored = vault.Read(target);
            check(stored is { Username: "ayse@corp.example", Comment: "BeRDP 100", Persistent: false } && stored.Password == Ayse.Password,
                "Windows Credential Manager returns what was stored, including Turkish letters");
            check(vault.List("BeRDP-Regression/*").Count(x => x.Target == target) == 1, "Stored credentials can be listed for cleaning up");
        }
        finally { vault.Delete(target); }
        vault.Delete(target);
        check(vault.Read(target) is null && vault.List("BeRDP-Regression/none*").Count == 0, "Deleting twice is harmless");
    }

    private static void Options(Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("BeRDP-options-").FullName;
        try
        {
            var file = Path.Combine(folder, "rdp-options.json");
            var (guarded, plain, drives) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            File.WriteAllText(file, $$"""
                {
                  "{{guarded:N}}": { "useRemoteCredentialGuard": true, "useAllMonitors": true, "selectedMonitorIds": [], "redirectClipboard": true },
                  "{{plain:N}}": { "useRemoteCredentialGuard": false, "redirectClipboard": true, "redirectPrinters": false },
                  "{{drives:N}}": { "redirectClipboard": true, "redirectDrives": true }
                }
                """);
            var store = new RdpOptionStore(file);
            check(store.LoadWarning is null && store.Get(guarded) is { SignInMethod: RdpSignInMethod.WindowsSession, UseAllMonitors: true, HasCustomDevices: false } &&
                  store.Get(plain) is { SignInMethod: RdpSignInMethod.Automatic, HasCustomDevices: false } && store.Get(drives).HasCustomDevices,
                "Machine settings of release 1.8.0 keep their meaning");
            var changed = store.Get(plain);
            changed.SignInMethod = RdpSignInMethod.AlwaysAsk;
            changed.UseCustomDevices = true;
            store.Save(plain, changed);
            check(new RdpOptionStore(file).Get(plain) is { SignInMethod: RdpSignInMethod.AlwaysAsk, HasCustomDevices: true } &&
                  new RdpOptionStore(file).Get(guarded).SignInMethod == RdpSignInMethod.WindowsSession,
                "The sign-in choice is saved per machine");
            check(File.ReadAllText(file).Contains("\"alwaysAsk\"") && !File.ReadAllText(file).Contains("useRemoteCredentialGuard"),
                "Saved settings use the new names");
            check(new MachineRdpLocalResourceOptions { SignInMethod = RdpSignInMethod.AlwaysAsk, UseCustomDevices = false, RedirectDrives = true }.Clone()
                    is { SignInMethod: RdpSignInMethod.AlwaysAsk, HasCustomDevices: false, RedirectDrives: true }, "A copy of the settings is complete");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static void Launches(Action<bool, string> check)
    {
        RdpMonitorViewModel Monitor(int id, string device, int x, bool primary = false) => new()
        {
            Id = id, DeviceName = device, Left = x, Top = 0, Width = 1920, Height = 1080, IsPrimary = primary,
            WorkLeft = x, WorkTop = 0, WorkWidth = 1920, WorkHeight = 1040
        };
        IReadOnlyList<RdpMonitorViewModel> monitors = [Monitor(0, "left", -1920), Monitor(1, "middle", 0, true), Monitor(2, "right", 1920)];
        RdpLaunch Launch(MachineRdpLocalResourceOptions options, RdpSignInRoute route = RdpSignInRoute.Password, string host = Host, int port = 3389) =>
            RdpLaunch.Create(host, port, options, monitors, route, "ayse@corp.example");
        string Command(RdpLaunch launch) => string.Join(' ', launch.Arguments);

        check(Launch(new()) is { Profile: null } standard && Command(standard) == $"/v:{Host} /f",
            "A normal connection opens full screen and needs no .rdp file, so Windows shows no extra security question");
        check(Command(Launch(new(), port: 3390)) == $"/v:{Host}:3390 /f" && Command(Launch(new(), host: "2001:db8::1", port: 3390)) == "/v:[2001:db8::1]:3390 /f",
            "Port and IPv6 address are passed on");
        check(Command(Launch(new(), RdpSignInRoute.RemoteGuard)).EndsWith(" /remoteGuard") && Command(Launch(new(), RdpSignInRoute.Prompt)).EndsWith(" /prompt") &&
              Command(Launch(new(), RdpSignInRoute.Windows)) == $"/v:{Host} /f", "mstsc is told how to sign in");
        check(Launch(new() { UseAllMonitors = true }) is { Profile: null } all && Command(all) == $"/v:{Host} /f /multimon", "All screens need no file");
        check(Launch(new() { SelectedMonitorDevices = ["middle"], UseCustomResolution = true, DesktopWidth = 1280, DesktopHeight = 720 }) is { Profile: null } window &&
              Command(window) == $"/v:{Host} /w:1280 /h:720", "A window on the main screen needs no file");
        check(Launch(new() { SelectedMonitorDevices = ["right"], UseCustomResolution = true, DesktopWidth = 1280, DesktopHeight = 720 }).Profile!
                .Contains("winposstr:s:0,1,1920,0"), "A window on another screen is placed with a file");
        var two = Launch(new() { SelectedMonitorDevices = ["middle", "right"] });
        check(two.Profile!.Contains("selectedmonitors:s:1,2") && !two.Profile.Contains("redirect") && two.Profile.Contains("username:s:ayse@corp.example") &&
              two.Profile.Contains("prompt for credentials:i:0") && two.Arguments.Count == 0,
            "Chosen screens need a file, which leaves devices to Windows");
        var devices = Launch(new() { UseCustomDevices = true, RedirectClipboard = false, RedirectDrives = true }, RdpSignInRoute.RemoteGuard);
        check(devices.Profile!.Contains("redirectclipboard:i:0") && devices.Profile.Contains("drivestoredirect:s:*") && !devices.Profile.Contains("username:s:") &&
              Command(devices) == "/remoteGuard", "Chosen devices need a file");
        check(!devices.Profile.Contains("password 51") && !two.Profile.Contains("password 51"), "A file never contains a password");
        var refused = 0;
        foreach (var host in new[] { "vm01 /admin", "/v:other", "", "vm01\"" })
        {
            try { Launch(new(), host: host); }
            catch (InvalidOperationException) { refused++; }
        }
        check(refused == 4, "A machine address cannot add options to mstsc");
    }

    private static async Task HostNamesAsync(Action<bool, string> check)
    {
        Task<string> Find(string? name, string address, params (string Query, string Name, string[] Addresses)[] dns) =>
            RdpHostName.FindAsync(name, address, (query, _) =>
            {
                var match = dns.FirstOrDefault(x => x.Query == query);
                if (match.Query is null) throw new System.Net.Sockets.SocketException(11001);
                return Task.FromResult(new IPHostEntry { HostName = match.Name, AddressList = match.Addresses.Select(IPAddress.Parse).ToArray() });
            }, CancellationToken.None);

        check(await Find("vm01.corp.example", "192.0.2.5") == "vm01.corp.example", "A registered computer name is used as it is");
        check(await Find(null, "192.0.2.5", ("192.0.2.5", "vm01.corp.example", ["192.0.2.5"]), ("vm01.corp.example", "vm01.corp.example", ["192.0.2.5"])) == "vm01.corp.example",
            "A machine registered by address is opened with its computer name, so that automatic sign-in works");
        check(await Find(null, "192.0.2.5", ("192.0.2.5", "vm01.corp.example", ["192.0.2.5"]), ("vm01.corp.example", "vm01.corp.example", ["192.0.2.99"])) == "192.0.2.5",
            "A name that belongs to another address is not trusted");
        check(await Find(null, "192.0.2.5", ("192.0.2.5", "vm01", ["192.0.2.5"]), ("vm01", "vm01", ["192.0.2.5"])) == "192.0.2.5" && await Find(null, "192.0.2.5") == "192.0.2.5",
            "Without a full name the address is used");
    }

    private static async Task ConnectionsAsync(Action<bool, string> check)
    {
        var vault = new FakeVault();
        var policy = Plain;
        var launches = new List<(RdpLaunch Launch, bool HadPassword)>();
        var sessions = new List<TaskCompletionSource>();
        var questions = 0;
        RdpPasswordAnswer? answer = new(Ayse, Remember: false);
        var passwords = new RdpPasswordStore(vault, Server, Guid.NewGuid());
        var connector = new RdpConnector(passwords, new RdpCredentialLeases(vault), _ => policy, launch =>
        {
            launches.Add((launch, vault.Entries.Any(x => x.Target == "TERMSRV/" + Host && x.Password == Ayse.Password)));
            sessions.Add(new TaskCompletionSource());
            return sessions[^1].Task;
        });
        var target = new RdpTarget(Guid.NewGuid(), "Muhasebe", Host, 3389);
        RdpConnection? Connect(RdpSignInMethod method = RdpSignInMethod.Automatic) => connector.Connect(
            target, AyseAccount, isWindowsUser: true, new MachineRdpLocalResourceOptions { SignInMethod = method }, [], (_, _) => { questions++; return answer; });

        var first = Connect();
        check(questions == 1 && launches is [{ HadPassword: true }] && first is { Route: RdpSignInRoute.Password, Notice: null }, "The first connection asks once and enters the password");
        sessions[0].SetResult();
        await first!.Closed;
        check(vault.Entries.Count == 0, "Nothing is left in Windows after the session");
        Connect();
        check(questions == 1 && launches.Count == 2 && launches[1].HadPassword, "The next connection opens directly");
        sessions[1].SetResult();

        policy = Plain with { DelegatesWindowsSession = true };
        check(Connect()!.Route == RdpSignInRoute.Windows && questions == 1 && !launches[2].HadPassword, "With the Windows session no password is involved");
        passwords.Save(target.MachineId, new RdpLogin(@"CORP\ayse.admin", "Other-1"), AyseAccount, remember: false);
        check(Connect()!.Route == RdpSignInRoute.Password && questions == 1, "An account that the user chose for the machine wins over the Windows session");
        passwords.Forget(target.MachineId);
        policy = Plain;
        check(Connect(RdpSignInMethod.AlwaysAsk)!.Route == RdpSignInRoute.Prompt && !launches[4].HadPassword, "If Windows asks, BeRDP does not ask as well");

        connector = new RdpConnector(new RdpPasswordStore(vault, Server, Guid.NewGuid()), new RdpCredentialLeases(vault), _ => policy, launch =>
        {
            launches.Add((launch, false));
            return Task.CompletedTask;
        });
        answer = null;
        check(Connect() is null && launches.Count == 5 && !vault.Entries.Any(x => x.Target.StartsWith("BeRDP")), "Cancelling the question opens nothing");
        vault.Entries.Clear();
        vault.Write(new VaultCredential("TERMSRV/" + Host, @"CORP\own", "Own-1", null, true));
        check(Connect()!.Route == RdpSignInRoute.Windows && questions == 2 && vault.Entries.Single().Password == "Own-1",
            "A password that the user saved in Windows is used and left alone");
        vault.Entries.Clear();
        vault.Refuses = true;
        answer = new(Ayse, Remember: true);
        var prompted = Connect();
        check(prompted is { Route: RdpSignInRoute.Prompt } && !string.IsNullOrEmpty(prompted.Notice) && launches[^1].Launch.Arguments[^1] == "/prompt",
            "If Windows refuses the password, its own prompt opens and the user learns why");
    }

    /// <summary>Windows Credential Manager in memory.</summary>
    internal sealed class FakeVault : ICredentialVault
    {
        public List<VaultCredential> Entries { get; } = [];
        public bool Refuses { get; set; }

        public VaultCredential? Read(string target) => Entries.SingleOrDefault(x => Same(x.Target, target));
        public IReadOnlyList<VaultCredential> List(string filter) =>
            Entries.Where(x => x.Target.StartsWith(filter.TrimEnd('*'), StringComparison.OrdinalIgnoreCase)).ToList();
        public bool Write(VaultCredential credential)
        {
            if (Refuses) return false;
            Delete(credential.Target);
            Entries.Add(credential);
            return true;
        }
        public void Delete(string target) => Entries.RemoveAll(x => Same(x.Target, target));
        private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}
