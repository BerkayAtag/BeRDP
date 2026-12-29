using System.Net;
using System.Net.Http;
using BeRdp.Client.Models;

namespace BeRdp.Client.Services;

/// <summary>The signed-in user. A session that was opened with the Windows account renews itself when it expires.</summary>
public sealed class ClientSession(LoginResponse login, Func<CancellationToken, Task<LoginResponse>>? signInAgain, TimeProvider clock)
{
    private static readonly TimeSpan RenewalInterval = TimeSpan.FromMinutes(1);
    private DateTimeOffset _nextRenewal = DateTimeOffset.MinValue;

    public LoginResponse Login { get; private set; } = login;
    public string Token => Login.Token;
    public bool UsesWindowsAccount => signInAgain is not null;

    /// <summary>Repeats the call once if the session had expired and could be renewed.</summary>
    public async Task<T> CallAsync<T>(Func<string, Task<T>> call, CancellationToken cancellationToken)
    {
        try { return await call(Token); }
        catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            if (!await TryRenewAsync(cancellationToken)) throw;
            return await call(Token);
        }
    }

    public async Task<bool> TryRenewAsync(CancellationToken cancellationToken)
    {
        if (signInAgain is null || clock.GetUtcNow() < _nextRenewal) return false;
        _nextRenewal = clock.GetUtcNow() + RenewalInterval;
        try
        {
            var renewed = await signInAgain(cancellationToken);
            if (renewed.UserId != Login.UserId) return false;
            Login = renewed;
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { return false; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
    }
}
