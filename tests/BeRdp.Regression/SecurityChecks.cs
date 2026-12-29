using System.Collections;
using System.DirectoryServices.AccountManagement;
using System.IO;
using System.Net;
using System.Text.Json;
using BeRdp.Backend.Controllers;
using BeRdp.Backend.Data;
using BeRdp.Backend.Dtos.Auth;
using BeRdp.Backend.Dtos.Requests;
using BeRdp.Backend.Dtos.Responses;
using BeRdp.Backend.Models;
using BeRdp.Backend.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;

/// <summary>Rules added after the 1.8.0 security review. docs/SECURITY-REVIEW.md describes the reason for each one.</summary>
static class SecurityChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        check(BCrypt.Net.BCrypt.Verify("Upgrade-test-1.8.0", "$2a$11$euwsemyk6GCJwX4iZti7i.gwr1klUAOtk9COX3Q7OUhHKMyL9oHcG"),
            "Local passwords hashed by BeRDP 1.8.0 still verify after the BCrypt update");
        Throttle(check);
        Origins(check);
        await WindowsCredentialsAsync(check);
        Groups(check);
        await LoginAnswersAsync(check);
        await BindPasswordAsync(check);
        await UnreadableBindPasswordAsync(check);
        await LostDirectoryAsync(check);
        UnreadableGroups(check);
        ClientSetup(check);
    }

    private static void ClientSetup(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("BeRDP-setup-").FullName;
        try
        {
            string Place(params string[] parts)
            {
                var folder = Directory.CreateDirectory(Path.Combine([root, .. parts])).FullName;
                File.WriteAllText(Path.Combine(folder, ClientSetupFile.Name), "setup");
                return Path.Combine(folder, ClientSetupFile.Name);
            }
            var contentRoot = Directory.CreateDirectory(Path.Combine(root, "a", "Server", "Backend")).FullName;
            Place("a", "Server", "Backend", "dist", "installers");
            Place("dist", "installers");
            check(ClientSetupFile.Find(contentRoot, isDevelopment: false) is null,
                "The client installer is not taken from folders outside the installation");
            var installed = Place("a", "Server", "installers");
            check(ClientSetupFile.Find(contentRoot, isDevelopment: false) == installed,
                "The client installer that came with the server is offered from any installation folder");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Throttle(Action<bool, string> check)
    {
        var clock = new ManualClock();
        var throttle = new LoginThrottle(clock);
        var home = IPAddress.Parse("198.51.100.10");
        var other = IPAddress.Parse("198.51.100.11");
        for (var i = 0; i < 5; i++) throttle.TryBegin("ayse", home, out _);
        check(!throttle.TryBegin("ayse", home, out var wait) && wait > TimeSpan.Zero && wait <= TimeSpan.FromMinutes(15),
            "The sixth wrong password from one address waits instead of reaching the directory");
        check(!throttle.TryBegin(@"CORP\Ayse", home, out _) && !throttle.TryBegin("ayse@corp.example", home, out _),
            "Another spelling of the same account does not reset the limit");
        check(throttle.TryBegin("ayse", other, out _), "One address cannot lock an account for everyone else");
        check(throttle.TryBegin("mehmet", home, out _), "The limit is per account, so a shared address keeps working");
        clock.Advance(TimeSpan.FromMinutes(16));
        check(throttle.TryBegin("ayse", home, out _), "The limit ends on its own after 15 minutes");
        throttle.Succeed("ayse", home);
        for (var i = 0; i < 4; i++) throttle.TryBegin("ayse", home, out _);
        check(throttle.TryBegin("ayse", home, out _), "A correct password clears earlier mistakes from the same address");

        var spread = new LoginThrottle(clock);
        for (var i = 0; i < 25; i++) spread.TryBegin("ayse", IPAddress.Parse($"203.0.113.{i + 1}"), out _);
        check(!spread.TryBegin("ayse", IPAddress.Parse("203.0.113.200"), out _),
            "Guessing one account from many addresses is limited as well");
        var cancelled = new LoginThrottle(clock);
        for (var i = 0; i < 10; i++) { cancelled.TryBegin("ayse", home, out _); cancelled.Cancel("ayse", home); }
        check(cancelled.TryBegin("ayse", home, out _), "An unreachable directory does not count as a wrong password");
    }

    private static void Origins(Action<bool, string> check)
    {
        var origins = ClientOrigins.Split(["https://berdp.corp.example", "http://localhost:5173", "http://127.0.0.1:5173",
            "http://SERVER01:5173", "http://10.0.0.5:5173", "not-a-url", " ", "https://berdp.corp.example"]);
        check(origins.Allowed.SequenceEqual(["https://berdp.corp.example", "http://localhost:5173", "http://127.0.0.1:5173"]),
            "Browsers may call the API only from HTTPS origins or this computer");
        check(origins.Rejected.SequenceEqual(["http://SERVER01:5173", "http://10.0.0.5:5173", "not-a-url"]),
            "Clear-text origins left by earlier installers are reported and ignored");
    }

    private static async Task WindowsCredentialsAsync(Action<bool, string> check)
    {
        static string Token(string content) => "Negotiate " + Convert.ToBase64String(System.Text.Encoding.Latin1.GetBytes(content));
        var rawNtlm = Token("NTLMSSP\0\u0001\0\0\0rest");
        var wrappedNtlm = Token("\u0060\u0048\u0006\u0006+\u0006\u0001\u0005\u0005\u0002 NTLMSSP\0\u0001\0\0\0");
        var kerberos = Token("\u0060\u0082\u0006\u0001\u0006\u0006+\u0006\u0001\u0005\u0005\u0002 ticket");
        check(WindowsSignIn.IsNtlm(rawNtlm) && WindowsSignIn.IsNtlm(wrappedNtlm) && WindowsSignIn.IsNtlm("NTLM TlRMTVNTUAAB"),
            "NTLM is recognised both on its own and inside a Negotiate token");
        check(!WindowsSignIn.IsNtlm(kerberos) && !WindowsSignIn.IsNtlm("Negotiate") && !WindowsSignIn.IsNtlm("Bearer abc") && !WindowsSignIn.IsNtlm(null),
            "Kerberos and bearer credentials are not mistaken for NTLM");

        async Task<(bool Reached, DefaultHttpContext Context)> SendAsync(string path, string authorization)
        {
            var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
            context.Request.Path = path;
            context.Request.Headers.Authorization = authorization;
            var reached = false;
            await WindowsSignIn.GuardAsync(context, () => { reached = true; return Task.CompletedTask; });
            return (reached, context);
        }
        var refused = await SendAsync("/login/windows", rawNtlm);
        refused.Context.Response.Body.Position = 0;
        using var refusal = await JsonDocument.ParseAsync(refused.Context.Response.Body);
        check(!refused.Reached && refused.Context.Response.StatusCode == 401 &&
              refusal.RootElement.GetProperty("code").GetString() == "kerberos_required",
            "Windows SSO refuses NTLM before a handshake can start");
        check((await SendAsync("/login/windows", kerberos)).Reached, "Windows SSO accepts a Kerberos ticket");
        var elsewhere = await SendAsync("/health", kerberos);
        check(elsewhere.Reached && elsewhere.Context.Request.Headers.Authorization.Count == 0,
            "Windows credentials sent to any other address are dropped");
        var bearer = await SendAsync("/machines", "Bearer abc");
        check(bearer.Reached && bearer.Context.Request.Headers.Authorization == "Bearer abc", "Session tokens pass through unchanged");
    }

    private static void Groups(Action<bool, string> check)
    {
        const string domain = "corp.example";
        var own = ActiveDirectoryGroupNames.For("VDI-Users", "CN=Uzak Masaüstü,OU=Groups,DC=corp,DC=example", domain);
        check(own.SequenceEqual([@"corp.example\vdi-users", "vdi-users"]),
            "A group is identified by its unique logon name, never by its display name");
        var foreign = ActiveDirectoryGroupNames.For("vdi-users", "CN=vdi-users,DC=staff,DC=example", domain);
        check(foreign.SequenceEqual([@"staff.example\vdi-users"]),
            "A group from another domain does not satisfy a grant written without a domain");
        check(ActiveDirectoryGroupNames.For("vdi", @"CN=x\,DC=staff,DC=corp,DC=example", domain).Contains(@"corp.example\vdi"),
            "A group cannot claim another domain through its own name");
        check(!ActiveDirectoryGroupNames.For(null, "CN=Domain Admins,OU=Delegated,DC=corp,DC=example", domain).Any() &&
              !ActiveDirectoryGroupNames.For("vdi", null, domain).Any(),
            "A group without a verifiable identity grants nothing");
    }

    private static async Task LoginAnswersAsync(Action<bool, string> check)
    {
        using var world = new World();
        world.Database.Users.AddRange(
            new User { Username = "local01", DisplayName = "Local", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Local-password-123") },
            new User { Username = @"staff.example\foreign", DisplayName = "Foreign", IsActiveDirectoryUser = true, DomainName = "staff.example" });
        world.Database.SaveChanges();
        world.Directory.Add("ayse", "S-1-5-21-1-1-1-1001", "ayse@corp.example");

        var answers = new List<string>();
        foreach (var (name, password) in new[] { ("local01", "wrong"), ("nobody", "wrong"), ("ayse", "wrong"), (@"staff.example\foreign", "wrong") })
            answers.Add(Describe(await world.Login(name, password)));
        check(answers.Distinct().Count() == 1 && answers[0].StartsWith("401"),
            "Wrong password, unknown user and foreign domain give the same answer");

        world.Directory.Unavailable = true;
        var outage = Describe(await world.Login("ayse", "AdPass123!"));
        check(outage.StartsWith("503") && !outage.Contains("LDAP", StringComparison.OrdinalIgnoreCase) &&
              !outage.Contains("corp.example") && !outage.Contains("svc-bind"),
            "Directory details stay in the server log instead of the anonymous answer");
        world.Directory.Unavailable = false;

        using var guessed = new World();
        guessed.Directory.Add("ayse", "S-1-5-21-1-1-1-1001", "ayse@corp.example");
        for (var i = 0; i < 5; i++) await guessed.Login("ayse", "wrong");
        var checksBefore = guessed.Directory.PasswordChecks;
        var blocked = await guessed.Login("ayse", "wrong");
        check(blocked is ObjectResult { StatusCode: 429 } && guessed.Directory.PasswordChecks == checksBefore,
            "Repeated wrong passwords stop at BeRDP and cannot lock the domain account");
    }

    private static async Task BindPasswordAsync(Action<bool, string> check)
    {
        using var world = new World();
        await world.DirectoryConfiguration.SaveAsync(new ActiveDirectoryConfiguration
        {
            Enabled = true, DomainName = "corp.example", UseMachineCredentials = false,
            BindUsername = "svc-bind@corp.example", BindPassword = "Stored-bind-password"
        }, CancellationToken.None);
        var controller = new ActiveDirectoryController(world.DirectoryConfiguration, world.Directory, world.Database)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        UpsertActiveDirectoryConfigRequest Request(string domain = "corp.example", string? container = null,
            string user = "svc-bind@corp.example", string? password = null) => new()
        {
            Enabled = true, DomainName = domain, LdapContainer = container, UseMachineCredentials = false,
            BindUsername = user, BindPassword = password
        };
        check(await controller.TestConnection(Request(), CancellationToken.None) is OkObjectResult &&
              world.Directory.LastTested?.BindPassword == "Stored-bind-password",
            "The stored bind password is reused for the server it was saved for");
        check(await controller.TestConnection(Request(container: "LDAP://attacker.corp.example/DC=corp,DC=example"), CancellationToken.None) is BadRequestObjectResult &&
              await controller.TestConnection(Request(domain: "attacker.example"), CancellationToken.None) is BadRequestObjectResult &&
              await controller.TestConnection(Request(user: "someone@corp.example"), CancellationToken.None) is BadRequestObjectResult,
            "The stored bind password is never sent to another server, domain or user");
        check((await controller.SaveConfiguration(Request(domain: "attacker.example"), CancellationToken.None)).Result is BadRequestObjectResult &&
              (await world.DirectoryConfiguration.GetAsync(CancellationToken.None)).DomainName == "corp.example",
            "Saving a new server without its bind password is refused");
        check(await controller.TestConnection(Request(domain: "new.example", password: "Typed-again"), CancellationToken.None) is OkObjectResult &&
              world.Directory.LastTested?.BindPassword == "Typed-again",
            "A new server works once its bind password is typed");
    }

    /// <summary>
    /// Windows ties the protection keys to one installation, so a password that another server stored stays unreadable
    /// here, even with a backup of the keys. Everything else has to keep working until it is typed again.
    /// </summary>
    private static async Task UnreadableBindPasswordAsync(Action<bool, string> check)
    {
        using var world = new World();
        await new ActiveDirectoryConfigurationService(world.Database, world.Configuration, new EphemeralDataProtectionProvider()).SaveAsync(
            new ActiveDirectoryConfiguration
            {
                Enabled = true, DomainName = "corp.example", UseMachineCredentials = false,
                BindUsername = "svc-bind@corp.example", BindPassword = "Stored-bind-password"
            }, CancellationToken.None);
        world.Database.Users.Add(new User { Username = "local01", DisplayName = "Local", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Local-password-123") });
        world.Database.SaveChanges();
        check(await world.Login("local01", "Local-password-123") is OkObjectResult,
            "A stored directory password that cannot be read does not lock out the local administrator");

        var controller = new ActiveDirectoryController(world.DirectoryConfiguration, world.Directory, world.Database)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        check((await controller.GetConfiguration(CancellationToken.None)).Result is OkObjectResult { Value: ActiveDirectoryConfigResponse
              { Enabled: true, DomainName: "corp.example", BindUsername: "svc-bind@corp.example", HasBindPassword: false } },
            "The console still shows the other directory settings and asks for the password");
        var request = new UpsertActiveDirectoryConfigRequest
        {
            Enabled = true, DomainName = "corp.example", UseMachineCredentials = false, BindUsername = "svc-bind@corp.example"
        };
        check((await controller.SaveConfiguration(request, CancellationToken.None)).Result is BadRequestObjectResult,
            "The settings cannot be saved without the password that is missing");
        request.BindPassword = "Typed-again";
        check((await controller.SaveConfiguration(request, CancellationToken.None)).Result is OkObjectResult &&
              (await world.DirectoryConfiguration.GetAsync(CancellationToken.None)).BindPassword == "Typed-again",
            "Typing the password once more repairs the connection to the directory");
    }

    private static void UnreadableGroups(Action<bool, string> check)
    {
        string Read(Exception gap)
        {
            try { return string.Join(' ', ActiveDirectoryGroupNames.Readable(new GroupsWithGap(gap))); }
            catch (PrincipalException ex) { return ex.GetType().Name; }
        }
        check(Read(new NoMatchingPrincipalException()) == "group-1 group-3" && Read(new MultipleMatchesException()) == "group-1 group-3",
            "A group that Windows cannot find, such as one from before a domain migration, does not lock its members out");
        check(Read(new PrincipalServerDownException()) == nameof(PrincipalServerDownException),
            "A lost directory is still reported, instead of passing for a person without groups");
    }

    /// <summary>A domain controller that restarts must not sign everyone out, and an account that is gone must not stay.</summary>
    private static async Task LostDirectoryAsync(Action<bool, string> check)
    {
        using var world = new World();
        var account = world.Directory.Add("ayse", "S-1-5-21-1-1-1-1001", "ayse@corp.example");
        var user = new User { Username = @"corp.example\ayse", DisplayName = "Ayse", IsActiveDirectoryUser = true, DomainName = "corp.example", Sid = account.Sid };
        world.Database.Users.Add(user);
        world.Database.SaveChanges();
        var token = new JwtTokenService(world.Configuration).GenerateToken(user, false);
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(new SessionTokenValidator(world.Database, new UserAuthorizationService(world.Database), world.DirectoryConfiguration, world.Directory))
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Events = new SessionEvents();
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = world.Configuration["Jwt:Issuer"],
                    ValidAudience = world.Configuration["Jwt:Audience"],
                    IssuerSigningKey = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(world.Configuration["Jwt:Key"]!))
                };
            }).Services.BuildServiceProvider();
        async Task<string> AskAsync()
        {
            using var request = services.CreateScope();
            var context = new DefaultHttpContext { RequestServices = request.ServiceProvider, Response = { Body = new MemoryStream() } };
            context.Request.Headers.Authorization = "Bearer " + token;
            if ((await context.AuthenticateAsync()).Succeeded) return "signed in";
            await context.ChallengeAsync();
            context.Response.Body.Position = 0;
            return $"{context.Response.StatusCode} {await new StreamReader(context.Response.Body).ReadToEndAsync()}";
        }

        check(await AskAsync() == "signed in", "A session of a domain account is accepted while the account exists");
        world.Directory.Unavailable = true;
        var lost = await AskAsync();
        check(lost.StartsWith("503") && lost.Contains("directory_unavailable") && !lost.Contains("dc01"),
            "While the directory cannot be reached, a session is refused for the moment and not ended");
        world.Directory.Unavailable = false;
        check(await AskAsync() == "signed in", "The same session goes on as soon as the directory is back");
        account.Enabled = false;
        var ended = await AskAsync();
        check(ended.StartsWith("401") && ended.Contains("session_expired"), "A domain account that is disabled loses its session at once");
    }

    /// <summary>Behaves like the group list of Windows: one entry cannot be read, the ones after it can.</summary>
    private sealed class GroupsWithGap(Exception gap) : IEnumerable<string>, IEnumerator<string>
    {
        private int position;
        public string Current => position == 2 ? throw gap : $"group-{position}";
        object IEnumerator.Current => Current;
        public bool MoveNext() => ++position <= 3;
        public void Reset() => position = 0;
        public void Dispose() { }
        public IEnumerator<string> GetEnumerator() => this;
        IEnumerator IEnumerable.GetEnumerator() => this;
    }

    internal static string Describe(IActionResult? result) => result switch
    {
        ObjectResult value => $"{value.StatusCode ?? 200} {JsonSerializer.Serialize(value.Value)}",
        IStatusCodeActionResult status => $"{status.StatusCode}",
        _ => result?.GetType().Name ?? "null"
    };

    /// <summary>One backend with an empty database and a fake directory.</summary>
    internal sealed class World : IDisposable
    {
        private readonly SqliteConnection connection = new("Data Source=:memory:");
        public AppDbContext Database { get; }
        public FakeDirectory Directory { get; } = new();
        public IConfiguration Configuration { get; }
        public ActiveDirectoryConfigurationService DirectoryConfiguration { get; }
        public LoginThrottle Throttle { get; } = new(TimeProvider.System);
        public AuthController Auth { get; }

        public World()
        {
            connection.Open();
            Database = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            DbInitializer.Initialize(Database);
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ActiveDirectory:Enabled"] = "true",
                ["ActiveDirectory:DomainName"] = "corp.example",
                ["Jwt:Key"] = "regression-only-key-with-more-than-32-bytes",
                ["Jwt:Issuer"] = "BeRDP.Backend",
                ["Jwt:Audience"] = "BeRDP.Apps"
            }).Build();
            DirectoryConfiguration = new ActiveDirectoryConfigurationService(Database, Configuration, new EphemeralDataProtectionProvider());
            var authorization = new UserAuthorizationService(Database);
            Auth = new AuthController(Database, new JwtTokenService(Configuration), DirectoryConfiguration, Directory,
                new DirectorySignInService(Database, Directory, authorization, NullLogger<DirectorySignInService>.Instance),
                authorization, Throttle, NullLogger<AuthController>.Instance)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
        }

        public async Task<IActionResult?> Login(string username, string password) =>
            (await Auth.Login(new LoginRequest { Username = username, Password = password }, CancellationToken.None)).Result;

        public void Dispose()
        {
            Database.Dispose();
            connection.Dispose();
        }
    }

    internal sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan amount) => now += amount;
    }
}
