using System.Net;
using System.Net.Sockets;

namespace BeRdp.Client.RdpSignIn;

/// <summary>
/// Windows enters a saved password, and uses the Windows session, only for a computer name. A machine that was
/// registered by its address is therefore opened with the name that DNS has for it.
/// </summary>
public static class RdpHostName
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    public static Task<string> FindAsync(string? hostName, string address, CancellationToken cancellationToken) =>
        FindAsync(hostName, address, Dns.GetHostEntryAsync, cancellationToken);

    public static async Task<string> FindAsync(
        string? hostName, string address, Func<string, CancellationToken, Task<IPHostEntry>> lookup, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(hostName)) return hostName;
        if (!IPAddress.TryParse(address, out var expected)) return address;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Limit);
        try
        {
            var name = (await lookup(address, limit.Token).WaitAsync(limit.Token)).HostName.TrimEnd('.');
            if (Uri.CheckHostName(name) != UriHostNameType.Dns || !name.Contains('.')) return address;
            // Whoever answers for the address may claim any name, so the name has to lead back to the address.
            return (await lookup(name, limit.Token).WaitAsync(limit.Token)).AddressList.Contains(expected) ? name : address;
        }
        catch (SocketException) { return address; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return address; }
    }
}
