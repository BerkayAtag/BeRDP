namespace BeRdp.Backend.Services;

/// <summary>
/// Browser origins that may call the API with credentials. A clear-text origin on the
/// network could be changed in transit, so only HTTPS and this computer are accepted.
/// </summary>
public static class ClientOrigins
{
    public static (IReadOnlyList<string> Allowed, IReadOnlyList<string> Rejected) Split(IEnumerable<string?> configured)
    {
        var allowed = new List<string>();
        var rejected = new List<string>();
        foreach (var origin in configured.Select(x => x?.Trim()).OfType<string>().Where(x => x.Length > 0)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var secure = Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));
            (secure ? allowed : rejected).Add(origin);
        }

        return (allowed, rejected);
    }
}
