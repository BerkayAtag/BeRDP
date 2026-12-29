using System.Security.Claims;
using System.Security.Principal;
using BeRdp.Backend.Controllers;
using BeRdp.Backend.Dtos.Auth;
using BeRdp.Backend.Dtos.Requests;
using BeRdp.Backend.Dtos.Responses;
using BeRdp.Backend.Models;
using BeRdp.Backend.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>Sign-in with a domain account: who gets an account, which account it is, and what the desktop client may ask.</summary>
static class DirectorySignInChecks
{
    private const string AyseSid = "S-1-5-21-1-1-1-1001";

    public static async Task RunAsync(Action<bool, string> check)
    {
        await FirstSignInAsync(check);
        await WindowsSignInAsync(check);
        await IdentityAsync(check);
        await DetectionAsync(check);
        await RdpSignInAsync(check);
    }

    private static async Task FirstSignInAsync(Action<bool, string> check)
    {
        using var world = new SecurityChecks.World();
        var machine = new Machine { Name = "Muhasebe", IpAddress = "192.0.2.40" };
        machine.AdGroupEntitlements.Add(new MachineAdGroupEntitlement { GroupName = "vdi", DomainName = "corp.example" });
        world.Database.Machines.Add(machine);
        world.Database.AdminAccessGroups.Add(new AdminAccessGroup { GroupName = "berdp-admins", DomainName = "corp.example" });
        world.Database.SaveChanges();
        world.Directory.Add("ayse", AyseSid, "ayse@corp.example", @"corp.example\vdi", "vdi");
        world.Directory.Add("veli", "S-1-5-21-1-1-1-1002", "veli@corp.example", @"corp.example\domain users", "domain users");
        world.Directory.Add("yonetici", "S-1-5-21-1-1-1-1003", "yonetici@corp.example", @"corp.example\berdp-admins");

        check(await world.Login("ayse", "wrong") is UnauthorizedObjectResult && !world.Database.Users.Any(),
            "A wrong password never creates an account");
        var first = await world.Login("ayse", "AdPass123!");
        var created = world.Database.Users.SingleOrDefault(x => x.Sid == AyseSid);
        check(first is OkObjectResult { Value: LoginResponse { IsAdmin: false, CanAccessAdminConsole: false, RdpUsername: "ayse@corp.example" } } &&
              created is { IsActiveDirectoryUser: true, IsAdmin: false, Username: @"corp.example\ayse", DisplayName: "ayse display" },
            "A member of a group with machine access signs in without being added by hand");
        await world.Login(@"CORP\ayse", "AdPass123!");
        check(world.Database.Users.Count(x => x.IsActiveDirectoryUser) == 1, "Signing in again uses the same account");

        var refused = SecurityChecks.Describe(await world.Login("veli", "AdPass123!"));
        check(refused.StartsWith("403") && refused.Contains("no_access") && !world.Database.Users.Any(x => x.Username.Contains("veli")),
            "A domain account without any grant is refused and leaves no record");
        check(await world.Login("yonetici", "AdPass123!") is OkObjectResult { Value: LoginResponse { IsAdmin: true, CanAccessAdminConsole: true } } &&
              world.Database.Users.Single(x => x.Username.EndsWith("yonetici")) is { IsAdmin: false, CanAccessAdminConsole: false },
            "Administrator rights come from the group and are not copied to the account");

        // SQLite changes only A to Z to small letters, so both sides have to arrive in the same form.
        const string turkishGroup = "İnsan Kaynakları ÜRETİM";
        world.Database.MachineAdGroupEntitlements.Add(new MachineAdGroupEntitlement
        {
            MachineId = machine.Id, GroupName = turkishGroup.ToLowerInvariant(), DomainName = "corp.example"
        });
        world.Database.SaveChanges();
        world.Directory.Add("isil", "S-1-5-21-1-1-1-1005", "isil@corp.example",
            [.. ActiveDirectoryGroupNames.For(turkishGroup, "CN=IK,OU=Gruplar,DC=corp,DC=example", "corp.example")]);
        check(await world.Login("isil", "AdPass123!") is OkObjectResult, "A group with a Turkish name opens its machines to its members");

        string[] groups = [.. Enumerable.Range(1, 300).SelectMany(i => new[] { $@"corp.example\proje-klasoru-{i}", $"proje-klasoru-{i}" }), @"corp.example\vdi"];
        world.Directory.Add("deniz", "S-1-5-21-1-1-1-1004", "deniz@corp.example", groups);
        check(await world.Login("deniz", "AdPass123!") is OkObjectResult { Value: LoginResponse { Token.Length: < 2000 } },
            "A session stays small enough for every proxy, even for someone in hundreds of groups");
    }

    private static async Task WindowsSignInAsync(Action<bool, string> check)
    {
        using var world = new SecurityChecks.World();
        var machine = new Machine { Name = "Muhasebe", IpAddress = "192.0.2.40" };
        machine.AdGroupEntitlements.Add(new MachineAdGroupEntitlement { GroupName = "vdi", DomainName = "corp.example" });
        world.Database.Machines.Add(machine);
        world.Database.SaveChanges();
        using var person = WindowsIdentity.GetCurrent();
        var account = world.Directory.Add("ayse", person.User!.Value, "ayse@corp.example", @"corp.example\vdi");
        var joined = new FakeMembership("corp.example");
        async Task<IActionResult?> SignInAsync(string protocol)
        {
            using var identity = new WindowsIdentity(person.Token, protocol);
            world.Auth.HttpContext.RequestServices = new ServiceCollection()
                .AddSingleton<IAuthenticationService>(new VerifiedTicket(identity)).BuildServiceProvider();
            return (await world.Auth.LoginWithWindows(world.Configuration, joined, CancellationToken.None)).Result;
        }
        async Task<string> OptionsAsync() =>
            SecurityChecks.Describe(await world.Auth.GetLoginOptions(world.Configuration, joined, CancellationToken.None));

        check(await SignInAsync("Kerberos") is OkObjectResult { Value: LoginResponse { Username: @"corp.example\ayse", RdpUsername: "ayse@corp.example" } },
            "A Kerberos ticket signs in the person it was issued to");
        check(SecurityChecks.Describe(await SignInAsync("NTLM")) is var ntlm && ntlm.StartsWith("401") && ntlm.Contains("kerberos_required"),
            "A Windows sign-in that fell back to NTLM is refused");
        account.Enabled = false;
        check(SecurityChecks.Describe(await SignInAsync("Kerberos")).Contains("no_access"), "A ticket of an account that was disabled meanwhile is refused");
        account.Enabled = true;

        check((await OptionsAsync()).Contains("true"), "The sign-in screens learn that Windows sign-in is available");
        await world.DirectoryConfiguration.SaveAsync(new ActiveDirectoryConfiguration { Enabled = false, DomainName = "corp.example" }, CancellationToken.None);
        check((await OptionsAsync()).Contains("false") && SecurityChecks.Describe(await SignInAsync("Kerberos")).Contains("sso_disabled"),
            "Switching the directory off switches Windows sign-in off, instead of reporting a lost directory at every start");
    }

    private static async Task IdentityAsync(Action<bool, string> check)
    {
        using var world = new SecurityChecks.World();
        var imported = new User
        {
            Username = @"corp.example\ayse", DisplayName = "Ayse", IsActiveDirectoryUser = true,
            DomainName = "corp.example", UserPrincipalName = "ayse@corp.example"
        };
        world.Database.Users.Add(imported);
        world.Database.SaveChanges();
        var account = world.Directory.Add("ayse", AyseSid, "ayse@corp.example");
        check(await world.Login("ayse", "AdPass123!") is OkObjectResult && world.Database.Users.Single().Sid == AyseSid,
            "An account imported by an earlier version is tied to its Windows security ID at the first sign-in");

        var sessions = new SessionTokenValidator(world.Database, new UserAuthorizationService(world.Database),
            world.DirectoryConfiguration, world.Directory);
        var session = Session(imported);
        check(await sessions.ValidateAsync(session, CancellationToken.None), "The session stays valid while the account exists");

        account.Sam = "ayse.yilmaz";
        account.Upn = "ayse.yilmaz@corp.example";
        check(await world.Login("ayse.yilmaz", "AdPass123!") is OkObjectResult &&
              world.Database.Users.Single() is { Username: @"corp.example\ayse.yilmaz", UserPrincipalName: "ayse.yilmaz@corp.example" } renamed && renamed.Id == imported.Id,
            "A renamed domain account keeps its BeRDP account and machines");
        account.Sam = "ayse";
        account.Upn = "ayse@corp.example";
        await world.Login("ayse", "AdPass123!");

        var newcomer = world.Directory.Add("ayse", "S-1-5-21-1-1-1-2001", "ayse@corp.example", @"corp.example\vdi");
        world.Directory.Accounts.Remove(account);
        var recycled = SecurityChecks.Describe(await world.Login("ayse", "AdPass123!"));
        check(recycled.StartsWith("403") && world.Database.Users.Single().Sid == AyseSid,
            "A new person with a recycled user name does not inherit the previous person's machines");
        check(!await sessions.ValidateAsync(session, CancellationToken.None),
            "A session of a deleted account ends even if its name is used again");
        world.Directory.Accounts.Remove(newcomer);

        var service = new DirectorySignInService(world.Database, world.Directory, new UserAuthorizationService(world.Database),
            NullLogger<DirectorySignInService>.Instance);
        world.Directory.Accounts.Add(account);
        var configuration = await world.DirectoryConfiguration.GetAsync(CancellationToken.None);
        var sso = await service.SignInAsync((await world.Directory.FindBySidAsync(AyseSid, configuration, CancellationToken.None))!,
            configuration, CancellationToken.None);
        check(sso.User?.Id == imported.Id && sso.Refusal is null, "Windows SSO resolves to the same account as the password");
    }

    private static async Task DetectionAsync(Action<bool, string> check)
    {
        using var world = new SecurityChecks.World();
        var empty = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ActiveDirectory:Enabled"] = "false", ["ActiveDirectory:DomainName"] = "", ["ActiveDirectory:UseMachineCredentials"] = "true"
        }).Build();
        ActiveDirectoryConfigurationService Service(IConfiguration configuration, string? joined) =>
            new(world.Database, configuration, new EphemeralDataProtectionProvider(), new FakeMembership(joined));

        var detected = await Service(empty, "corp.example").GetAsync(CancellationToken.None);
        check(detected is { Enabled: true, DomainName: "corp.example", UseMachineCredentials: true, IsDetected: true },
            "A server that is joined to a domain uses that domain without any setup");
        check(await Service(empty, null).GetAsync(CancellationToken.None) is { Enabled: false, IsDetected: false },
            "A server outside a domain keeps the directory switched off");
        var configured = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ActiveDirectory:Enabled"] = "false", ["ActiveDirectory:DomainName"] = "corp.example"
        }).Build();
        check(await Service(configured, "corp.example").GetAsync(CancellationToken.None) is { Enabled: false, IsDetected: false },
            "A configured domain that is switched off stays off");
        await Service(empty, "corp.example").SaveAsync(new ActiveDirectoryConfiguration { Enabled = false }, CancellationToken.None);
        check(await Service(empty, "corp.example").GetAsync(CancellationToken.None) is { Enabled: false, IsDetected: false },
            "Switching the directory off in the console wins over detection");

        IConfiguration Sso(string? mode, string? enabled) => new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["WindowsAuthentication:Mode"] = mode, ["WindowsAuthentication:Enabled"] = enabled }).Build();
        check(WindowsSignIn.IsEnabled(Sso(null, "false"), new FakeMembership("corp.example")) &&
              !WindowsSignIn.IsEnabled(Sso(null, "false"), new FakeMembership(null)),
            "Windows SSO is on by default exactly when the server belongs to a domain");
        check(WindowsSignIn.IsEnabled(Sso(null, "true"), new FakeMembership(null)) &&
              !WindowsSignIn.IsEnabled(Sso("Off", "true"), new FakeMembership("corp.example")) &&
              WindowsSignIn.IsEnabled(Sso("On", "false"), new FakeMembership(null)),
            "An explicit SSO choice wins over the default");
    }

    private static async Task RdpSignInAsync(Action<bool, string> check)
    {
        using var world = new SecurityChecks.World();
        var user = new User
        {
            Username = @"corp.example\ayse", DisplayName = "Ayse", IsActiveDirectoryUser = true, DomainName = "corp.example",
            UserPrincipalName = "ayse@corp.example", Sid = AyseSid
        };
        var local = new User { Username = "local01", DisplayName = "Local", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Local-password-123") };
        world.Database.Users.AddRange(user, local);
        world.Database.SaveChanges();
        var account = world.Directory.Add("ayse", AyseSid, "ayse@corp.example");
        world.Directory.Add("mudur", "S-1-5-21-1-1-1-1009", "mudur@corp.example").Password = "Another-password-1";
        RdpSignInController As(User who) => new(world.Database, world.DirectoryConfiguration, world.Directory, world.Throttle,
            NullLogger<RdpSignInController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Session(who) } }
        };
        async Task<RdpSignInResponse> GetAsync(User who) =>
            (RdpSignInResponse)((OkObjectResult)(await As(who).Get(CancellationToken.None)).Result!).Value!;

        var before = await GetAsync(user);
        check(before.Username == "ayse@corp.example" && !string.IsNullOrEmpty(before.PasswordVersion),
            "The desktop client learns its own Windows user name and password version");
        check(before.Sid == AyseSid, "The desktop client can tell whether the BeRDP user is the one signed in to Windows");
        account.PasswordLastSetUtc = account.PasswordLastSetUtc.AddDays(30);
        check((await GetAsync(user)).PasswordVersion != before.PasswordVersion,
            "A changed domain password changes the version, so an old saved password is not tried again");
        check(await GetAsync(local) is { Username: null, PasswordVersion: null, Sid: null }, "A local BeRDP account has no Windows identity to offer");

        Task<IActionResult> Verify(string password) => As(user).Verify(new VerifyRdpPasswordRequest { Password = password }, CancellationToken.None);
        check(await Verify("AdPass123!") is NoContentResult, "The client can check a typed Windows password before it opens RDP");
        check(await Verify("Another-password-1") is BadRequestObjectResult, "Only the signed-in user's own password is accepted");
        for (var i = 0; i < 4; i++) await Verify("wrong");
        var checks = world.Directory.PasswordChecks;
        check(await Verify("wrong") is ObjectResult { StatusCode: 429 } && world.Directory.PasswordChecks == checks,
            "Password checks share the sign-in limit");
        check(await world.Login("ayse", "AdPass123!") is ObjectResult { StatusCode: 429 }, "The limit covers the login screen as well");
        world.Directory.Unavailable = true;
        check((await As(user).Get(CancellationToken.None)).Result is ObjectResult { StatusCode: 503 },
            "An unreachable directory is reported without details");
    }

    internal static ClaimsPrincipal Session(User user) => new(new ClaimsIdentity([
        new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
        new Claim("security_stamp", user.SecurityStamp)
    ], "regression"));

    /// <summary>Stands in for Windows, which has already verified the ticket.</summary>
    private sealed class VerifiedTicket(WindowsIdentity identity) : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new WindowsPrincipal(identity), scheme!)));
        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => throw new NotSupportedException();
        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
    }

    private sealed class FakeMembership(string? domain) : IDomainMembership
    {
        public string? DnsDomainName => domain;
    }
}
