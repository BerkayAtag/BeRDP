namespace BeRdp.Backend.Services;

/// <summary>The Active Directory domain this server is joined to, or null.</summary>
public interface IDomainMembership
{
    string? DnsDomainName { get; }
}
