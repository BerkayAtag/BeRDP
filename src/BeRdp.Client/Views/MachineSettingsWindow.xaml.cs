using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using BeRdp.Client.Models;
using BeRdp.Client.RdpSignIn;
using BeRdp.Client.Services;

namespace BeRdp.Client.Views;

/// <summary>The account that BeRDP enters for a machine. A change takes effect at once, not when the window is saved.</summary>
/// <param name="Username">Null if no password is saved.</param>
/// <param name="Change">Asks for another account on top of the given window.</param>
public sealed record SavedAccount(Func<string?> Username, Func<Window, Task> Change, Action Forget);

public partial class MachineSettingsWindow : Window
{
    private readonly SavedAccount _account;
    private readonly List<string> _selectionOrder = [];
    private bool _displayReady;
    public MachineRdpLocalResourceOptions SelectedOptions { get; private set; }
    public ObservableCollection<RdpMonitorViewModel> Monitors { get; } = [];

    public MachineSettingsWindow(string machineName, MachineRdpLocalResourceOptions initialOptions, SavedAccount account)
    {
        InitializeComponent();
        _account = account;
        SelectedOptions = initialOptions.Clone();
        DataContext = this;
        MachineTitleText.Text = machineName;
        var active = MonitorCatalog.GetActiveMonitors();
        var devices = SelectedOptions.SelectedMonitorDevices ?? [];
        var savedIds = SelectedOptions.SelectedMonitorIds ?? [];
        _selectionOrder.AddRange(devices.Where(device => active.Any(monitor =>
            string.Equals(device, monitor.DeviceName, StringComparison.OrdinalIgnoreCase))));
        foreach (var monitor in active)
        {
            monitor.IsSelected = active.Count == 1 || (devices.Count > 0
                ? _selectionOrder.Contains(monitor.DeviceName, StringComparer.OrdinalIgnoreCase)
                : savedIds.Count > 0 ? savedIds.Contains(monitor.Id) : monitor.IsPrimary);
            if (monitor.IsSelected && !_selectionOrder.Contains(monitor.DeviceName))
            {
                _selectionOrder.Add(monitor.DeviceName);
            }
            monitor.PropertyChanged += Monitor_OnPropertyChanged;
            Monitors.Add(monitor);
        }
        MonitorsPanel.Visibility = Monitors.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        UseAllMonitorsCheckBox.IsChecked = SelectedOptions.UseAllMonitors;
        CustomResolutionCheckBox.IsChecked = SelectedOptions.UseCustomResolution;
        DesktopWidthTextBox.Text = SelectedOptions.DesktopWidth.ToString();
        DesktopHeightTextBox.Text = SelectedOptions.DesktopHeight.ToString();
        ClipboardCheckBox.IsChecked = SelectedOptions.RedirectClipboard;
        PrintersCheckBox.IsChecked = SelectedOptions.RedirectPrinters;
        SmartCardsCheckBox.IsChecked = SelectedOptions.RedirectSmartCards;
        DrivesCheckBox.IsChecked = SelectedOptions.RedirectDrives;
        ComPortsCheckBox.IsChecked = SelectedOptions.RedirectComPorts;
        PnPDevicesCheckBox.IsChecked = SelectedOptions.RedirectPnPDevices;
        AutomaticButton.IsChecked = SelectedOptions.SignInMethod == RdpSignInMethod.Automatic;
        WindowsSessionButton.IsChecked = SelectedOptions.SignInMethod == RdpSignInMethod.WindowsSession;
        AlwaysAskButton.IsChecked = SelectedOptions.SignInMethod == RdpSignInMethod.AlwaysAsk;
        CustomDevicesButton.Checked += (_, _) => DevicesPanel.Visibility = Visibility.Visible;
        CustomDevicesButton.Unchecked += (_, _) => DevicesPanel.Visibility = Visibility.Collapsed;
        DevicesPanel.Visibility = Visibility.Collapsed;
        CustomDevicesButton.IsChecked = SelectedOptions.HasCustomDevices;
        WindowsDevicesButton.IsChecked = !SelectedOptions.HasCustomDevices;
        ShowSavedAccount();
        _displayReady = true;
        MonitorLayoutCanvas.SizeChanged += (_, _) => DrawMonitorLayout();
        UpdateDisplayControls();
        if (devices.Any(device => !_selectionOrder.Contains(device, StringComparer.OrdinalIgnoreCase)))
        {
            ShowDisplayNote(Monitors.Count == 1
                ? "Kaydedilen ekranlar artık bağlı değil. Kaydederseniz bu ekran kullanılır."
                : "Kaydedilen bazı ekranlar artık bağlı değil. Ekranları yeniden seçip kaydedin.");
        }
    }

    private void ShowSavedAccount()
    {
        var username = _account.Username();
        SavedAccountText.Text = username is null ? "Kayıtlı parola yok, ilk bağlantıda sorulur." : $"Kayıtlı hesap: {username}";
        ForgetAccountButton.Visibility = username is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ChangeAccountButton_OnClick(object sender, RoutedEventArgs e)
    {
        ChangeAccountButton.IsEnabled = false;
        try
        {
            await _account.Change(this);
            ShowSavedAccount();
        }
        catch (Exception ex) when (ClientError.IsExpected(ex)) { SavedAccountText.Text = ClientError.Describe(ex); }
        finally { ChangeAccountButton.IsEnabled = true; }
    }

    private void ForgetAccountButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _account.Forget();
            ShowSavedAccount();
        }
        catch (Exception ex) when (ClientError.IsExpected(ex)) { SavedAccountText.Text = ClientError.Describe(ex); }
    }

    private void Monitor_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is RdpMonitorViewModel monitor && e.PropertyName == nameof(monitor.IsSelected))
        {
            _selectionOrder.RemoveAll(device => string.Equals(device, monitor.DeviceName, StringComparison.OrdinalIgnoreCase));
            if (monitor.IsSelected)
            {
                _selectionOrder.Add(monitor.DeviceName);
            }
            UpdateDisplayControls();
        }
    }

    private void SaveButton_OnClick(object sender, RoutedEventArgs e)
    {
        var options = new MachineRdpLocalResourceOptions
        {
            SignInMethod = WindowsSessionButton.IsChecked == true ? RdpSignInMethod.WindowsSession
                : AlwaysAskButton.IsChecked == true ? RdpSignInMethod.AlwaysAsk : RdpSignInMethod.Automatic,
            UseCustomDevices = CustomDevicesButton.IsChecked == true,
            UseAllMonitors = UseAllMonitorsCheckBox.IsChecked == true,
            SelectedMonitorDevices = [.. _selectionOrder],
            SelectedMonitorIds = _selectionOrder.Select(device => Monitors.Single(x => x.DeviceName == device).Id).ToList(),
            UseCustomResolution = CustomResolutionCheckBox.IsChecked == true,
            DesktopWidth = SelectedOptions.DesktopWidth,
            DesktopHeight = SelectedOptions.DesktopHeight,
            RedirectClipboard = ClipboardCheckBox.IsChecked == true,
            RedirectPrinters = PrintersCheckBox.IsChecked == true,
            RedirectSmartCards = SmartCardsCheckBox.IsChecked == true,
            RedirectDrives = DrivesCheckBox.IsChecked == true,
            RedirectComPorts = ComPortsCheckBox.IsChecked == true,
            RedirectPnPDevices = PnPDevicesCheckBox.IsChecked == true
        };
        if (!options.UseAllMonitors && _selectionOrder.Count == 0)
        {
            ShowDisplayNote("En az bir ekran seçin.");
            return;
        }
        if (options.UseCustomResolution)
        {
            if (!int.TryParse(DesktopWidthTextBox.Text, out var width) ||
                !int.TryParse(DesktopHeightTextBox.Text, out var height))
            {
                ShowDisplayNote("Çözünürlük değerleri 200-8192 arasında tam sayı olmalıdır.");
                return;
            }
            options.DesktopWidth = width;
            options.DesktopHeight = height;
        }
        try
        {
            RdpDisplaySettings.ValidateSelection(options, RdpDisplaySettings.Resolve(options, Monitors.ToList()));
            SelectedOptions = options;
            DialogResult = true;
        }
        catch (InvalidOperationException ex)
        {
            ShowDisplayNote(ex.Message);
        }
    }

    private void DisplaySelection_OnChanged(object sender, RoutedEventArgs e)
    {
        if (!_displayReady) return;
        // A window opens on one screen, so the two choices replace each other. With one screen connected only one of them is visible.
        if (CustomResolutionCheckBox.IsChecked == true && UseAllMonitorsCheckBox.IsChecked == true)
        {
            (sender == CustomResolutionCheckBox ? UseAllMonitorsCheckBox : CustomResolutionCheckBox).IsChecked = false;
        }
        UpdateDisplayControls();
    }

    private void UpdateDisplayControls()
    {
        var useAll = UseAllMonitorsCheckBox.IsChecked == true;
        ResolutionPanel.Visibility = CustomResolutionCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ShowDisplayNote(!useAll && _selectionOrder.Count > 1
            ? "İlk seçtiğiniz ekran uzak oturumun ana ekranı olur. Seçilen ekranlar yan yana olmalıdır." : null);
        DrawMonitorLayout();
    }

    private void ShowDisplayNote(string? text)
    {
        DisplayValidationText.Text = text;
        DisplayValidationText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void DrawMonitorLayout()
    {
        MonitorLayoutCanvas.Children.Clear();
        if (Monitors.Count == 0 || MonitorLayoutCanvas.ActualWidth == 0) { return; }
        var left = Monitors.Min(x => x.Left);
        var top = Monitors.Min(x => x.Top);
        var totalWidth = Monitors.Max(x => x.Left + x.Width) - left;
        var totalHeight = Monitors.Max(x => x.Top + x.Height) - top;
        const int margin = 8;
        var scale = Math.Min((MonitorLayoutCanvas.ActualWidth - 2 * margin) / totalWidth, (MonitorLayoutCanvas.ActualHeight - 2 * margin) / totalHeight);
        foreach (var monitor in Monitors)
        {
            var isUsed = monitor.IsSelected || UseAllMonitorsCheckBox.IsChecked == true;
            var button = new Button
            {
                Content = $"Ekran {monitor.Id + 1}{(isUsed ? " (seçili)" : string.Empty)}\n{monitor.Width} x {monitor.Height}",
                Width = Math.Max(24, monitor.Width * scale - 4),
                Height = Math.Max(24, monitor.Height * scale - 4),
                Padding = new Thickness(2),
                Style = (Style)FindResource(isUsed ? "PrimaryButton" : "SecondaryButton"),
                IsHitTestVisible = UseAllMonitorsCheckBox.IsChecked != true,
                ToolTip = monitor.DisplayText,
                Tag = monitor
            };
            button.Click += (_, _) => monitor.IsSelected = !monitor.IsSelected;
            Canvas.SetLeft(button, margin + (monitor.Left - left) * scale);
            Canvas.SetTop(button, margin + (monitor.Top - top) * scale);
            MonitorLayoutCanvas.Children.Add(button);
        }
    }
}
