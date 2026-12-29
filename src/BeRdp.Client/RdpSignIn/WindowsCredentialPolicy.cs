using System.Diagnostics;
using System.IO.Enumeration;
using System.Net;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BeRdp.Client.RdpSignIn;

public enum SavedPasswordSupport { Allowed, Forbidden, NeedsHostName }

/// <summary>What Windows does with the user's credentials when it connects to one host.</summary>
public sealed record RdpHostPolicy(bool RequiresProtectedDelegation, bool DelegatesWindowsSession, SavedPasswordSupport SavedPassword);

/// <summary>
/// Reads the organization's rules for passing credentials to remote computers (Computer Configuration, System,
/// Credentials Delegation), so that nobody types a password that Windows would then refuse to use. It never changes them.
/// </summary>
public sealed class WindowsCredentialPolicy(RegistryKey machine, RegistryKey user, bool isDomainJoined, bool hasCredentialGuard)
{
    private const string Delegation = @"SOFTWARE\Policies\Microsoft\Windows\CredentialsDelegation";
    private const string TerminalServices = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";

    public static RdpHostPolicy Read(string host) =>
        new WindowsCredentialPolicy(Registry.LocalMachine, Registry.CurrentUser, IsDomainJoined(), HasCredentialGuard()).For(host);

    public RdpHostPolicy For(string host)
    {
        // Kerberos proves who a computer name belongs to. For an address only NTLM is left, which has stricter rules of its own.
        var isName = !IPAddress.TryParse(host, out _);
        var target = "TERMSRV/" + host;
        return new RdpHostPolicy(
            RequiresProtectedDelegation: Value("RestrictedRemoteAdministration") == 1,
            DelegatesWindowsSession: !hasCredentialGuard && !IsListed("DenyDefaultCredentials", target) &&
                IsListed(isName ? "AllowDefaultCredentials" : "AllowDefCredentialsWhenNTLMOnly", target),
            SavedPassword: SavedPassword(target, isName));
    }

    private SavedPasswordSupport SavedPassword(string target, bool isName)
    {
        if (IsPasswordSavingDisabled(machine) || IsPasswordSavingDisabled(user) || IsListed("DenySavedCredentials", target))
        {
            return SavedPasswordSupport.Forbidden;
        }
        // The Windows default covers every computer name, but addresses only outside a domain.
        if (isName)
        {
            return IsAllowed("AllowSavedCredentials", "ConcatenateDefaults_AllowSaved", target, byDefault: true)
                ? SavedPasswordSupport.Allowed : SavedPasswordSupport.Forbidden;
        }
        return IsAllowed("AllowSavedCredentialsWhenNTLMOnly", "ConcatenateDefaults_AllowSavedNTLMOnly", target, byDefault: !isDomainJoined)
            ? SavedPasswordSupport.Allowed : SavedPasswordSupport.NeedsHostName;
    }

    private bool IsAllowed(string policy, string extendsDefault, string target, bool byDefault) => Value(policy) switch
    {
        null => byDefault,
        1 => IsListed(policy, target) || (byDefault && Value(extendsDefault) == 1),
        _ => false
    };

    private bool IsListed(string policy, string target)
    {
        if (Value(policy) != 1) return false;
        using var list = machine.OpenSubKey($@"{Delegation}\{policy}");
        return list is not null && list.GetValueNames().Any(name => list.GetValue(name) is string pattern &&
            FileSystemName.MatchesSimpleExpression(pattern.Trim(), target, ignoreCase: true));
    }

    private int? Value(string name)
    {
        using var key = machine.OpenSubKey(Delegation);
        return key?.GetValue(name) as int?;
    }

    private static bool IsPasswordSavingDisabled(RegistryKey root)
    {
        using var key = root.OpenSubKey(TerminalServices);
        return key?.GetValue("DisablePasswordSaving") is 1;
    }

    private static bool HasCredentialGuard()
    {
        // The isolated part of the Windows sign-in service exists only while Credential Guard runs.
        var processes = Process.GetProcessesByName("LsaIso");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    private static bool IsDomainJoined()
    {
        const int domain = 3;
        if (NetGetJoinInformation(null, out var name, out var status) != 0) return false;
        NetApiBufferFree(name);
        return status == domain;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int NetGetJoinInformation(string? server, out nint name, out int status);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern int NetApiBufferFree(nint buffer);
}
