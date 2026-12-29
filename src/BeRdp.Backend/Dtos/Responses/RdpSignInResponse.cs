namespace BeRdp.Backend.Dtos.Responses;

public sealed class RdpSignInResponse
{
    /// <summary>Windows user name for Remote Desktop, or null for a local BeRDP account.</summary>
    public string? Username { get; init; }
    /// <summary>Opaque value that changes whenever the domain password changes.</summary>
    public string? PasswordVersion { get; init; }
    /// <summary>Lets the client compare the account with the one that is signed in to Windows.</summary>
    public string? Sid { get; init; }
}
