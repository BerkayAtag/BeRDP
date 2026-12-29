using BeRdp.AdminConsole;
using System.Text.Json;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);
if (OperatingSystem.IsWindows())
{
    builder.Host.UseWindowsService();
}

builder.Services.AddOptions<AdminConsoleOptions>()
    .Bind(builder.Configuration.GetSection("AdminConsole"))
    .Validate(options => Uri.TryCreate(options.BackendBaseUrl, UriKind.Absolute, out var uri) &&
                         (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps),
        "AdminConsole:BackendBaseUrl geçerli bir HTTP/HTTPS adresi olmalıdır.")
    .ValidateOnStart();

var app = builder.Build();

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.XContentTypeOptions = "nosniff";
    headers.XFrameOptions = "DENY";
    headers["Referrer-Policy"] = "no-referrer";
    // Only the console's own files run, and the page can reach nothing but the BeRDP server.
    headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; " +
        $"connect-src {BackendSource(BackendUrl(context))}; base-uri 'none'; form-action 'none'; frame-ancestors 'none'; " +
        "require-trusted-types-for 'script'; trusted-types 'none'";
    // Browsers ask for a newer version every time; otherwise an upgrade would mix old and new files.
    headers.CacheControl = "no-cache";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/config.js", (HttpContext context) =>
    Results.Text($"window.__APP_CONFIG__ = {{ backendBaseUrl: {JsonSerializer.Serialize(BackendUrl(context))} }};", "text/javascript"));
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapFallbackToFile("index.html");

app.Run();

// The server's address as the browser reaches it. The documented proxy publishes the API at /api next to the
// console, so a console that still has the default local address needs no configuration there.
static string BackendUrl(HttpContext context)
{
    var configured = new Uri(context.RequestServices.GetRequiredService<IOptions<AdminConsoleOptions>>().Value.BackendBaseUrl);
    return configured.IsLoopback && !IsLoopbackHost(context.Request.Host.Host) ? "/api" : configured.AbsoluteUri.TrimEnd('/');
}

static string BackendSource(string backendUrl) =>
    backendUrl.StartsWith('/') ? "'self'" : new Uri(backendUrl).GetLeftPart(UriPartial.Authority);

static bool IsLoopbackHost(string host) =>
    string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
    (System.Net.IPAddress.TryParse(host, out var address) && System.Net.IPAddress.IsLoopback(address));
