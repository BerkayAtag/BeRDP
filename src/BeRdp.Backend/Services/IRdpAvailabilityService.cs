namespace BeRdp.Backend.Services;

public interface IRdpAvailabilityService
{
    Task<bool> IsAvailableAsync(string ipAddress, int port, CancellationToken cancellationToken);

    /// <summary>The current IP address of a computer name, or null when DNS does not know it.</summary>
    Task<string?> FindAddressAsync(string hostName, CancellationToken cancellationToken);
}
