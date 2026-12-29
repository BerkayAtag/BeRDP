using System.Net;
using System.Net.Http;
using BeRdp.Client.Models;

namespace BeRdp.Client.Services;

/// <summary>The signed-in user. A session that was opened with the Windows account renews itself when it expires.</summary>
public sealed class ClientSession(LoginResponse login, Func<CancellationToken, Task<LoginResponse>>? signInAgain, TimeProvider clock)
{
    private static readonly TimeSpan RenewalInterval = TimeSpan.FromMinutes(1);
    private DateTimeOffset _nextRenewal = DateTimeOffset.MinValue;
    private Task<bool> _renewal = Task.FromResult(false);

    public LoginResponse Login { get; private set; } = login;
    public string Token => Login.Token;
    public bool UsesWindowsAccount => signInAgain is not null;

    /// <summary>Repeats the call once if the session had expired and could be renewed.</summary>
    public async Task<T> CallAsync<T>(Func<string, Task<T>> call, CancellationToken cancellationToken)
    {
        var token = Token;
        try { return await call(token); }
        catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Another call may have renewed the session while this one was on its way.
            if (token == Token && !await TryRenewAsync(cancellationToken)) throw;
            return await call(Token);
        }
    }

    /// <summary>Calls that meet the expired session at the same time share one renewal. Cancelling ends only the waiting of this call.</summary>
    public Task<bool> TryRenewAsync(CancellationToken cancellationToken)
    {
        if (_renewal.IsCompleted)
        {
            if (signInAgain is null || clock.GetUtcNow() < _nextRenewal) return Task.FromResult(false);
            _nextRenewal = clock.GetUtcNow() + RenewalInterval;
            _renewal = RenewAsync(signInAgain);
        }
        return _renewal.WaitAsync(cancellationToken);
    }

    private async Task<bool> RenewAsync(Func<CancellationToken, Task<LoginResponse>> signIn)
    {
        try
        {
            var renewed = await signIn(CancellationToken.None);
            if (renewed.UserId != Login.UserId) return false;
            Login = renewed;
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or OperationCanceledException) { return false; }
    }
}
