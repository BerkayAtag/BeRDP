using BeRdp.Client.Models;

namespace BeRdp.Client.RdpSignIn;

public sealed record RdpTarget(Guid MachineId, string Name, string Host, int Port);

public sealed record RdpPasswordAnswer(RdpLogin Login, bool Remember);

/// <param name="Notice">Tells the user why automatic sign-in was not possible.</param>
/// <param name="Closed">Completes when the Remote Desktop window is closed.</param>
public sealed record RdpConnection(RdpSignInRoute Route, string? Notice, Task Closed);

/// <summary>Opens a machine and signs the user in: with the Windows session, or by entering the saved password.</summary>
/// <param name="start">Starts mstsc. The task ends when its window is closed.</param>
public sealed class RdpConnector(
    RdpPasswordStore passwords, RdpCredentialLeases leases, Func<string, RdpHostPolicy> policyFor, Func<RdpLaunch, Task> start)
{
    /// <param name="isWindowsUser">Whether the BeRDP user is the one signed in to Windows.</param>
    /// <param name="askPassword">Asks for a password that is not saved yet; null means that the user cancelled.</param>
    /// <returns>Null if the user cancelled.</returns>
    public RdpConnection? Connect(
        RdpTarget target, RdpAccount account, bool isWindowsUser, MachineRdpLocalResourceOptions options,
        IReadOnlyList<RdpMonitorViewModel> monitors, Func<RdpTarget, RdpAccount, RdpPasswordAnswer?> askPassword)
    {
        var (route, notice) = RdpSignInPlanner.Choose(options.SignInMethod, target.Host,
            isWindowsUser && !passwords.HasOtherAccount(target.MachineId), policyFor(target.Host));
        // What the user saved in Windows for this host is used by Windows itself.
        if (route == RdpSignInRoute.Password && leases.IsManagedByUser(target.Host)) route = RdpSignInRoute.Windows;

        var username = account.Username;
        IDisposable? lease = null;
        if (route == RdpSignInRoute.Password)
        {
            var login = passwords.Find(target.MachineId, account);
            if (login is null)
            {
                if (askPassword(target, account) is not { } answer) return null;
                login = answer.Login;
                passwords.Save(target.MachineId, login, account, answer.Remember);
            }
            username = login.Username;
            lease = leases.TryAcquire(target.Host, target.Port, login);
            if (lease is null)
            {
                (route, notice) = (RdpSignInRoute.Prompt, "Windows bu bilgisayarda parola kaydına izin vermiyor. Parolanızı Windows soracak.");
            }
        }

        try
        {
            var launch = RdpLaunch.Create(target.Host, target.Port, options, monitors, route, username);
            var connection = new RdpConnection(route, notice, ReleaseAfterAsync(start(launch), lease));
            lease = null;
            return connection;
        }
        finally { lease?.Dispose(); }
    }

    private static async Task ReleaseAfterAsync(Task running, IDisposable? lease)
    {
        try { await running; }
        finally { lease?.Dispose(); }
    }
}
