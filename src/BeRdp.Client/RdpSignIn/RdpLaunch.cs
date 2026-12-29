using BeRdp.Client.Models;
using BeRdp.Client.Services;

namespace BeRdp.Client.RdpSignIn;

/// <summary>
/// The command line of mstsc. Windows shows a security question for every .rdp file, so a file is written only
/// for choices that the command line does not know: devices, and which screens to use.
/// </summary>
/// <param name="Profile">Content of the .rdp file, or null.</param>
public sealed record RdpLaunch(IReadOnlyList<string> Arguments, string? Profile)
{
    /// <param name="username">Only used in a file, where it has to match the saved password.</param>
    public static RdpLaunch Create(
        string host, int port, MachineRdpLocalResourceOptions options, IReadOnlyList<RdpMonitorViewModel> monitors,
        RdpSignInRoute route, string? username)
    {
        var endpoint = RdpProfileWriter.Endpoint(host, port);
        string[] signIn = route switch
        {
            RdpSignInRoute.RemoteGuard => ["/remoteGuard"],
            RdpSignInRoute.Prompt => ["/prompt"],
            _ => []
        };
        if (!options.HasCustomDevices && DisplaySwitches(options, monitors) is { } display)
        {
            return new RdpLaunch(["/v:" + endpoint, .. display, .. signIn], null);
        }
        var name = route is RdpSignInRoute.Password or RdpSignInRoute.Prompt ? username : null;
        return new RdpLaunch(signIn, RdpProfileWriter.Build(host, port, name, options, monitors, route == RdpSignInRoute.Prompt));
    }

    private static string[]? DisplaySwitches(MachineRdpLocalResourceOptions options, IReadOnlyList<RdpMonitorViewModel> monitors)
    {
        var hasChoice = options.UseAllMonitors || options.UseCustomResolution ||
            options.SelectedMonitorDevices is { Count: > 0 } || options.SelectedMonitorIds is { Count: > 0 };
        if (!hasChoice) return ["/f"];

        var selected = RdpDisplaySettings.Resolve(options, monitors);
        RdpDisplaySettings.ValidateSelection(options, selected);
        if (options.UseAllMonitors) return ["/f", "/multimon"];
        // mstsc opens on the main screen; only a file can send it to another one.
        if (selected is not [{ IsPrimary: true }]) return null;
        return options.UseCustomResolution ? [$"/w:{options.DesktopWidth}", $"/h:{options.DesktopHeight}"] : ["/f"];
    }
}
