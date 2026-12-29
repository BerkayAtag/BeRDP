using System.ComponentModel;
using System.IO;
using System.Net.Http;

namespace BeRdp.Client.Services;

/// <summary>Failures that belong to normal use, such as a lost network, in the user's words.</summary>
public static class ClientError
{
    public static bool IsExpected(Exception error) => error is InvalidOperationException or HttpRequestException or TimeoutException
        or OperationCanceledException or Win32Exception or IOException or UnauthorizedAccessException;

    public static string Describe(Exception error) => error switch
    {
        HttpRequestException => $"BeRDP sunucusuna ulaşılamıyor. Ağ veya VPN bağlantınızı kontrol edin. ({error.Message})",
        TimeoutException or OperationCanceledException => "BeRDP sunucusu zamanında yanıt vermedi. Ağ veya VPN bağlantınızı kontrol edin.",
        _ => error.Message
    };
}
