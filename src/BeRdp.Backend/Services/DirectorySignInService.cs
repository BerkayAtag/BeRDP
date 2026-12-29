using BeRdp.Backend.Data;
using BeRdp.Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace BeRdp.Backend.Services;

/// <summary>The BeRDP account of a verified domain account, or the reason it may not come in.</summary>
public sealed record DirectorySignInResult(User? User, IReadOnlyList<string> Groups, string? Refusal);

/// <summary>
/// Turns a domain account whose password or Kerberos ticket was already verified into a BeRDP
/// account. The Windows security ID decides who it is; names can change or be given to someone else.
/// </summary>
public sealed class DirectorySignInService(
    AppDbContext dbContext,
    IActiveDirectoryService directory,
    UserAuthorizationService authorization,
    ILogger<DirectorySignInService> logger)
{
    private const string NoAccess =
        "Hesabınız doğrulandı, ancak BeRDP'de size açık bir makine yok. Erişim için BT yöneticinize başvurun.";
    private const string NameTaken =
        "Kullanıcı adınız BeRDP'de eski bir hesaba ait görünüyor. BT yöneticiniz eski kaydı sildikten sonra yeniden giriş yapın.";

    public async Task<DirectorySignInResult> SignInAsync(
        ActiveDirectoryDirectoryUser account, ActiveDirectoryConfiguration configuration, CancellationToken cancellationToken)
    {
        var sid = account.Sid ?? throw new InvalidOperationException("AD hesabının güvenlik kimliği (SID) okunamadı.");
        var groups = await directory.GetUserGroupNamesAsync(sid, configuration, cancellationToken);
        var user = await dbContext.Users.SingleOrDefaultAsync(x => x.Sid == sid, cancellationToken) ??
            await FindImportedAsync(account, cancellationToken);
        if (user is null)
        {
            if (!await HasGrantAsync(groups, cancellationToken))
            {
                logger.LogInformation("Domain account {Sid} has no BeRDP grant.", sid);
                return new DirectorySignInResult(null, groups, NoAccess);
            }

            user = new User { Username = UsernameOf(account), IsActiveDirectoryUser = true };
            if (await IsNameTakenAsync(user, cancellationToken))
            {
                logger.LogWarning("Domain account {Sid} uses a name that belongs to another BeRDP account.", sid);
                return new DirectorySignInResult(null, groups, NameTaken);
            }

            dbContext.Users.Add(user);
            logger.LogInformation("Domain account {Sid} signed in for the first time through a group grant.", sid);
        }

        await RefreshAsync(user, account, sid, cancellationToken);
        return new DirectorySignInResult(user, groups, null);
    }

    /// <summary>Accounts added before the security ID was stored, or by hand, are tied to it at the first sign-in.</summary>
    private async Task<User?> FindImportedAsync(ActiveDirectoryDirectoryUser account, CancellationToken cancellationToken)
    {
        var sam = account.SamAccountName.ToLowerInvariant();
        var upn = account.UserPrincipalName?.ToLowerInvariant();
        var suffix = "\\" + sam;
        var candidates = await dbContext.Users
            .Where(x => x.IsActiveDirectoryUser && x.Sid == null)
            .Where(x => x.Username.ToLower() == sam || x.Username.ToLower().EndsWith(suffix) ||
                (upn != null && (x.Username.ToLower() == upn || (x.UserPrincipalName != null && x.UserPrincipalName.ToLower() == upn))))
            .ToListAsync(cancellationToken);
        var matches = candidates.Where(x => ActiveDirectoryIdentity.Matches(x, account)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private async Task<bool> HasGrantAsync(IReadOnlyList<string> groups, CancellationToken cancellationToken) =>
        await MachineAccess.GrantedTo(dbContext.MachineAdGroupEntitlements, groups).AnyAsync(cancellationToken) ||
        await authorization.IsAdminAsync(new User { IsActiveDirectoryUser = true }, groups, cancellationToken);

    private async Task RefreshAsync(User user, ActiveDirectoryDirectoryUser account, string sid, CancellationToken cancellationToken)
    {
        user.Sid = sid;
        user.DisplayName = account.DisplayName.Length > 128 ? account.DisplayName[..128] : account.DisplayName;
        user.DomainName = account.DomainName;
        user.UserPrincipalName = account.UserPrincipalName?.ToLowerInvariant();
        var username = user.Username;
        if (username.Contains('\\') && !string.Equals(username, UsernameOf(account), StringComparison.OrdinalIgnoreCase))
        {
            user.Username = UsernameOf(account);
            // Another account may still hold the new name until its own owner signs in.
            if (await IsNameTakenAsync(user, cancellationToken)) user.Username = username;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private Task<bool> IsNameTakenAsync(User user, CancellationToken cancellationToken) =>
        dbContext.Users.AnyAsync(x => x.Username == user.Username && x.Id != user.Id, cancellationToken);

    private static string UsernameOf(ActiveDirectoryDirectoryUser account) =>
        $"{account.DomainName}\\{account.SamAccountName}".ToLowerInvariant();
}
