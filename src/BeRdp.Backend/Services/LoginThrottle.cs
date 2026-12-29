using System.Net;

namespace BeRdp.Backend.Services;

/// <summary>
/// Limits password guessing per account. A single address runs out quickly, while the
/// higher account-wide limit keeps one attacker from locking an account for everyone.
/// </summary>
public sealed class LoginThrottle(TimeProvider clock)
{
    private const int LimitPerAddress = 5;
    private const int LimitPerAccount = 25;
    private const int PruneAbove = 5_000;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Counter> _counters = new(StringComparer.Ordinal);

    public static string Describe(TimeSpan retryAfter) =>
        $"Çok fazla hatalı deneme yapıldı. {Math.Max(1, (int)Math.Ceiling(retryAfter.TotalMinutes))} dakika sonra yeniden deneyin.";

    /// <summary>Counts the attempt as failed until <see cref="Succeed"/> or <see cref="Cancel"/> says otherwise.</summary>
    public bool TryBegin(string? identifier, IPAddress? address, out TimeSpan retryAfter)
    {
        var (account, accountAtAddress) = Keys(identifier, address);
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (_counters.Count > PruneAbove)
            {
                foreach (var expired in _counters.Where(x => x.Value.Ends <= now).Select(x => x.Key).ToList()) _counters.Remove(expired);
            }

            retryAfter = Remaining(account, LimitPerAccount, now);
            var atAddress = Remaining(accountAtAddress, LimitPerAddress, now);
            if (atAddress > retryAfter) retryAfter = atAddress;
            if (retryAfter > TimeSpan.Zero) return false;

            Add(account, 1, now);
            Add(accountAtAddress, 1, now);
            return true;
        }
    }

    public void Succeed(string? identifier, IPAddress? address)
    {
        var (account, accountAtAddress) = Keys(identifier, address);
        lock (_gate)
        {
            _counters.Remove(accountAtAddress);
            // Guesses from other addresses still count; only this attempt is taken back.
            Add(account, -1, clock.GetUtcNow());
        }
    }

    public void Cancel(string? identifier, IPAddress? address)
    {
        var (account, accountAtAddress) = Keys(identifier, address);
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            Add(account, -1, now);
            Add(accountAtAddress, -1, now);
        }
    }

    // Every spelling of a name shares one counter, and unknown names are counted like known ones.
    private static (string Account, string AccountAtAddress) Keys(string? identifier, IPAddress? address)
    {
        var account = LoginIdentifier.Parse(identifier).AccountName;
        return (account, $"{account}\n{address?.MapToIPv6().ToString() ?? "unknown"}");
    }

    private TimeSpan Remaining(string key, int limit, DateTimeOffset now) =>
        _counters.TryGetValue(key, out var counter) && counter.Ends > now && counter.Failures >= limit
            ? counter.Ends - now
            : TimeSpan.Zero;

    private void Add(string key, int amount, DateTimeOffset now)
    {
        var active = _counters.TryGetValue(key, out var counter) && counter.Ends > now;
        var failures = (active ? counter.Failures : 0) + amount;
        if (failures <= 0) _counters.Remove(key);
        else _counters[key] = new Counter(failures, active ? counter.Ends : now + Window);
    }

    private readonly record struct Counter(int Failures, DateTimeOffset Ends);
}
