using System.DirectoryServices.AccountManagement;

namespace BeRdp.Backend.Services;

/// <summary>
/// The names under which a directory group can satisfy a BeRDP grant. Only sAMAccountName is
/// unique in a domain; a display name can be copied by anyone who may create a group.
/// </summary>
public static class ActiveDirectoryGroupNames
{
    public static IEnumerable<string> For(string? samAccountName, string? distinguishedName, string configuredDomain)
    {
        var domain = DomainOf(distinguishedName);
        if (string.IsNullOrWhiteSpace(samAccountName) || domain.Length == 0) yield break;
        var name = samAccountName.Trim().ToLowerInvariant();
        yield return $"{domain}\\{name}";
        // A grant without a domain means the domain BeRDP is connected to.
        if (string.Equals(domain, configuredDomain.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase)) yield return name;
    }

    /// <summary>
    /// Leaves out entries that Windows cannot match to one group, such as the old security ID that a domain migration
    /// keeps on an account. They cannot carry a grant either. Any other error still means that the answer is missing.
    /// </summary>
    public static IEnumerable<T> Readable<T>(IEnumerable<T> groups)
    {
        using var entries = groups.GetEnumerator();
        while (entries.MoveNext())
        {
            T group;
            try { group = entries.Current; }
            catch (Exception ex) when (ex is NoMatchingPrincipalException or MultipleMatchesException) { continue; }
            yield return group;
        }
    }

    // Only the closing DC= parts name the domain; a group name may itself contain an escaped ",DC=" text.
    private static string DomainOf(string? distinguishedName) =>
        string.Join('.', (ActiveDirectoryLdapPath.SplitComponents(distinguishedName ?? string.Empty) ?? [])
            .Reverse()
            .TakeWhile(part => part.StartsWith("DC=", StringComparison.OrdinalIgnoreCase))
            .Reverse()
            .Select(part => part[3..])).ToLowerInvariant();
}
