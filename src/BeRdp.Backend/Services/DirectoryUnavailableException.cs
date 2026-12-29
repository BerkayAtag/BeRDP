namespace BeRdp.Backend.Services;

/// <summary>The directory gave no answer. This says nothing about the account that was asked for.</summary>
public sealed class DirectoryUnavailableException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException)
{
    /// <summary>What a caller is told. The details stay in the log of the server.</summary>
    public static object Answer => new
    {
        code = "directory_unavailable",
        message = "Şirket dizinine şu anda ulaşılamıyor. Biraz sonra yeniden deneyin; sürerse BT yöneticinize haber verin."
    };
}
