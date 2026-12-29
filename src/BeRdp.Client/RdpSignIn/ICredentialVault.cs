namespace BeRdp.Client.RdpSignIn;

/// <summary>One entry of the Windows Credential Manager. A class and not a record, so that the password is never printed.</summary>
public sealed class VaultCredential(string target, string username, string password, string? comment, bool persistent)
{
    public string Target { get; } = target;
    public string Username { get; } = username;
    public string Password { get; } = password;
    public string? Comment { get; } = comment;
    /// <summary>Otherwise Windows forgets the entry when the user signs out.</summary>
    public bool Persistent { get; } = persistent;
}

public interface ICredentialVault
{
    VaultCredential? Read(string target);
    /// <param name="filter">The start of the names, followed by an asterisk.</param>
    IReadOnlyList<VaultCredential> List(string filter);
    /// <summary>Returns false if Windows does not let this user store credentials.</summary>
    bool Write(VaultCredential credential);
    void Delete(string target);
}
