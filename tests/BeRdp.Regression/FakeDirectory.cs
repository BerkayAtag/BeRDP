using BeRdp.Backend.Services;

/// <summary>In-memory Active Directory with the lookup rules of the real one: SID, UPN and sAMAccountName in one domain.</summary>
sealed class FakeDirectory : IActiveDirectoryService
{
    public sealed class Account
    {
        public required string Sam { get; set; }
        public required string Sid { get; init; }
        public string? Upn { get; set; }
        public string? DisplayName { get; set; }
        public string Password { get; set; } = "AdPass123!";
        public bool Enabled { get; set; } = true;
        public DateTime PasswordLastSetUtc { get; set; } = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        public string[] Groups { get; set; } = [];
    }

    public string DomainName { get; init; } = "corp.example";
    public List<Account> Accounts { get; } = [];
    public bool Unavailable { get; set; }
    public int PasswordChecks { get; private set; }
    public ActiveDirectoryConfiguration? LastTested { get; private set; }

    public Account Add(string sam, string sid, string? upn = null, params string[] groups)
    {
        var account = new Account { Sam = sam, Sid = sid, Upn = upn, DisplayName = sam + " display", Groups = groups };
        Accounts.Add(account);
        return account;
    }

    public Task<ActiveDirectoryDirectoryUser?> FindBySidAsync(
        string sid, ActiveDirectoryConfiguration configuration, CancellationToken cancellationToken)
    {
        EnsureAvailable();
        return Task.FromResult(Describe(Accounts.SingleOrDefault(x => x.Enabled && x.Sid == sid)));
    }

    public Task<ActiveDirectoryDirectoryUser?> AuthenticateAsync(
        string identity, string password, ActiveDirectoryConfiguration configuration, CancellationToken cancellationToken)
    {
        EnsureAvailable();
        PasswordChecks++;
        var account = Resolve(identity);
        return Task.FromResult(account?.Password == password ? Describe(account) : null);
    }

    public Task<IReadOnlyList<string>> GetUserGroupNamesAsync(
        string identity, ActiveDirectoryConfiguration configuration, CancellationToken cancellationToken)
    {
        EnsureAvailable();
        var account = Resolve(identity) ?? throw new InvalidOperationException("Account disabled or missing.");
        return Task.FromResult<IReadOnlyList<string>>(account.Groups);
    }

    public Task TestConnectionAsync(ActiveDirectoryConfiguration configuration, CancellationToken cancellationToken)
    {
        LastTested = configuration;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ActiveDirectoryDirectoryUser>> SearchUsersAsync(
        string query, int limit, ActiveDirectoryConfiguration configuration, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ActiveDirectoryDirectoryUser>>(
            Accounts.Where(x => x.Sam.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(x => Describe(x)!).ToList());

    public Task<IReadOnlyList<ActiveDirectoryDirectoryGroup>> SearchGroupsAsync(
        string query, int limit, ActiveDirectoryConfiguration configuration, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ActiveDirectoryDirectoryGroup>>([]);

    private Account? Resolve(string identity)
    {
        var parsed = LoginIdentifier.Parse(identity);
        bool Same(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        var candidates = Accounts.Where(x => x.Enabled).ToList();
        if (identity.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return candidates.SingleOrDefault(x => Same(x.Sid, identity));
        if (parsed.IsUpn && candidates.SingleOrDefault(x => Same(x.Upn, parsed.Normalized)) is { } byUpn) return byUpn;
        if (parsed.Domain is not null && !ActiveDirectoryIdentity.DomainMatches(parsed.Domain, DomainName)) return null;
        return candidates.SingleOrDefault(x => Same(x.Sam, parsed.AccountName));
    }

    private ActiveDirectoryDirectoryUser? Describe(Account? account) => account is null ? null : new()
    {
        SamAccountName = account.Sam, UserPrincipalName = account.Upn, DisplayName = account.DisplayName ?? account.Sam,
        Sid = account.Sid, DomainName = DomainName, PasswordLastSetUtc = account.PasswordLastSetUtc
    };

    private void EnsureAvailable()
    {
        if (Unavailable) throw new DirectoryUnavailableException("LDAP://dc01.corp.example is not reachable for svc-bind@corp.example");
    }
}
