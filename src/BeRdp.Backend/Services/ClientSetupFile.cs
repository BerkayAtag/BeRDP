namespace BeRdp.Backend.Services;

/// <summary>
/// The desktop installer offered by the console. It is served only from the installation itself,
/// where writing needs administrator rights, so nobody can put another program in its place.
/// </summary>
public static class ClientSetupFile
{
    public const string Name = "BeRDP.Client.Setup.exe";

    public static string? Find(string contentRoot, bool isDevelopment)
    {
        string[] folders = isDevelopment
            ? [Path.Combine(contentRoot, "installers"), Path.Combine(contentRoot, "..", "installers"),
                Path.Combine(contentRoot, "..", "..", "dist", "installers")]
            : [Path.Combine(contentRoot, "installers"), Path.Combine(contentRoot, "..", "installers")];
        return folders.Select(folder => Path.GetFullPath(Path.Combine(folder, Name))).FirstOrDefault(File.Exists);
    }
}
