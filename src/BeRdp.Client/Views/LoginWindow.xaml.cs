using System.IO;
using System.Security;
using System.Windows;
using BeRdp.Client.Models;
using BeRdp.Client.Services;

namespace BeRdp.Client.Views;

/// <summary>Signs in with the Windows account as soon as it opens; the form is for everyone else.</summary>
public partial class LoginWindow : Window
{
    // Without a domain controller in reach, for example outside the VPN, Windows would wait much longer.
    private static readonly TimeSpan AutomaticLimit = TimeSpan.FromSeconds(20);

    private readonly AppConfiguration? _configuration;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _attempt;
    private string? _backendUrl;

    public LoginWindow() : this(signInAutomatically: true) { }

    public LoginWindow(bool signInAutomatically)
    {
        InitializeComponent();
        UpdateThemeLabel();
        ThemeManager.ThemeChanged += UpdateThemeLabel;
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            ThemeManager.ThemeChanged -= UpdateThemeLabel;
            PasswordBox.Clear();
        };

        try { _configuration = AppConfiguration.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or SecurityException or FormatException)
        {
            ShowError($"İstemci kurulumu okunamadı: {ex.Message}");
            FormPanel.IsEnabled = false;
            WindowsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        WindowsAccountText.Text = $@"{Environment.UserDomainName}\{Environment.UserName}";
        var windowsAvailable = WindowsSso.IsAvailable(_configuration.WindowsSso, new Uri(_configuration.BackendBaseUrl),
            Environment.UserDomainName, Environment.MachineName);
        if (!windowsAvailable) HideWindowsSignIn();
        // Before the window is drawn, so that the form does not flash up first.
        if (windowsAvailable && signInAutomatically) ShowProgress();
        Loaded += async (_, _) =>
        {
            if (windowsAvailable && signInAutomatically) await SignInWithWindowsAsync(automatic: true);
            else UsernameTextBox.Focus();
        };
    }

    public void ShowSessionMessage(string message) => ShowError(message);

    private async void WindowsButton_OnClick(object sender, RoutedEventArgs e) => await SignInWithWindowsAsync(automatic: false);

    private async void LoginButton_OnClick(object sender, RoutedEventArgs e)
    {
        var username = UsernameTextBox.Text.Trim();
        var password = PasswordBox.Password;
        if (username.Length == 0 || string.IsNullOrWhiteSpace(password))
        {
            ShowError("Kullanıcı adınızı ve parolanızı yazın.");
            return;
        }
        FormPanel.IsEnabled = false;
        LoginButton.Content = "Giriş yapılıyor…";
        try
        {
            await SignInAsync((api, cancellationToken) => api.LoginAsync(username, password, cancellationToken), password, Timeout.InfiniteTimeSpan);
        }
        catch (Exception ex) { ShowError(ClientError.Describe(ex)); }
        finally
        {
            LoginButton.Content = "Giriş yap";
            FormPanel.IsEnabled = true;
        }
    }

    private async Task SignInWithWindowsAsync(bool automatic)
    {
        ShowProgress();
        try
        {
            await SignInAsync((api, cancellationToken) => api.LoginWithWindowsAsync(cancellationToken), password: null,
                automatic ? AutomaticLimit : Timeout.InfiniteTimeSpan);
        }
        catch (ApiException ex) when (ex.Code == "sso_disabled")
        {
            HideWindowsSignIn();
            if (!automatic) ShowError(ex.Message);
        }
        // A missing permission concerns the user. Everything else only means that the form is needed this time.
        catch (Exception ex) when (automatic && ex is InvalidOperationException and not ApiException { Code: "no_access" })
        {
            ShowInfo(ClientError.Describe(ex));
        }
        catch (Exception ex) { ShowError(ClientError.Describe(ex)); }
        finally
        {
            WindowsProgressPanel.Visibility = Visibility.Collapsed;
            FormPanel.Visibility = Visibility.Visible;
            UsernameTextBox.Focus();
        }
    }

    private async Task SignInAsync(Func<ApiClient, CancellationToken, Task<LoginResponse>> signIn, string? password, TimeSpan limit)
    {
        if (_attempt is not null) return;
        ShowError(null);
        ShowInfo(null);
        ApiClient? api = null;
        _attempt = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            api = new ApiClient(await FindBackendAsync(_attempt.Token));
            var login = await signIn(api, _attempt.Token).WaitAsync(limit, _attempt.Token);
            _attempt.Token.ThrowIfCancellationRequested();
            OpenMachines(api, login, password);
            api = null;
        }
        catch (OperationCanceledException) when (_attempt.IsCancellationRequested) { /* The user chose the form or closed the window. */ }
        finally
        {
            _attempt.Cancel();
            _attempt.Dispose();
            _attempt = null;
            api?.Dispose();
        }
    }

    private void OpenMachines(ApiClient api, LoginResponse login, string? password)
    {
        var session = new ClientSession(login, password is null ? api.LoginWithWindowsAsync : null, TimeProvider.System);
        var window = new MainWindow(api, session, password, _configuration!.PollingSeconds);
        Application.Current.MainWindow = window;
        window.Show();
        Close();
    }

    /// <summary>The configured address may be the one of the admin console, which knows the address of the server.</summary>
    private async Task<string> FindBackendAsync(CancellationToken cancellationToken)
    {
        if (_backendUrl is null)
        {
            var endpoint = await BackendEndpointResolver.ResolveAsync(_configuration!.BackendBaseUrl, cancellationToken);
            _backendUrl = endpoint.Address.AbsoluteUri.TrimEnd('/');
        }
        return _backendUrl;
    }

    private void OtherAccountButton_OnClick(object sender, RoutedEventArgs e) => _attempt?.Cancel();

    private void ThemeToggleButton_OnClick(object sender, RoutedEventArgs e) => ThemeManager.ToggleTheme();

    private void UpdateThemeLabel() => ThemeToggleButton.Content = ThemeManager.OtherThemeName;

    private void ShowProgress()
    {
        FormPanel.Visibility = Visibility.Collapsed;
        WindowsProgressPanel.Visibility = Visibility.Visible;
    }

    private void HideWindowsSignIn()
    {
        WindowsPanel.Visibility = Visibility.Collapsed;
        LoginButton.Style = (Style)FindResource("PrimaryButton");
    }

    private void ShowError(string? message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowInfo(string? message)
    {
        InfoText.Text = message;
        InfoPanel.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }
}
