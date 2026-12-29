namespace BeRdp.Client.RdpSignIn;

/// <summary>
/// Hands a password to Remote Desktop for as long as a connection is open. mstsc looks for it in Windows
/// Credential Manager under TERMSRV/host. Entries that the user saved there are never touched.
/// </summary>
public sealed class RdpCredentialLeases(ICredentialVault vault)
{
    private const string Prefix = "TERMSRV/";
    private const string Mark = "BeRDP (bağlantı kapanınca silinir)";
    private readonly Dictionary<string, int> _connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _sync = new();

    public bool IsManagedByUser(string host) => IsForeign(Prefix + host);

    /// <summary>Returns null if Windows does not accept a password. Disposing the result takes the password back.</summary>
    public IDisposable? TryAcquire(string host, int port, RdpLogin login)
    {
        string[] names = port == 3389 ? [Prefix + host] : [Prefix + host, $"{Prefix}{host}:{port}"];
        var targets = names.Where(name => !IsForeign(name)).ToArray();
        lock (_sync)
        {
            foreach (var target in targets)
            {
                if (vault.Write(new VaultCredential(target, login.Username, login.Password, Mark, persistent: false))) continue;
                foreach (var written in targets.Where(x => !_connections.ContainsKey(x))) vault.Delete(written);
                return null;
            }
            foreach (var target in targets) _connections[target] = _connections.GetValueOrDefault(target) + 1;
        }
        return new Lease(this, targets);
    }

    /// <summary>Open connections stay open: Remote Desktop needs the password only while it connects.</summary>
    public void ReleaseAll()
    {
        lock (_sync)
        {
            foreach (var target in _connections.Keys) vault.Delete(target);
            _connections.Clear();
        }
    }

    /// <summary>Removes what an earlier BeRDP could not take back, for example after a crash.</summary>
    public void RemoveLeftovers()
    {
        foreach (var entry in vault.List(Prefix + "*").Where(x => x.Comment == Mark)) vault.Delete(entry.Target);
    }

    private bool IsForeign(string target) => vault.Read(target) is { } entry && entry.Comment != Mark;

    private void Release(string[] targets)
    {
        lock (_sync)
        {
            foreach (var target in targets)
            {
                if (!_connections.TryGetValue(target, out var count)) continue;
                if (count > 1)
                {
                    _connections[target] = count - 1;
                    continue;
                }
                _connections.Remove(target);
                vault.Delete(target);
            }
        }
    }

    private sealed class Lease(RdpCredentialLeases owner, string[] targets) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.Release(targets);
        }
    }
}
