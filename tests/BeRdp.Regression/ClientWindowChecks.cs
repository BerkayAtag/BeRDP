using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BeRdp.Client;
using BeRdp.Client.Models;
using BeRdp.Client.RdpSignIn;
using BeRdp.Client.Services;
using BeRdp.Client.Views;

/// <summary>Uses the real windows of the desktop client. Only the server, the password vault and Remote Desktop itself are replaced.</summary>
static class ClientWindowChecks
{
    private const string Machine = """{"id":"0b8f6a52-7c1f-4a7e-9d0b-6d1f3a5c2e11","name":"Muhasebe","ipAddress":"192.0.2.7","rdpHostName":"vm07.corp.example","rdpPort":3389,"isOnline":true}""";

    public static void Run(Action<bool, string> check) => InApplication(async app =>
    {
        ThemeManager.ApplyTheme(AppTheme.Light, persist: false);
        await ConnectAsync(app, check);
        await SettingsAsync(app, check);
        await DisplayAsync(app, check);
        await ExpiredSessionAsync(app, check);
    }, error => check(false, error));

    public static void InApplication(Func<Application, Task> use, Action<string> failed)
    {
        var thread = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/BeRdp.Client;component/Themes/Controls.xaml") });
            app.DispatcherUnhandledException += (_, e) => { failed("A window of the desktop client failed: " + e.Exception); e.Handled = true; };
            app.Startup += async (_, _) =>
            {
                try { await use(app); }
                catch (Exception ex) { failed("The windows of the desktop client: " + ex); }
                finally { app.Shutdown(); }
            };
            app.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(60))) failed("The windows of the desktop client did not finish within a minute");
    }

    private static async Task ConnectAsync(Application app, Action<bool, string> check)
    {
        var server = new ClientSignInChecks.FakeServer(request =>
            request.StartsWith("POST") ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : ClientSignInChecks.Json(HttpStatusCode.OK, request.Contains("/account/rdp-sign-in") ? """{"username":"ayse@corp.example","passwordVersion":"100"}"""
                : request.Contains("/machines?") ? $"[{Machine}]" : Machine));
        var vault = new RdpSignInChecks.FakeVault();
        var launches = new List<string>();
        var closed = new TaskCompletionSource();
        var window = Open(server, vault, launch => { launches.Add(string.Join(' ', launch.Arguments)); return closed.Task; });
        await Until(() => window.FilteredMachines.Count == 1);
        check(Find<TextBlock>(window).Any(x => x.Text == "Muhasebe"), "The assigned machines are shown after the login");

        // Posted, because the question is a modal window: the click returns only after the answer.
        _ = window.Dispatcher.InvokeAsync(() => Click(window, "Bağlan"));
        await Until(() => app.Windows.OfType<RdpPasswordWindow>().Any(x => x.IsLoaded));
        var question = app.Windows.OfType<RdpPasswordWindow>().Single();
        Find<PasswordBox>(question).Single().Password = "Parola-ğüş-1";
        Click(question, "Bağlan");
        await Until(() => launches.Count == 1);
        check(launches[0] == "/v:vm07.corp.example /f" && server.Requests.Any(x => x.StartsWith("POST") && x.Contains("/account/rdp-sign-in/verify")) &&
              vault.Read("TERMSRV/vm07.corp.example") is { Username: "ayse@corp.example", Password: "Parola-ğüş-1" },
            "The first connection asks for the Windows password, checks it and enters it");

        await Until(() => window.Machines[0].CanConnect);
        Click(window, "Bağlan");
        await Until(() => launches.Count == 2);
        check(!app.Windows.OfType<RdpPasswordWindow>().Any(), "The next connection opens without a question");

        window.Close();
        await Until(() => !app.Windows.OfType<MainWindow>().Any());
        check(vault.Entries.All(x => !x.Target.StartsWith("TERMSRV/")) && vault.Entries.Count == 1,
            "Closing BeRDP takes the password back from Remote Desktop and keeps only the remembered one");
    }

    private static async Task SettingsAsync(Application app, Action<bool, string> check)
    {
        string? saved = "ayse@corp.example";
        var window = new MachineSettingsWindow("Muhasebe", new MachineRdpLocalResourceOptions(),
            new SavedAccount(() => saved, _ => { saved = @"CORP\yonetici"; return Task.CompletedTask; }, () => saved = null));
        window.Loaded += (_, _) =>
        {
            bool Shows(string text) => Find<TextBlock>(window).Any(x => x.Text.Contains(text) && x.IsVisible);
            var own = Shows("ayse@corp.example");
            Click(window, "Başka hesap gir");
            var other = Shows(@"CORP\yonetici");
            Click(window, "Parolayı sil");
            check(own && other && !Shows(@"CORP\yonetici") && saved is null, "The settings show the saved account, replace it and delete it");
            Find<RadioButton>(window).Single(x => x.Content is "Her seferinde Windows sorsun").IsChecked = true;
            Find<RadioButton>(window).Single(x => x.Content is "Kendim seçeyim").IsChecked = true;
            Click(window, "Kaydet");
        };
        window.ShowDialog();
        check(window.SelectedOptions is { SignInMethod: RdpSignInMethod.AlwaysAsk, UseCustomDevices: true }, "The settings of a machine are saved as chosen");
        await Until(() => !app.Windows.OfType<MachineSettingsWindow>().Any());
    }

    private static async Task DisplayAsync(Application app, Action<bool, string> check)
    {
        // All screens were chosen at the desk; the laptop is now on its own.
        MachineRdpLocalResourceOptions Save(bool inWindow)
        {
            var window = new MachineSettingsWindow("Muhasebe", new MachineRdpLocalResourceOptions { UseAllMonitors = true },
                new SavedAccount(() => null, _ => Task.CompletedTask, () => { }));
            window.Loaded += (_, _) =>
            {
                if (inWindow) Find<CheckBox>(window).Single(x => x.Content is "Pencerede aç (tek ekran)").IsChecked = true;
                Click(window, "Kaydet");
                window.Close();
            };
            window.ShowDialog();
            return window.SelectedOptions;
        }
        check(Save(inWindow: false).UseAllMonitors, "The choice for all screens is kept while only one is connected");
        check(Save(inWindow: true) is { UseCustomResolution: true, UseAllMonitors: false }, "Opening in a window replaces the choice for all screens");
        await Until(() => !app.Windows.OfType<MachineSettingsWindow>().Any());
    }

    private static async Task ExpiredSessionAsync(Application app, Action<bool, string> check)
    {
        var server = new ClientSignInChecks.FakeServer(_ => ClientSignInChecks.Json(HttpStatusCode.Unauthorized, """{"message":"Oturum süresi doldu."}"""));
        Open(server, new RdpSignInChecks.FakeVault(), _ => Task.CompletedTask);
        await Until(() => app.Windows.OfType<LoginWindow>().Any() && !app.Windows.OfType<MainWindow>().Any());
        var login = app.Windows.OfType<LoginWindow>().Single();
        login.UpdateLayout();
        check(Find<TextBlock>(login).Any(x => x.Text == "Oturum süresi doldu.") && app.MainWindow == login, "An expired session leads back to the login window and says why");
        login.Close();
    }

    private static MainWindow Open(HttpMessageHandler server, ICredentialVault vault, Func<RdpLaunch, Task> start)
    {
        var login = new LoginResponse { UserId = Guid.NewGuid(), Username = "ayse", IsActiveDirectoryUser = true, RdpUsername = "ayse@corp.example", Token = "token" };
        var window = new MainWindow(ClientSignInChecks.Client(server, []), new ClientSession(login, null, TimeProvider.System), null, 60, vault, start);
        window.Show();
        return window;
    }

    private static void Click(DependencyObject root, string content) =>
        Find<Button>(root).Single(x => x.IsVisible && x.Content is string text && text == content).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var inner in Find<T>(child)) yield return inner;
        }
    }

    public static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500; i++)
        {
            if (condition()) return;
            await Task.Delay(20);
        }
        throw new TimeoutException("The desktop client did not reach the expected state within 10 seconds.");
    }
}
