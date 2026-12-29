using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace BeRdp.Backend.Services;

/// <summary>Reads the local join information, which needs no network access and does not change while the service runs.</summary>
public sealed class WindowsDomainMembership : IDomainMembership
{
    private readonly Lazy<string?> _domain = new(() => OperatingSystem.IsWindows() ? Read() : null);

    public string? DnsDomainName => _domain.Value;

    [SupportedOSPlatform("windows")]
    private static string? Read()
    {
        const int primaryDomainInfoBasic = 1;
        if (DsRoleGetPrimaryDomainInformation(null, primaryDomainInfoBasic, out var buffer) != 0) return null;
        try
        {
            var info = Marshal.PtrToStructure<PrimaryDomainInfo>(buffer);
            // Roles 0 and 2 are standalone computers in a workgroup.
            if (info.MachineRole is 0 or 2) return null;
            var domain = Marshal.PtrToStringUni(info.DomainNameDns)?.Trim().TrimEnd('.');
            return string.IsNullOrEmpty(domain) ? null : domain.ToLowerInvariant();
        }
        finally
        {
            DsRoleFreeMemory(buffer);
        }
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DsRoleGetPrimaryDomainInformation(string? server, int level, out nint buffer);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern void DsRoleFreeMemory(nint buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct PrimaryDomainInfo
    {
        public int MachineRole;
        public uint Flags;
        public nint DomainNameFlat;
        public nint DomainNameDns;
        public nint DomainForestName;
        public Guid DomainGuid;
    }
}
