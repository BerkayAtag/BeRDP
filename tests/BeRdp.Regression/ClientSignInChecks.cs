using System.Net;
using System.Net.Http;
using System.Text;
using BeRdp.Client.Models;
using BeRdp.Client.RdpSignIn;
using BeRdp.Client.Services;
using Microsoft.Extensions.Configuration;

/// <summary>Opening the desktop client with the Windows session: when it is tried, what leaves the computer, and how a session stays open.</summary>
static class ClientSignInChecks
{
    private const string Server = "https://berdp.corp.example/api";
    private static readonly byte[] KerberosToken = [0x60, 0x82, 0x01, 0x02, 0x03];
    private static readonly byte[] NtlmToken = Encoding.ASCII.GetBytes("NTLMSSP\0\u0001\0\0\0");

    public static async Task RunAsync(Action<bool, string> check)
    {
        Availability(check);
        Configuration(check);
        await WindowsLoginAsync(check);
        await RdpAccountAsync(check);
        await RenewalAsync(check);
        MachineList(check);
    }

    private static void Availability(Action<bool, string> check)
    {
        bool Offered(WindowsSsoMode mode, string address, string userDomain = "CORP") =>
            WindowsSso.IsAvailable(mode, new Uri(address), userDomain, "PC01");
        check(Offered(WindowsSsoMode.Auto, Server), "A domain user is signed in with the Windows session without any setting");
        check(!Offered(WindowsSsoMode.Auto, Server, "pc01"), "An account that exists only on this computer gets the password form");
        check(!Offered(WindowsSsoMode.Auto, "https://192.0.2.10/") && !Offered(WindowsSsoMode.Auto, "https://berdp/") &&
              !Offered(WindowsSsoMode.Auto, "http://localhost:5001/"),
            "Windows sign-in is not tried at an address that Kerberos cannot verify");
        check(!Offered(WindowsSsoMode.Off, Server), "The organization can switch Windows sign-in off");
        check(Offered(WindowsSsoMode.On, Server, "PC01"), "The organization can switch Windows sign-in on for every account");
    }

    private static void Configuration(Action<bool, string> check)
    {
        AppConfiguration Load(string? file, params (string Name, object Value)[] installed)
        {
            var section = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Client:BackendBaseUrl"] = Server,
                ["Client:WindowsSso"] = file
            }).Build().GetSection("Client");
            return AppConfiguration.Read(section, name => installed.FirstOrDefault(x => x.Name == name).Value);
        }
        bool Refused(Action action)
        {
            try { action(); return false; }
            catch (InvalidOperationException) { return true; }
        }

        check(Load(null).WindowsSso == WindowsSsoMode.Auto && Load("Auto").WindowsSso == WindowsSsoMode.Auto,
            "Windows sign-in is automatic unless something else is configured");
        check(Load("Auto", ("WindowsSso", "Off")).WindowsSso == WindowsSsoMode.Off && Load("Off", ("WindowsSso", "On")).WindowsSso == WindowsSsoMode.On,
            "The choice made during installation wins over the settings file");
        check(Load(null, ("UseWindowsSso", 0)).WindowsSso == WindowsSsoMode.Auto,
            "The zero that release 1.8.0 always wrote does not switch Windows sign-in off");
        check(Refused(() => Load("maybe")) && Refused(() => Load(null, ("WindowsSso", 1))), "An unknown Windows sign-in setting is reported");
        check(Refused(() => Load("On", ("BackendBaseUrl", "https://192.0.2.10/api"))) &&
              Load("Auto", ("BackendBaseUrl", "https://192.0.2.10/api")).WindowsSso == WindowsSsoMode.Auto,
            "Only a forced Windows sign-in needs the DNS name of the server");
    }

    private static async Task WindowsLoginAsync(Action<bool, string> check)
    {
        var server = new FakeServer(_ => Json(HttpStatusCode.OK, Session("windows-token")));
        using (var client = Client(server, KerberosToken))
        {
            var session = await client.LoginWithWindowsAsync();
            check(session.Token == "windows-token" && server.Requests.Count == 1 &&
                  server.Requests[0] == $"POST {Server}/login/windows Negotiate {Convert.ToBase64String(KerberosToken)}",
                "The Windows session is proven with one Kerberos ticket and no password");
        }

        server = new FakeServer(_ => Json(HttpStatusCode.OK, Session("windows-token")));
        using (var client = Client(server, NtlmToken))
        {
            check(await FailsAsync<InvalidOperationException>(() => client.LoginWithWindowsAsync()) is not null && server.Requests.Count == 0,
                "An NTLM answer, which can be cracked or relayed, never leaves the computer");
        }

        check(!WindowsSso.IsKerberos(await WindowsSso.CreateTicketAsync("localhost", CancellationToken.None)),
            "The answer of a computer without a domain is recognised as unusable");

        server = new FakeServer(_ =>
        {
            var challenge = Json(HttpStatusCode.Unauthorized, """{"code":"kerberos_required","message":"Kerberos gerekli."}""");
            challenge.Headers.TryAddWithoutValidation("WWW-Authenticate", ["Negotiate", "NTLM"]);
            return challenge;
        });
        using (var client = Client(server, KerberosToken))
        {
            var refused = await FailsAsync<ApiException>(() => client.LoginWithWindowsAsync());
            check(refused is { StatusCode: HttpStatusCode.Unauthorized, Code: "kerberos_required", Message: "Kerberos gerekli." } && server.Requests.Count == 1,
                "A server that asks for another kind of proof gets no second answer");
        }

        server = new FakeServer(_ => Json(HttpStatusCode.ServiceUnavailable, """{"code":"sso_disabled","message":"Kapalı."}"""));
        using (var client = Client(server, KerberosToken))
        {
            check(await FailsAsync<ApiException>(() => client.LoginWithWindowsAsync()) is { Code: "sso_disabled" },
                "The client can tell that Windows sign-in is off on the server");
        }
    }

    private static async Task RdpAccountAsync(Action<bool, string> check)
    {
        var server = new FakeServer(request => request.StartsWith("GET")
            ? Json(HttpStatusCode.OK, """{"username":"ayse@corp.example","passwordVersion":"100","sid":"S-1-5-21-1-1-1-1001"}""")
            : new HttpResponseMessage(HttpStatusCode.NoContent));
        using (var client = Client(server, KerberosToken))
        {
            check(await client.GetRdpAccountAsync("token") == new RdpAccount("ayse@corp.example", "100", "S-1-5-21-1-1-1-1001") &&
                  server.Requests is [var read] && read == $"GET {Server}/account/rdp-sign-in Bearer token", "The client asks the server for the user's own Windows account");
            await client.VerifyRdpPasswordAsync("secret", "token");
            check(server.Requests is [_, var verify] && verify == $"POST {Server}/account/rdp-sign-in/verify Bearer token", "A typed Windows password is checked once by the server");
        }
        foreach (var status in new[] { HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable })
        {
            using var client = Client(new FakeServer(_ => Json(status, "{}")), KerberosToken);
            check(await client.GetRdpAccountAsync("token") is null, $"Connecting still works if the server cannot describe the account ({(int)status})");
        }
        using (var client = Client(new FakeServer(_ => Json(HttpStatusCode.BadRequest, """{"code":"wrong_password","message":"Yanlış."}""")), KerberosToken))
            check(await FailsAsync<ApiException>(() => client.VerifyRdpPasswordAsync("secret", "token")) is { Message: "Yanlış." }, "A wrong password is reported before it is saved");
        using (var client = Client(new FakeServer(_ => Json(HttpStatusCode.NotFound, "{}")), KerberosToken))
            check(await FailsAsync<ApiException>(() => client.VerifyRdpPasswordAsync("secret", "token")) is null, "An older server that cannot check the password does not block the connection");
    }

    private static async Task RenewalAsync(Action<bool, string> check)
    {
        var clock = new SecurityChecks.ManualClock();
        var user = Guid.NewGuid();
        var logins = 0;
        LoginResponse Login(string token, Guid? id = null) => new() { UserId = id ?? user, Username = @"corp.example\ayse", Token = token };

        var session = new ClientSession(Login("first"), _ => { logins++; return Task.FromResult(Login("second")); }, clock);
        check(await session.TryRenewAsync(CancellationToken.None) && session.Token == "second", "An expired Windows session is renewed without a question");
        check(!await session.TryRenewAsync(CancellationToken.None) && logins == 1, "A server that refuses the new session does not cause a sign-in loop");
        clock.Advance(TimeSpan.FromMinutes(2));
        check(await session.TryRenewAsync(CancellationToken.None) && logins == 2, "A later expiry is renewed again");

        clock.Advance(TimeSpan.FromMinutes(2));
        var answered = await session.CallAsync(token => token == "second" && logins == 2
            ? throw new ApiException(HttpStatusCode.Unauthorized, "expired") : Task.FromResult(token), CancellationToken.None);
        check(answered == "second" && logins == 3, "A call that meets an expired session is repeated once after the renewal");
        check(await FailsAsync<ApiException>(() => session.CallAsync<string>(_ => throw new ApiException(HttpStatusCode.Unauthorized, "expired"), CancellationToken.None)) is not null,
            "A call that stays refused is reported");

        // Connecting and the periodic refresh can meet the same expired session at the same moment.
        static Task<string> Answer(string token) =>
            token == "second" ? Task.FromResult(token) : Task.FromException<string>(new ApiException(HttpStatusCode.Unauthorized, "expired"));
        var signIn = new TaskCompletionSource<LoginResponse>();
        logins = 0;
        var shared = new ClientSession(Login("first"), _ => { logins++; return signIn.Task; }, clock);
        var calls = new[] { shared.CallAsync(Answer, CancellationToken.None), shared.CallAsync(Answer, CancellationToken.None) };
        signIn.SetResult(Login("second"));
        check(await FailsAsync<ApiException>(() => Task.WhenAll(calls)) is null && logins == 1, "Calls that meet the expired session together wait for the same sign-in");
        using var closedWindow = new CancellationTokenSource();
        var nextSignIn = new TaskCompletionSource<LoginResponse>();
        shared = new ClientSession(Login("first"), cancellationToken => nextSignIn.Task.WaitAsync(cancellationToken), clock);
        calls = [shared.CallAsync(Answer, closedWindow.Token), shared.CallAsync(Answer, CancellationToken.None)];
        closedWindow.Cancel();
        nextSignIn.SetResult(Login("second"));
        check(await FailsAsync<OperationCanceledException>(() => calls[0]) is not null && await FailsAsync<OperationCanceledException>(() => calls[1]) is null,
            "Closing the password window does not stop the sign-in that the machine list waits for");
        var answer = new TaskCompletionSource<string>();
        var overtaken = new ClientSession(Login("first"), _ => Task.FromResult(Login("second")), clock);
        var slow = overtaken.CallAsync(token => token == "first" ? answer.Task : Answer(token), CancellationToken.None);
        await overtaken.CallAsync(Answer, CancellationToken.None);
        answer.SetException(new ApiException(HttpStatusCode.Unauthorized, "expired"));
        check(await FailsAsync<ApiException>(() => slow) is null, "A refusal that arrives after the renewal is repeated with the new session");

        var switched = new ClientSession(Login("first"), _ => Task.FromResult(Login("other", Guid.NewGuid())), clock);
        check(!await switched.TryRenewAsync(CancellationToken.None) && switched.Token == "first", "A renewal never switches to another person");
        var offline = new ClientSession(Login("first"), _ => throw new HttpRequestException("offline"), clock);
        check(!await offline.TryRenewAsync(CancellationToken.None), "A failed renewal returns to the login window");
        check(!await new ClientSession(Login("first"), null, clock).TryRenewAsync(CancellationToken.None),
            "A password session is not renewed behind the user's back");
    }

    internal static ApiClient Client(HttpMessageHandler server, byte[] windowsToken) =>
        new(Server, server, (host, _) => Task.FromResult(host == "berdp.corp.example" ? windowsToken : []));

    internal static string Session(string token) =>
        $$"""{"userId":"{{Guid.NewGuid()}}","username":"ayse","isActiveDirectoryUser":true,"rdpUsername":"ayse@corp.example","token":"{{token}}"}""";

    internal static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    internal static async Task<T?> FailsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); return null; }
        catch (T ex) { return ex; }
    }

    /// <summary>Answers in memory and remembers what was sent.</summary>
    internal sealed class FakeServer(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri} {request.Headers.Authorization}");
            return Task.FromResult(answer(Requests[^1]));
        }
    }

    private static void MachineList(Action<bool, string> check)
    {
        var card = new MachineCardViewModel(new MachineDto { Name = "Muhasebe", IpAddress = "192.0.2.7", RdpHostName = "vm07.corp.example", RdpPort = 3389 });
        check(new[] { "", "muha", "192.0.2", "VM07" }.All(card.Matches) && !card.Matches("vm08"), "Machines are found by name, computer name and address");
        card = new MachineCardViewModel(new MachineDto { Name = "İdari İşler ŞUBESİ", IpAddress = "192.0.2.8", RdpPort = 3389 });
        check(new[] { "idari iş", "ISLER", "şubesi", "SUBESI" }.All(card.Matches) && !card.Matches("mali"),
            "A Turkish machine name is found in small letters, with or without the Turkish characters");
        card = new MachineCardViewModel(new MachineDto { Name = "Depo \ufffe", IpAddress = "192.0.2.9", RdpPort = 3389 });
        bool searchable;
        try { searchable = card.Matches("DEPO") && !card.Matches("\ud83d"); }
        catch (ArgumentException) { searchable = false; }
        check(searchable, "A damaged name and half of an emoji in the search box do not end the application");

        var changes = new List<string?>();
        card.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        var before = (card.CanConnect, card.ConnectText);
        card.IsConnecting = true;
        check(before == (true, "Bağlan") && !card.CanConnect && card.ConnectText != "Bağlan" &&
              changes.Contains(nameof(card.CanConnect)) && changes.Contains(nameof(card.ConnectText)),
            "A machine that is being opened says so and cannot be clicked twice");
    }
}
