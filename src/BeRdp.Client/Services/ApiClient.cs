using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BeRdp.Client.Models;
using BeRdp.Client.RdpSignIn;

namespace BeRdp.Client.Services;

public sealed class ApiException(HttpStatusCode statusCode, string message, string? code = null) : InvalidOperationException(message)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public string? Code { get; } = code;
}

public sealed class ApiClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly HttpClient _httpClient;
    private readonly Func<string, CancellationToken, Task<byte[]>> _createWindowsTicket;
    public Uri BaseAddress => _httpClient.BaseAddress!;

    public ApiClient(string baseUrl) : this(baseUrl, new HttpClientHandler { AllowAutoRedirect = false }, WindowsSso.CreateTicketAsync) { }

    public ApiClient(string baseUrl, HttpMessageHandler handler, Func<string, CancellationToken, Task<byte[]>> createWindowsTicket)
    {
        _createWindowsTicket = createWindowsTicket;
        _httpClient = new HttpClient(handler)
        {
            BaseAddress = BackendAddressStore.Validate(baseUrl),
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    public async Task<LoginResponse> LoginAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsJsonAsync("login", new { username, password }, cancellationToken);
        var result = await ReadResponse<LoginResponse>(response, cancellationToken);
        if (result.UserId == Guid.Empty || string.IsNullOrEmpty(result.Token))
        {
            throw new InvalidOperationException("Sunucu geçerli bir oturum döndürmedi.");
        }

        return result;
    }

    public async Task<LoginResponse> LoginWithWindowsAsync(CancellationToken cancellationToken = default)
    {
        var ticket = await _createWindowsTicket(BaseAddress.Host, cancellationToken);
        if (!WindowsSso.IsKerberos(ticket))
        {
            throw new InvalidOperationException(
                "Windows hesabınızla otomatik giriş yapılamadı, çünkü Kerberos bileti alınamadı. Şirket ağına veya VPN'e bağlı olduğunuzu kontrol edin.");
        }

        // The ticket is sent once. The client has no credentials to answer a challenge, so it cannot be talked into NTLM.
        using var request = new HttpRequestMessage(HttpMethod.Post, "login/windows");
        request.Headers.Authorization = new AuthenticationHeaderValue("Negotiate", Convert.ToBase64String(ticket));
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var result = await ReadResponse<LoginResponse>(response, cancellationToken);
        if (result.UserId == Guid.Empty || string.IsNullOrEmpty(result.Token) || !result.IsActiveDirectoryUser)
        {
            throw new InvalidOperationException("Sunucu geçerli bir Windows oturumu döndürmedi.");
        }
        return result;
    }

    public async Task<IReadOnlyList<MachineDto>> GetMachinesAsync(string token, CancellationToken cancellationToken = default)
    {
        const int pageSize = 500;
        var machines = new Dictionary<Guid, MachineDto>();
        for (var skip = 0; ; skip += pageSize)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"machines?assignedOnly=true&skip={skip}&take={pageSize}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            var page = await ReadResponse<List<MachineDto>>(response, cancellationToken);
            foreach (var machine in page)
            {
                machines[machine.Id] = machine;
            }

            if (page.Count < pageSize)
            {
                return machines.Values.ToList();
            }
        }
    }

    public async Task<MachineDto> GetAssignedMachineAsync(Guid id, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"machines/{id}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        return await ReadResponse<MachineDto>(response, cancellationToken);
    }

    /// <summary>Returns null if the server cannot tell, because it is an older release or cannot reach the directory.</summary>
    public async Task<RdpAccount?> GetRdpAccountAsync(string token, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "account/rdp-sign-in");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable) return null;
        return await ReadResponse<RdpAccount>(response, cancellationToken);
    }

    /// <summary>Fails if the user's own Windows password is wrong. The server checks it, but does not keep it.</summary>
    public async Task VerifyRdpPasswordAsync(string password, string token, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "account/rdp-sign-in/verify") { Content = JsonContent.Create(new { password }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        // An older release has no such check. Windows itself then finds a wrong password.
        if (response.StatusCode != HttpStatusCode.NotFound) await EnsureSuccessAsync(response, cancellationToken);
    }

    private static async Task<T> ReadResponse<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await EnsureSuccessAsync(response, cancellationToken);
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            return JsonSerializer.Deserialize<T>(payload, JsonOptions) ??
                throw new InvalidOperationException("Sunucu boş bir JSON cevabı döndürdü.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("Sunucu cevabı geçerli JSON biçiminde değil.", ex);
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var (message, code) = ReadError(await response.Content.ReadAsStringAsync(cancellationToken), response.StatusCode);
        throw new ApiException(response.StatusCode, message, code);
    }

    private static (string Message, string? Code) ReadError(string payload, HttpStatusCode statusCode)
    {
        if (string.IsNullOrWhiteSpace(payload)) return (BuildStatusMessage(statusCode, null), null);
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            string? Text(string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var node) &&
                node.ValueKind == JsonValueKind.String && node.GetString() is { Length: > 0 } text ? text : null;
            return (Text("message") ?? Text("detail") ?? Text("title") ?? BuildStatusMessage(statusCode, null), Text("code"));
        }
        catch (JsonException)
        {
            return (BuildStatusMessage(statusCode, "Sunucu logunu kontrol edin."), null);
        }
    }

    private static string BuildStatusMessage(HttpStatusCode statusCode, string? suffix)
    {
        var hint = statusCode switch
        {
            HttpStatusCode.MethodNotAllowed =>
                "Girdiğiniz adres yönetim konsolu (portal) olabilir. Masaüstü istemcisi için API adresini kullanın (ör. https://berdp.example.test/api).",
            HttpStatusCode.NotFound =>
                "API uç noktası bulunamadı. Sunucu adresini kontrol edin (ör. https://berdp.example.test/api).",
            _ => null
        };

        var message = hint is null
            ? $"İstek başarısız: HTTP {(int)statusCode}."
            : $"İstek başarısız: HTTP {(int)statusCode}. {hint}";

        return suffix is null ? message : $"{message} {suffix}";
    }

    public void Dispose() => _httpClient.Dispose();
}
