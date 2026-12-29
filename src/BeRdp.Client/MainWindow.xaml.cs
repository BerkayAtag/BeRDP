using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BeRdp.Client.Models;
using BeRdp.Client.RdpSignIn;
using BeRdp.Client.Services;
using BeRdp.Client.Views;
using Microsoft.AspNetCore.SignalR.Client;

namespace BeRdp.Client;

public partial class MainWindow : Window
{
    private readonly ApiClient _api;
    private readonly ClientSession _session;
    private readonly RdpOptionStore _options = new();
    private readonly RdpPasswordStore _passwords;
    private readonly RdpCredentialLeases _leases;
    private readonly RdpConnector _connector;
    private readonly HashSet<Guid> _connecting = [];
    private readonly DispatcherTimer _pollingTimer;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _refreshGate = new(1);
    private readonly SemaphoreSlim _hubStartGate = new(1);
    private HubConnection? _hubConnection;
    private bool _closing;
    private bool _canClose;
    private bool _returnToLogin;
    private string? _sessionMessage;

    public ObservableCollection<MachineCardViewModel> Machines { get; } = [];
    public ObservableCollection<MachineCardViewModel> FilteredMachines { get; } = [];

    /// <param name="typedPassword">The password of a login through the form; it also signs in to the machines.</param>
    public MainWindow(ApiClient api, ClientSession session, string? typedPassword, int pollingSeconds)
        : this(api, session, typedPassword, pollingSeconds, new WindowsCredentialVault(), Mstsc.Start) { }

    public MainWindow(
        ApiClient api, ClientSession session, string? typedPassword, int pollingSeconds, ICredentialVault vault, Func<RdpLaunch, Task> start)
    {
        InitializeComponent();
        _api = api;
        _session = session;
        DataContext = this;

        _passwords = new RdpPasswordStore(vault, api.BaseAddress, session.Login.UserId);
        _leases = new RdpCredentialLeases(vault);
        _connector = new RdpConnector(_passwords, _leases, WindowsCredentialPolicy.Read, start);
        if (typedPassword is not null && OwnAccount.Username is { } username)
        {
            _passwords.Save(null, new RdpLogin(username, typedPassword), OwnAccount, remember: false);
        }

        UserText.Text = string.IsNullOrWhiteSpace(session.Login.DisplayName) ? session.Login.Username : session.Login.DisplayName;
        UpdateTheme();
        ThemeManager.ThemeChanged += UpdateTheme;
        Closed += (_, _) => ThemeManager.ThemeChanged -= UpdateTheme;

        _pollingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(pollingSeconds) };
        _pollingTimer.Tick += PollingTimerOnTick;
        Loaded += MainWindow_OnLoaded;
        Closing += MainWindow_OnClosing;
    }

    /// <summary>What is known about the user's Windows account without asking the server again.</summary>
    private RdpAccount OwnAccount => new(_session.Login is { IsActiveDirectoryUser: true, RdpUsername.Length: > 0 } login ? login.RdpUsername : null);

    private void UpdateTheme()
    {
        foreach (var machine in Machines) machine.RefreshTheme();
        ThemeToggleButton.Content = ThemeManager.OtherThemeName;
    }

    private void ThemeToggleButton_OnClick(object sender, RoutedEventArgs e) => ThemeManager.ToggleTheme();

    private async void MainWindow_OnLoaded(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus();
        try { _leases.RemoveLeftovers(); }
        catch (Win32Exception ex) { Trace.TraceWarning($"Windows Credential Manager could not be read: {ex.Message}"); }
        ShowError(_options.LoadWarning);
        await RefreshMachinesAsync();
        if (_closing) { return; }
        _pollingTimer.Start();
        await StartHubAsync();
    }

    private async void PollingTimerOnTick(object? sender, EventArgs e)
    {
        await RefreshMachinesAsync();
        await StartHubAsync();
    }

    private async void RefreshButton_OnClick(object sender, RoutedEventArgs e) => await RefreshMachinesAsync();

    private async Task RefreshMachinesAsync()
    {
        if (_closing || !await _refreshGate.WaitAsync(0)) { return; }
        try
        {
            var machines = await _session.CallAsync(token => _api.GetMachinesAsync(token, _lifetime.Token), _lifetime.Token);
            if (_closing) { return; }
            ShowOffline(null);
            Machines.Clear();
            foreach (var machine in machines.OrderBy(x => x.Name))
            {
                Machines.Add(new MachineCardViewModel(machine) { IsConnecting = _connecting.Contains(machine.Id) });
            }
            ApplyFilter();
        }
        catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized) { EndSession(ex.Message); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ClientError.IsExpected(ex)) { ShowOffline(ClientError.Describe(ex)); }
        finally { _refreshGate.Release(); }
    }

    private void SearchBox_OnTextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private async void SearchBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) { return; }
        e.Handled = true;
        if (FilteredMachines is [var onlyMatch]) await ConnectAsync(onlyMatch.Id);
    }

    private void ApplyFilter()
    {
        var filter = SearchBox.Text.Trim();
        FilteredMachines.Clear();
        foreach (var machine in Machines.Where(x => x.Matches(filter))) FilteredMachines.Add(machine);

        EmptyPanel.Visibility = FilteredMachines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        (EmptyTitle.Text, EmptyText.Text) = Machines.Count == 0
            ? ("Size atanmış makine yok", "Erişim için BT yöneticinize başvurun.")
            : ("Eşleşen makine yok", "Aramayı değiştirin.");
    }

    /// <summary>Changes arrive at once through this channel. Without it the list is still read at regular intervals.</summary>
    private async Task StartHubAsync()
    {
        if (_closing || !await _hubStartGate.WaitAsync(0)) { return; }
        try
        {
            if (_hubConnection is null)
            {
                _hubConnection = new HubConnectionBuilder()
                    .WithUrl(new Uri(_api.BaseAddress, "hubs/assignments"), options =>
                    {
                        options.AccessTokenProvider = () => Task.FromResult<string?>(_session.Token);
                    })
                    .WithAutomaticReconnect()
                    .Build();
                _hubConnection.On("AssignmentsChanged", () => { _ = Dispatcher.InvokeAsync(RefreshMachinesAsync); });
            }
            if (_hubConnection.State == HubConnectionState.Disconnected)
            {
                await _hubConnection.StartAsync(_lifetime.Token);
            }
        }
        catch (Exception ex) when (ClientError.IsExpected(ex)) { Trace.TraceWarning($"Live updates are not available: {ex.Message}"); }
        finally { _hubStartGate.Release(); }
    }

    private async void ConnectButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MachineCardViewModel machine }) await ConnectAsync(machine.Id);
    }

    private async Task ConnectAsync(Guid machineId)
    {
        if (_closing || _connecting.Contains(machineId)) { return; }
        ShowError(null);
        ShowNotice(null);
        SetConnecting(machineId, true);
        try
        {
            // The server answers only while the machine is still assigned to the user.
            var machine = await _session.CallAsync(token => _api.GetAssignedMachineAsync(machineId, token, _lifetime.Token), _lifetime.Token);
            var account = await FindAccountAsync();
            var host = await RdpHostName.FindAsync(machine.RdpHostName, machine.IpAddress, _lifetime.Token);
            var connection = _connector.Connect(
                new RdpTarget(machine.Id, machine.Name, host, machine.RdpPort), account, IsWindowsUser(account),
                _options.Get(machine.Id), MonitorCatalog.GetActiveMonitors(),
                (target, own) => AskPassword(this, target.Name, own, forOtherAccount: false));
            ShowNotice(connection?.Notice);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ClientError.IsExpected(ex)) { ShowError($"Bağlantı açılamadı: {ClientError.Describe(ex)}"); }
        finally { SetConnecting(machineId, false); }
    }

    private void SetConnecting(Guid machineId, bool value)
    {
        if (value) _connecting.Add(machineId);
        else _connecting.Remove(machineId);
        foreach (var machine in Machines.Where(x => x.Id == machineId)) machine.IsConnecting = value;
    }

    private async Task<RdpAccount> FindAccountAsync() =>
        await _session.CallAsync(token => _api.GetRdpAccountAsync(token, _lifetime.Token), _lifetime.Token) ?? OwnAccount;

    private bool IsWindowsUser(RdpAccount account)
    {
        using var identity = WindowsIdentity.GetCurrent();
        return _session.UsesWindowsAccount || (account.Sid is not null && account.Sid == identity.User?.Value);
    }

    private RdpPasswordAnswer? AskPassword(Window owner, string machineName, RdpAccount account, bool forOtherAccount)
    {
        var window = new RdpPasswordWindow(machineName, account.Username, forOtherAccount, forOtherAccount ? "Kaydet" : "Bağlan",
            (password, cancellationToken) => _session.CallAsync(async token =>
            {
                await _api.VerifyRdpPasswordAsync(password, token, cancellationToken);
                return true;
            }, cancellationToken)) { Owner = owner };
        return window.ShowDialog() == true ? window.Answer : null;
    }

    private void MachineSettingsButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_closing || sender is not FrameworkElement { Tag: MachineCardViewModel machine }) { return; }
        ShowError(null);
        try
        {
            var window = new MachineSettingsWindow(machine.Name, _options.Get(machine.Id), new SavedAccount(
                () => _passwords.UsernameFor(machine.Id),
                async owner =>
                {
                    var account = await FindAccountAsync();
                    if (AskPassword(owner, machine.Name, account, forOtherAccount: true) is { } answer)
                    {
                        _passwords.Save(machine.Id, answer.Login, account, answer.Remember);
                    }
                },
                () => _passwords.Forget(machine.Id))) { Owner = this };
            if (window.ShowDialog() == true) _options.Save(machine.Id, window.SelectedOptions);
        }
        catch (Exception ex) when (ClientError.IsExpected(ex)) { ShowError($"Ayarlar kaydedilemedi: {ClientError.Describe(ex)}"); }
    }

    private void LogoutButton_OnClick(object sender, RoutedEventArgs e)
    {
        _returnToLogin = true;
        Close();
    }

    private void EndSession(string message)
    {
        _sessionMessage = message;
        _returnToLogin = true;
        Close();
    }

    private async void MainWindow_OnClosing(object? sender, CancelEventArgs e)
    {
        if (_canClose) { return; }
        e.Cancel = true;
        if (_closing) { return; }
        _closing = true;
        _pollingTimer.Stop();
        _lifetime.Cancel();
        _leases.ReleaseAll();
        // Close may be called again only after this event has ended, also when there is nothing to wait for.
        await Dispatcher.Yield();
        await _refreshGate.WaitAsync();
        _refreshGate.Release();
        await _hubStartGate.WaitAsync();
        try
        {
            if (_hubConnection is not null) { await _hubConnection.DisposeAsync(); _hubConnection = null; }
        }
        catch (Exception ex) when (ClientError.IsExpected(ex)) { Trace.TraceWarning($"Live updates could not be ended: {ex.Message}"); }
        finally { _hubStartGate.Release(); }
        _api.Dispose();
        if (_returnToLogin)
        {
            var login = new LoginWindow(signInAutomatically: false);
            if (_sessionMessage is not null) { login.ShowSessionMessage(_sessionMessage); }
            Application.Current.MainWindow = login;
            login.Show();
        }
        _canClose = true;
        Close();
    }

    private void ShowOffline(string? message) => Show(OfflinePanel, OfflineText, message);
    private void ShowError(string? message) => Show(ErrorPanel, ErrorText, message);
    private void ShowNotice(string? message) => Show(NoticePanel, NoticeText, message);

    private static void Show(Border panel, TextBlock text, string? message)
    {
        text.Text = message;
        panel.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }
}
