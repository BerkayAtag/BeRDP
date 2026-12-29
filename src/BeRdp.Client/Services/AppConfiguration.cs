using Microsoft.Extensions.Configuration;
using Microsoft.Win32;

namespace BeRdp.Client.Services;

public class AppConfiguration
{
    public string BackendBaseUrl { get; init; } = "http://localhost:5001";
    public int PollingSeconds { get; init; } = 30;
    public WindowsSsoMode WindowsSso { get; init; }

    public static AppConfiguration Load()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .Build();
        using var installed = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\BeRDP\Client");
        return Read(configuration.GetSection("Client"), name => installed?.GetValue(name));
    }

    /// <summary>Values that the installer wrote win over the settings file.</summary>
    public static AppConfiguration Read(IConfigurationSection file, Func<string, object?> installed)
    {
        string? Setting(string name) => installed(name) switch
        {
            null => file[name],
            string value => value,
            _ => throw new InvalidOperationException($"Kurulumdaki {name} ayarı geçersiz; Client Setup ile yeniden yapılandırın.")
        };

        var address = BackendAddressStore.Validate(Setting("BackendBaseUrl") ?? "http://localhost:5001");
        // UseWindowsSso is ignored: release 1.8.0 wrote it as 0 when nobody had chosen anything.
        var sso = Setting("WindowsSso")?.Trim().ToLowerInvariant() switch
        {
            null or "" or "auto" => WindowsSsoMode.Auto,
            "on" => WindowsSsoMode.On,
            "off" => WindowsSsoMode.Off,
            _ => throw new InvalidOperationException("WindowsSso ayarı Auto, On veya Off olmalıdır.")
        };
        if (sso == WindowsSsoMode.On && !Services.WindowsSso.HasKerberosName(address))
        {
            throw new InvalidOperationException("Windows hesabıyla giriş için sunucunun tam DNS adını kullanın; IP adresi veya localhost kullanılamaz.");
        }

        return new AppConfiguration
        {
            BackendBaseUrl = address.AbsoluteUri.TrimEnd('/'),
            PollingSeconds = int.TryParse(file["PollingSeconds"], out var seconds) ? Math.Clamp(seconds, 5, 300) : 30,
            WindowsSso = sso
        };
    }
}
