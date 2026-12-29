namespace BeRdp.Client.RdpSignIn;

/// <summary>A Windows account for Remote Desktop. A class and not a record, so that the password is never printed.</summary>
public sealed class RdpLogin(string username, string password)
{
    public string Username { get; } = username;
    public string Password { get; } = password;
}

/// <summary>What the server knows about the user's own domain account. Everything is empty for a local BeRDP account.</summary>
/// <param name="PasswordVersion">Changes whenever the domain password changes.</param>
public sealed record RdpAccount(string? Username = null, string? PasswordVersion = null, string? Sid = null);

/// <summary>
/// Keeps the passwords for Remote Desktop: remembered ones in Windows Credential Manager, the others in memory
/// until BeRDP closes. The user's own domain password serves every machine, any other account only its machine.
/// </summary>
public sealed class RdpPasswordStore(ICredentialVault vault, Uri server, Guid userId)
{
    private const string Mark = "BeRDP ";
    private readonly string _own = $"BeRDP/{server.Authority}/{userId:N}";
    private readonly Dictionary<string, Saved> _memory = [];

    public RdpLogin? Find(Guid machineId, RdpAccount account)
    {
        if (Read(KeyOf(machineId)) is { } chosen) return chosen.Login;
        if (account.Username is null || Read(_own) is not { } own) return null;

        // A password that is out of date is never tried: a few wrong attempts would lock the domain account.
        var isCurrent = account.PasswordVersion is null || own.Version == account.PasswordVersion;
        if (!isCurrent && own.Version is null && _memory.ContainsKey(_own))
        {
            // Typed at the BeRDP login a moment ago, before its version was known.
            _memory[_own] = own with { Version = account.PasswordVersion };
            isCurrent = true;
        }
        if (isCurrent && IsSameAccount(own.Login, account)) return own.Login;
        Delete(_own);
        return null;
    }

    /// <param name="machineId">Not needed for the user's own domain account.</param>
    public void Save(Guid? machineId, RdpLogin login, RdpAccount account, bool remember)
    {
        var isOwn = IsSameAccount(login, account);
        var key = isOwn ? _own : KeyOf(machineId ?? throw new ArgumentNullException(nameof(machineId)));
        if (isOwn && machineId is { } machine) Delete(KeyOf(machine));

        var version = isOwn ? account.PasswordVersion : null;
        _memory.Remove(key);
        if (!remember || !vault.Write(new VaultCredential(key, login.Username, login.Password, Mark + version, persistent: true)))
        {
            _memory[key] = new Saved(login, version);
        }
    }

    /// <summary>The account that would be used for the machine, for the settings window.</summary>
    public string? UsernameFor(Guid machineId) => (Read(KeyOf(machineId)) ?? Read(_own))?.Login.Username;

    public bool HasOtherAccount(Guid machineId) => Read(KeyOf(machineId)) is not null;

    /// <summary>Afterwards the machine asks again. The user's own password is shared, so the other machines ask as well.</summary>
    public void Forget(Guid machineId)
    {
        Delete(KeyOf(machineId));
        Delete(_own);
    }

    private string KeyOf(Guid machineId) => $"{_own}/{machineId:N}";

    private Saved? Read(string key)
    {
        if (_memory.TryGetValue(key, out var saved)) return saved;
        if (vault.Read(key) is not { } entry) return null;
        var version = entry.Comment?.StartsWith(Mark, StringComparison.Ordinal) == true ? entry.Comment[Mark.Length..] : "";
        return new Saved(new RdpLogin(entry.Username, entry.Password), version.Length == 0 ? null : version);
    }

    private void Delete(string key)
    {
        _memory.Remove(key);
        vault.Delete(key);
    }

    private static bool IsSameAccount(RdpLogin login, RdpAccount account) =>
        string.Equals(login.Username, account.Username, StringComparison.OrdinalIgnoreCase);

    private sealed record Saved(RdpLogin Login, string? Version);
}
