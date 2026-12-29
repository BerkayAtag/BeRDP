using System.ComponentModel.DataAnnotations;

namespace BeRdp.Backend.Dtos.Requests;

public sealed class VerifyRdpPasswordRequest
{
    [Required]
    [MaxLength(256)]
    public string Password { get; set; } = string.Empty;
}
