using BeRdp.Backend.Data;
using BeRdp.Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace BeRdp.Backend.Services;

/// <summary>
/// Finds the local BeRDP account for a login name. Domain accounts are resolved by the
/// directory itself, which knows every accepted spelling of its own names.
/// </summary>
public static class LoginIdentityResolver
{
    /// <returns>
    /// The local account and whether its exact name was typed. People also type local names as
    /// DOMAIN\name or name@domain; such a name belongs to the directory first.
    /// </returns>
    public static async Task<(User? User, bool IsExact)> FindLocalUserAsync(
        AppDbContext dbContext, string? identifier, CancellationToken cancellationToken)
    {
        var parsed = LoginIdentifier.Parse(identifier);
        var users = await dbContext.Users
            .Where(x => !x.IsActiveDirectoryUser &&
                (x.Username.ToLower() == parsed.Normalized || x.Username.ToLower() == parsed.AccountName))
            .ToListAsync(cancellationToken);
        var exact = users.FirstOrDefault(x => string.Equals(x.Username, parsed.Normalized, StringComparison.OrdinalIgnoreCase));
        return (exact ?? users.FirstOrDefault(), exact is not null);
    }
}

public sealed record LoginIdentifier(
    string Normalized,
    string AccountName,
    string? Domain,
    bool IsUpn)
{
    public static LoginIdentifier Parse(string? identifier)
    {
        var normalized = (identifier ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length == 0)
        {
            return new LoginIdentifier(string.Empty, string.Empty, null, false);
        }

        var atIndex = normalized.LastIndexOf('@');
        if (atIndex > 0)
        {
            return new LoginIdentifier(
                normalized,
                normalized[..atIndex].Trim(),
                normalized[(atIndex + 1)..].Trim(),
                true);
        }

        var separator = normalized.IndexOf('\\');
        if (separator > 0)
        {
            return new LoginIdentifier(
                normalized,
                normalized[(separator + 1)..].Trim(),
                normalized[..separator].Trim(),
                false);
        }

        return new LoginIdentifier(normalized, normalized, null, false);
    }
}
