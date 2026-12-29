using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace BeRdp.Client.Services;

public enum WindowsSsoMode
{
    /// <summary>Sign in with the Windows session whenever it belongs to a domain.</summary>
    Auto,
    On,
    Off
}

/// <summary>Signing in to BeRDP with the Windows session. Only Kerberos is used, because an NTLM answer can be cracked or relayed.</summary>
public static class WindowsSso
{
    private static readonly byte[] NtlmSignature = Encoding.ASCII.GetBytes("NTLMSSP\0");

    public static bool IsAvailable(WindowsSsoMode mode, Uri server, string userDomain, string computerName) => mode switch
    {
        WindowsSsoMode.Off => false,
        WindowsSsoMode.On => HasKerberosName(server),
        // The domain of an account that exists only on this computer is the computer itself.
        _ => HasKerberosName(server) && !string.Equals(userDomain, computerName, StringComparison.OrdinalIgnoreCase)
    };

    public static bool HasKerberosName(Uri server) =>
        server.HostNameType == UriHostNameType.Dns && !server.IsLoopback && server.Host.Contains('.');

    /// <summary>Asks Windows for a ticket that is only valid at the given server. The answer is empty if Windows has none.</summary>
    public static async Task<byte[]> CreateTicketAsync(string host, CancellationToken cancellationToken)
    {
        // The ticket is issued for the computer's own name, so an alias (CNAME) is followed first.
        var name = host;
        try { name = (await Dns.GetHostEntryAsync(host, cancellationToken)).HostName; }
        catch (SocketException) { /* The request itself reports a server that cannot be found. */ }

        // Windows may wait long for a domain controller; the wait must not keep the window busy.
        return await Task.Run(() =>
        {
            try
            {
                using var authentication = new NegotiateAuthentication(new NegotiateAuthenticationClientOptions
                {
                    Package = "Negotiate",
                    TargetName = "HTTP/" + name,
                    Credential = CredentialCache.DefaultNetworkCredentials
                });
                return authentication.GetOutgoingBlob(ReadOnlySpan<byte>.Empty, out _) ?? [];
            }
            catch (Win32Exception ex)
            {
                Trace.TraceWarning($"Windows has no credentials for {name}: {ex.NativeErrorCode:X}");
                return [];
            }
        }, cancellationToken).WaitAsync(cancellationToken);
    }

    /// <summary>Windows answers with NTLM when it gets no Kerberos ticket for the server.</summary>
    public static bool IsKerberos(ReadOnlySpan<byte> ticket) => ticket.Length > 0 && ticket.IndexOf(NtlmSignature) < 0;
}
