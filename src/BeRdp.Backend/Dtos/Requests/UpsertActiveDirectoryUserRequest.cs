using System.ComponentModel.DataAnnotations;

namespace BeRdp.Backend.Dtos.Requests;

public class UpsertActiveDirectoryUserRequest
{
    [Required]
    [MaxLength(128)]
    public string SamAccountName { get; set; } = string.Empty;

    [Required]
    [MaxLength(128)]
    public string DisplayName { get; set; } = string.Empty;

    [MaxLength(128)]
    public string DomainName { get; set; } = string.Empty;

    [MaxLength(256)]
    public string? UserPrincipalName { get; set; }

    /// <summary>Windows security ID from the directory search; it stays the same when the user is renamed.</summary>
    [MaxLength(184)]
    public string? Sid { get; set; }

    public bool IsAdmin { get; set; }
}
