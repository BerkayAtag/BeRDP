using System.Security.Claims;
using BeRdp.Backend.Controllers;
using BeRdp.Backend.Dtos.Requests;
using BeRdp.Backend.Dtos.Responses;
using BeRdp.Backend.Hubs;
using BeRdp.Backend.Models;
using BeRdp.Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

/// <summary>Rules behind the simplified console: one address per machine, domain users by security ID, and an audit trail.</summary>
static class ConsoleApiChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        await MachineAddressAsync(check);
        await DomainUsersAsync(check);
        await AuditAsync(check);
    }

    private static async Task MachineAddressAsync(Action<bool, string> check)
    {
        using var world = new SecurityChecks.World();
        var network = new FakeNetwork { ["pc01.corp.example"] = "192.0.2.1", ["pc02.corp.example"] = "192.0.2.2" };
        using var services = new ServiceCollection().AddLogging().AddSignalR().Services.BuildServiceProvider();
        var controller = new MachinesController(world.Database, services.GetRequiredService<IHubContext<AssignmentsHub>>(),
            network, world.DirectoryConfiguration)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        async Task<object?> AddAsync(string address, string name = "") => Value(await controller.CreateMachine(
            new CreateMachineRequest { Name = name, Address = address }, CancellationToken.None));

        check(await AddAsync("PC01") is MachineResponse { Name: "PC01", RdpHostName: "pc01.corp.example", IpAddress: "192.0.2.1" },
            "Typing only the computer name is enough: the domain, the IP address and the display name are filled in");
        check(network.Probed.Last() == "pc01.corp.example", "A new machine is checked by the name RDP will use");
        check(await AddAsync("192.0.2.9", "Kasa") is MachineResponse { Name: "Kasa", RdpHostName: null, IpAddress: "192.0.2.9" },
            "An IP address is accepted as it is");
        check(Text(await AddAsync("pc99")).Contains("pc99.corp.example"), "A name that DNS does not know is refused with the full name");
        check(await AddAsync("bad name") is not MachineResponse && await AddAsync("") is not MachineResponse,
            "An empty or malformed address is refused");
        check(Text(await AddAsync("pc01.corp.example")).Contains("PC01"), "Adding the same computer again names the existing entry");

        var pc01 = world.Database.Machines.Single(x => x.RdpHostName == "pc01.corp.example");
        network.Remove("pc01.corp.example");
        check(Value(await controller.UpdateMachine(pc01.Id, new CreateMachineRequest { Name = "Muhasebe", Address = "pc01.corp.example" },
                CancellationToken.None)) is MachineResponse { Name: "Muhasebe", IpAddress: "192.0.2.1" },
            "Renaming a machine works while its DNS record is missing");
        network["pc01.corp.example"] = "192.0.2.50";
        network["pc02.corp.example"] = "192.0.2.1";
        check(await AddAsync("pc02") is MachineResponse { IpAddress: "192.0.2.1" } &&
              world.Database.Machines.Single(x => x.Id == pc01.Id).IpAddress == "192.0.2.50",
            "An address that DHCP gave to another computer does not block adding it");
    }

    private static async Task DomainUsersAsync(Action<bool, string> check)
    {
        using var world = new SecurityChecks.World();
        var controller = new UsersController(world.Database);
        async Task<object?> AddAsync(string sam, string? sid, bool admin = false) => Value(await controller.UpsertActiveDirectoryUser(
            new UpsertActiveDirectoryUserRequest
            {
                SamAccountName = sam, DisplayName = sam, DomainName = "corp.example", UserPrincipalName = sam + "@corp.example",
                Sid = sid, IsAdmin = admin
            }, CancellationToken.None));

        check(await AddAsync("ayse", "S-1-5-21-1-1-1-1001") is UserResponse && world.Database.Users.Single().Sid == "S-1-5-21-1-1-1-1001",
            "A domain user picked in the console is tied to the Windows security ID at once");
        check(await AddAsync("ayse.yilmaz", "S-1-5-21-1-1-1-1001") is UserResponse &&
              world.Database.Users.Single() is { Username: @"corp.example\ayse.yilmaz" },
            "Adding a renamed domain user updates the existing account");
        check(await AddAsync("ayse.yilmaz", "S-1-5-21-1-1-1-2001") is not UserResponse &&
              world.Database.Users.Single().Sid == "S-1-5-21-1-1-1-1001",
            "A recycled user name never takes over the previous person's account");
        check(await AddAsync("mehmet", "not-a-sid") is not UserResponse, "A malformed security ID is refused");
        check(await AddAsync("mehmet", null) is UserResponse, "Older API callers may still add a user by name");
    }

    private static async Task AuditAsync(Action<bool, string> check)
    {
        var log = new RecordingLogger();
        async Task RunAsync(string method, string path, int status, string? user = "corp.example\\yonetici")
        {
            var http = new DefaultHttpContext();
            http.Request.Method = method;
            http.Request.Path = path;
            if (user is not null) http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user)], "regression"));
            var context = new ActionContext(http, new RouteData(), new ActionDescriptor());
            var filters = new List<IFilterMetadata>();
            await new AuditFilter(log).OnActionExecutionAsync(
                new ActionExecutingContext(context, filters, new Dictionary<string, object?>
                {
                    ["request"] = new CreateUserRequest { Username = "yeni", DisplayName = "Yeni", Password = "Never-in-the-log-1" }
                }, new object()),
                () => Task.FromResult(new ActionExecutedContext(context, filters, new object()) { Result = new StatusCodeResult(status) }));
        }
        await RunAsync("GET", "/admin/users", 200);
        check(log.Lines.Count == 0, "Reading is not written to the audit trail");
        await RunAsync("POST", "/users", 201);
        check(log.Lines.Single() is var line && line.Contains(@"corp.example\yonetici") && line.Contains("POST /users") && line.Contains("201"),
            "Every change is recorded with the person, the action and the result");
        check(!log.Lines.Single().Contains("Never-in-the-log"), "Request contents, such as passwords, are never recorded");
        await RunAsync("POST", "/login", 401, user: null);
        check(log.Lines.Last().Contains("POST /login") && log.Lines.Last().Contains("401"), "Refused sign-ins are recorded as well");
    }

    private static object? Value<T>(ActionResult<T> result) => (result.Result as ObjectResult)?.Value;

    private static string Text(object? value) => System.Text.Json.JsonSerializer.Serialize(value,
        new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private sealed class FakeNetwork : Dictionary<string, string>, IRdpAvailabilityService
    {
        public List<string> Probed { get; } = [];
        public Task<bool> IsAvailableAsync(string host, int port, CancellationToken cancellationToken)
        {
            Probed.Add(host);
            return Task.FromResult(true);
        }
        public Task<string?> FindAddressAsync(string hostName, CancellationToken cancellationToken) =>
            Task.FromResult(TryGetValue(hostName, out var address) ? address : null);
    }

    private sealed class RecordingLogger : ILogger<AuditFilter>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }
}
