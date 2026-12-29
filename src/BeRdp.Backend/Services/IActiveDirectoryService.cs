namespace BeRdp.Backend.Services;

/// <summary>
/// Reads and verifies accounts in the configured domain. A missing, disabled or expired account is
/// null; an unreachable or misconfigured directory is an <see cref="InvalidOperationException"/>.
/// </summary>
public interface IActiveDirectoryService
{
    Task<ActiveDirectoryDirectoryUser?> FindBySidAsync(
        string sid,
        ActiveDirectoryConfiguration configuration,
        CancellationToken cancellationToken);

    /// <summary>Returns the account when the password is correct.</summary>
    /// <param name="identity">A plain name, DOMAIN\name, user@domain or a security ID.</param>
    Task<ActiveDirectoryDirectoryUser?> AuthenticateAsync(
        string identity,
        string password,
        ActiveDirectoryConfiguration configuration,
        CancellationToken cancellationToken);

    Task TestConnectionAsync(
        ActiveDirectoryConfiguration configuration,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ActiveDirectoryDirectoryUser>> SearchUsersAsync(
        string query,
        int limit,
        ActiveDirectoryConfiguration configuration,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ActiveDirectoryDirectoryGroup>> SearchGroupsAsync(
        string query,
        int limit,
        ActiveDirectoryConfiguration configuration,
        CancellationToken cancellationToken);

    /// <summary>Throws when the account is missing, disabled or expired, so that a session check fails closed.</summary>
    Task<IReadOnlyList<string>> GetUserGroupNamesAsync(
        string identity,
        ActiveDirectoryConfiguration configuration,
        CancellationToken cancellationToken);
}
