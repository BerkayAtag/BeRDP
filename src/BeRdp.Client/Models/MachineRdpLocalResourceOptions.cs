using System.Text.Json.Serialization;
using BeRdp.Client.RdpSignIn;

namespace BeRdp.Client.Models;

public sealed class MachineRdpLocalResourceOptions
{
    public RdpSignInMethod SignInMethod { get; set; }
    /// <summary>The only sign-in setting of release 1.8.0. It is still read, but no longer written.</summary>
    public bool UseRemoteCredentialGuard { set { if (value) SignInMethod = RdpSignInMethod.WindowsSession; } }
    public bool UseAllMonitors { get; set; }
    public List<int> SelectedMonitorIds { get; set; } = [];
    public List<string> SelectedMonitorDevices { get; set; } = [];
    public bool UseCustomResolution { get; set; }
    public int DesktopWidth { get; set; } = 1920;
    public int DesktopHeight { get; set; } = 1080;
    /// <summary>Null in the files of release 1.8.0, where changing a device was the only way to choose.</summary>
    public bool? UseCustomDevices { get; set; }
    public bool RedirectClipboard { get; set; } = true;
    public bool RedirectPrinters { get; set; }
    public bool RedirectSmartCards { get; set; }
    public bool RedirectDrives { get; set; }
    public bool RedirectComPorts { get; set; }
    public bool RedirectPnPDevices { get; set; }

    /// <summary>Otherwise the devices follow the Remote Desktop settings of Windows.</summary>
    [JsonIgnore]
    public bool HasCustomDevices => UseCustomDevices ??
        (!RedirectClipboard || RedirectPrinters || RedirectSmartCards || RedirectDrives || RedirectComPorts || RedirectPnPDevices);

    public MachineRdpLocalResourceOptions Clone()
    {
        var copy = (MachineRdpLocalResourceOptions)MemberwiseClone();
        copy.SelectedMonitorIds = [.. SelectedMonitorIds ?? []];
        copy.SelectedMonitorDevices = [.. SelectedMonitorDevices ?? []];
        return copy;
    }
}
