using System.Text.Json.Serialization;

namespace BeRdp.Client.RdpSignIn;

/// <summary>What the user chose for a machine.</summary>
[JsonConverter(typeof(RdpSignInMethodConverter))]
public enum RdpSignInMethod
{
    /// <summary>The Windows session where Windows can pass it on, otherwise the saved password. An account saved for one machine wins.</summary>
    Automatic,
    /// <summary>Only the Windows session, protected by Remote Credential Guard. No password is sent.</summary>
    WindowsSession,
    AlwaysAsk
}

public sealed class RdpSignInMethodConverter() : JsonStringEnumConverter<RdpSignInMethod>(System.Text.Json.JsonNamingPolicy.CamelCase);

/// <summary>What happens for one connection.</summary>
public enum RdpSignInRoute
{
    /// <summary>Windows signs in by itself; BeRDP adds nothing.</summary>
    Windows,
    RemoteGuard,
    /// <summary>BeRDP enters the password.</summary>
    Password,
    /// <summary>Windows asks the user.</summary>
    Prompt
}

public sealed record RdpSignInPlan(RdpSignInRoute Route, string? Notice = null);

public static class RdpSignInPlanner
{
    /// <param name="isWindowsUser">Whether the connection is meant for the person signed in to Windows.</param>
    public static RdpSignInPlan Choose(RdpSignInMethod method, string host, bool isWindowsUser, RdpHostPolicy policy)
    {
        if (method == RdpSignInMethod.AlwaysAsk) return new(RdpSignInRoute.Prompt);
        if (method == RdpSignInMethod.WindowsSession)
        {
            // Kerberos needs the full name. Anything else would end in a password prompt that the user wanted to avoid.
            return Uri.CheckHostName(host) == UriHostNameType.Dns && host.Contains('.')
                ? new(RdpSignInRoute.RemoteGuard)
                : throw new InvalidOperationException(
                    "Windows oturumunuzla giriş için makinenin tam bilgisayar adı gerekir. Yöneticinizden makineyi adıyla kaydetmesini isteyin veya makine ayarlarından otomatik girişi seçin.");
        }
        if (policy.RequiresProtectedDelegation) return new(RdpSignInRoute.Windows);
        if (isWindowsUser && policy.DelegatesWindowsSession) return new(RdpSignInRoute.Windows);
        return policy.SavedPassword switch
        {
            SavedPasswordSupport.Allowed => new(RdpSignInRoute.Password),
            SavedPasswordSupport.NeedsHostName => new(RdpSignInRoute.Prompt,
                "Bu makine IP adresiyle kayıtlı. Windows kayıtlı parolayı IP adresine göndermediği için parolanızı kendisi soracak. Yöneticiniz makineyi bilgisayar adıyla kaydederse giriş otomatik olur."),
            _ => new(RdpSignInRoute.Prompt,
                "Kurumunuzun Windows politikası bu makine için kayıtlı parola kullanımına izin vermiyor. Parolanızı Windows soracak.")
        };
    }
}
