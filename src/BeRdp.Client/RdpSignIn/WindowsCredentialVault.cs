using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace BeRdp.Client.RdpSignIn;

/// <summary>
/// Windows Credential Manager, where Windows encrypts the entries for the signed-in user. Remote Desktop reads
/// generic entries named TERMSRV/host there, also while Credential Guard is on.
/// </summary>
public sealed class WindowsCredentialVault : ICredentialVault
{
    private const uint Generic = 1;
    private const uint UntilSignOut = 1;
    private const uint OnThisComputer = 2;
    private const int NotFound = 1168;
    // The policy "Do not allow storage of passwords and credentials for network authentication" also ends here.
    private const int NoCredentialSet = 1312;

    public VaultCredential? Read(string target)
    {
        if (!CredRead(target, Generic, 0, out var pointer))
        {
            return IsMissing(out var error) ? null : throw new Win32Exception(error, "Windows kimlik bilgisi okunamadı.");
        }
        try { return ToCredential(Marshal.PtrToStructure<NativeCredential>(pointer)); }
        finally { CredFree(pointer); }
    }

    public IReadOnlyList<VaultCredential> List(string filter)
    {
        if (!CredEnumerate(filter, 0, out var count, out var pointer))
        {
            return IsMissing(out var error) ? [] : throw new Win32Exception(error, "Windows kimlik bilgileri listelenemedi.");
        }
        try
        {
            var entries = new List<VaultCredential>();
            for (var index = 0; index < count; index++)
            {
                var entry = Marshal.PtrToStructure<NativeCredential>(Marshal.ReadIntPtr(pointer, index * nint.Size));
                if (entry.Type == Generic) entries.Add(ToCredential(entry));
            }
            return entries;
        }
        finally { CredFree(pointer); }
    }

    public bool Write(VaultCredential credential)
    {
        var password = Encoding.Unicode.GetBytes(credential.Password);
        var blob = Marshal.AllocHGlobal(password.Length);
        try
        {
            Marshal.Copy(password, 0, blob, password.Length);
            var native = new NativeCredential
            {
                Type = Generic,
                TargetName = credential.Target,
                Comment = credential.Comment,
                UserName = credential.Username,
                Blob = blob,
                BlobSize = (uint)password.Length,
                Persist = credential.Persistent ? OnThisComputer : UntilSignOut
            };
            if (CredWrite(ref native, 0)) return true;
            return IsMissing(out var error) ? false : throw new Win32Exception(error, "Windows kimlik bilgisi kaydedilemedi.");
        }
        finally
        {
            Array.Clear(password);
            Marshal.Copy(password, 0, blob, password.Length);
            Marshal.FreeHGlobal(blob);
        }
    }

    public void Delete(string target)
    {
        if (!CredDelete(target, Generic, 0) && !IsMissing(out var error))
        {
            throw new Win32Exception(error, "Windows kimlik bilgisi silinemedi.");
        }
    }

    private static bool IsMissing(out int error)
    {
        error = Marshal.GetLastWin32Error();
        return error is NotFound or NoCredentialSet;
    }

    private static VaultCredential ToCredential(NativeCredential native)
    {
        var password = new byte[native.BlobSize];
        if (password.Length > 0) Marshal.Copy(native.Blob, password, 0, password.Length);
        try
        {
            return new VaultCredential(native.TargetName ?? "", native.UserName ?? "", Encoding.Unicode.GetString(password),
                native.Comment, native.Persist != UntilSignOut);
        }
        finally { Array.Clear(password); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string? TargetName;
        public string? Comment;
        public long LastWritten;
        public uint BlobSize;
        public nint Blob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out nint credential);

    [DllImport("advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredEnumerate(string filter, uint flags, out int count, out nint credentials);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref NativeCredential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint buffer);
}
