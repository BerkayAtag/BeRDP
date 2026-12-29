using System.ComponentModel.DataAnnotations;

namespace BeRdp.Backend.Dtos.Requests;

public class CreateMachineRequest
{
    /// <summary>Shown to users; the computer name is used when it is left empty.</summary>
    [MaxLength(128)]
    public string? Name { get; set; }

    /// <summary>Computer name or IP address. The other one is looked up by the server.</summary>
    [MaxLength(253)]
    public string? Address { get; set; }

    /// <summary>Used only without <see cref="Address"/>, by callers that already know both values.</summary>
    [MaxLength(45)]
    public string? IpAddress { get; set; }
    [MaxLength(253)]
    public string? RdpHostName { get; set; }

    [Range(1, 65535)]
    public int RdpPort { get; set; } = 3389;

    public List<Guid> EntitledUserIds { get; set; } = [];
    public List<EntitledAdGroupRequest> EntitledAdGroups { get; set; } = [];
}
