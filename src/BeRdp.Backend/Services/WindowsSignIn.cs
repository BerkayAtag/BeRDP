using System.Security.Principal;
using System.Text;

namespace BeRdp.Backend.Services;

/// <summary>
/// Windows SSO rules. Only Kerberos is accepted: NTLM can be relayed to another server, and it
/// signs in the connection instead of the request, which a reverse proxy shares between people.
/// </summary>
public static class WindowsSignIn
{
    public const string LoginPath = "/login/windows";
    public const string KerberosRequired =
        "Windows oturumunuz Kerberos ile doğrulanamadı. BeRDP adresini sunucunun tam adıyla açın ve domain ağına bağlı olduğunuzu kontrol edin.";

    private static readonly byte[] NtlmSignature = Encoding.ASCII.GetBytes("NTLMSSP\0");

    /// <summary>An explicit choice wins; otherwise SSO is on when this server belongs to a domain.</summary>
    public static bool IsEnabled(IConfiguration configuration, IDomainMembership membership) =>
        configuration["WindowsAuthentication:Mode"]?.Trim().ToLowerInvariant() switch
        {
            "on" => true,
            "off" => false,
            _ => configuration.GetValue<bool>("WindowsAuthentication:Enabled") || membership.DnsDomainName is not null
        };

    public static bool IsKerberos(IIdentity identity) =>
        string.Equals(identity.AuthenticationType, "Kerberos", StringComparison.OrdinalIgnoreCase);

    public static bool IsNtlm(string? authorization)
    {
        if (string.IsNullOrWhiteSpace(authorization)) return false;
        if (authorization.StartsWith("NTLM", StringComparison.OrdinalIgnoreCase)) return true;
        if (!authorization.StartsWith("Negotiate ", StringComparison.OrdinalIgnoreCase)) return false;
        var encoded = authorization["Negotiate ".Length..].Trim();
        var token = new byte[encoded.Length];
        return Convert.TryFromBase64String(encoded, token, out var length) &&
            token.AsSpan(0, length).IndexOf(NtlmSignature) >= 0;
    }

    /// <summary>Runs before authentication, so that no Windows handshake starts on another route or with NTLM.</summary>
    public static async Task GuardAsync(HttpContext context, Func<Task> next)
    {
        var authorization = context.Request.Headers.Authorization.ToString();
        if (authorization.StartsWith("Negotiate", StringComparison.OrdinalIgnoreCase) ||
            authorization.StartsWith("NTLM", StringComparison.OrdinalIgnoreCase))
        {
            if (!context.Request.Path.Equals(LoginPath, StringComparison.OrdinalIgnoreCase))
            {
                context.Request.Headers.Remove("Authorization");
            }
            else if (IsNtlm(authorization))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { code = "kerberos_required", message = KerberosRequired });
                return;
            }
            else
            {
                // An unfinished handshake is kept on the connection, which the proxy may give to someone else next.
                context.Response.OnStarting(() =>
                {
                    if (context.Response.StatusCode == StatusCodes.Status401Unauthorized) context.Response.Headers.Connection = "close";
                    return Task.CompletedTask;
                });
            }
        }

        await next();
    }
}
