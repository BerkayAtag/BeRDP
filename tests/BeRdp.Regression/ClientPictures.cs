using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeRdp.Client;
using BeRdp.Client.Models;
using BeRdp.Client.Services;
using BeRdp.Client.Views;

/// <summary>Draws the real windows of the desktop client, filled with the same made-up company as Screenshots.Web.cjs.</summary>
static class ClientPictures
{
    private const int Scale = 2;

    public static int Draw(string folder)
    {
        var result = 0;
        Directory.CreateDirectory(folder);
        ClientWindowChecks.InApplication(async app =>
        {
            // Without this, scroll and progress bars follow the theme of the computer that draws.
            app.Resources.MergedDictionaries.Insert(0, new ResourceDictionary { Source = new Uri("pack://application:,,,/PresentationFramework.Aero2;component/themes/aero2.normalcolor.xaml") });
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                ThemeManager.ApplyTheme(theme, persist: false);
                string File(string name) => Path.Combine(folder, name + (theme == AppTheme.Dark ? "-dark.png" : ".png"));
                await SignInAsync(File("client-login"));
                await MachinesAsync(File("client-machines"));
                await PasswordAsync(File("client-password"));
            }
        }, error => { result = 1; Console.Error.WriteLine(error); });
        return result;
    }

    private static async Task SignInAsync(string file)
    {
        var window = new LoginWindow(signInAutomatically: false);
        ((UIElement)window.FindName("FormPanel")).Visibility = Visibility.Collapsed;
        ((UIElement)window.FindName("WindowsProgressPanel")).Visibility = Visibility.Visible;
        ((TextBlock)window.FindName("WindowsAccountText")).Text = @"FIRMA\can.ozturk";
        await SaveAsync(window, file);
    }

    private static async Task MachinesAsync(string file)
    {
        var machines = new[] { "CAD-01", "CAD-02", "IK-PC01", "MUH-PC01", "MUH-PC02", "TEST-WIN11" }.Select((name, i) => new
        {
            id = Guid.NewGuid(), name, ipAddress = $"192.0.2.{i + 1}", rdpHostName = name.ToLowerInvariant() + ".firma.local", rdpPort = 3389, isOnline = name != "CAD-02"
        });
        var server = new ClientSignInChecks.FakeServer(_ => ClientSignInChecks.Json(HttpStatusCode.OK, JsonSerializer.Serialize(machines)));
        var login = new LoginResponse { UserId = Guid.NewGuid(), Username = @"firma.local\can.ozturk", DisplayName = "Can Öztürk", IsActiveDirectoryUser = true, Token = "token" };
        var window = new MainWindow(ClientSignInChecks.Client(server, []), new ClientSession(login, null, TimeProvider.System), null, 60, new RdpSignInChecks.FakeVault(), _ => Task.CompletedTask);
        // Just large enough for two rows of three machines, whatever the borders of a window measure on this computer.
        var content = (FrameworkElement)window.Content;
        (content.Width, content.Height) = (986, 452);
        window.SizeToContent = SizeToContent.WidthAndHeight;
        await SaveAsync(window, file, () => window.FilteredMachines.Count == 6);
    }

    private static Task PasswordAsync(string file) =>
        SaveAsync(new RdpPasswordWindow("MUH-PC01", "can.ozturk@firma.local", false, "Bağlan", (_, _) => Task.CompletedTask), file);

    private static async Task SaveAsync(Window window, string file, Func<bool>? ready = null)
    {
        // The mouse pointer may happen to be where the window opens.
        ((UIElement)window.Content).IsHitTestVisible = false;
        TextOptions.SetTextHintingMode(window, TextHintingMode.Animated);
        TextOptions.SetTextRenderingMode(window, TextRenderingMode.Grayscale);
        window.Show();
        await ClientWindowChecks.Until(() => window.IsLoaded && ready?.Invoke() != false);
        System.Windows.Input.Keyboard.ClearFocus();
        await Task.Delay(700);

        var content = (FrameworkElement)window.Content;
        var size = new Size(content.ActualWidth + content.Margin.Left + content.Margin.Right, content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
        var picture = new RenderTargetBitmap((int)Math.Ceiling(size.Width * Scale), (int)Math.Ceiling(size.Height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        picture.Render(window);
        window.Close();

        // Without transparency, so that the picture looks the same on every page.
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(picture, PixelFormats.Bgr24, null, 0)));
        await using var stream = File.Create(file);
        encoder.Save(stream);
    }
}
