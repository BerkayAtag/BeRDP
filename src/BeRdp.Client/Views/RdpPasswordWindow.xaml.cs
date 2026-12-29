using System.Windows;
using BeRdp.Client.RdpSignIn;
using BeRdp.Client.Services;

namespace BeRdp.Client.Views;

/// <summary>Asks once for the password that BeRDP enters from then on.</summary>
public partial class RdpPasswordWindow : Window
{
    private readonly string? _ownAccount;
    private readonly Func<string, CancellationToken, Task> _verify;
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>Set when the window was confirmed.</summary>
    public RdpPasswordAnswer? Answer { get; private set; }

    /// <param name="ownAccount">The user's own domain account, or null if there is none.</param>
    /// <param name="verify">Checks the password of the own account, so that a typing error is noticed here and not on the machine.</param>
    public RdpPasswordWindow(string machineName, string? ownAccount, bool forOtherAccount, string acceptText, Func<string, CancellationToken, Task> verify)
    {
        InitializeComponent();
        _ownAccount = ownAccount;
        _verify = verify;
        TitleText.Text = machineName;
        AcceptButton.Content = acceptText;
        OwnAccountText.Text = ownAccount;
        if (ownAccount is null || forOtherAccount) UseOtherAccount();
        UpdateStorageText();
        Loaded += (_, _) => { if (IsOwnAccount) PasswordBox.Focus(); else UsernameTextBox.Focus(); };
        Closed += (_, _) => { _lifetime.Cancel(); PasswordBox.Clear(); };
    }

    private bool IsOwnAccount => UsernameTextBox.Visibility != Visibility.Visible;

    private void OtherAccountButton_OnClick(object sender, RoutedEventArgs e)
    {
        UseOtherAccount();
        UpdateStorageText();
        UsernameTextBox.Focus();
    }

    private void UseOtherAccount()
    {
        OwnAccountPanel.Visibility = Visibility.Collapsed;
        UsernameTextBox.Visibility = Visibility.Visible;
    }

    private void UpdateStorageText() => StorageText.Text = "Parola, bu bilgisayardaki Windows Kimlik Bilgileri Yöneticisi'nde şifreli saklanır." +
        (IsOwnAccount ? " BeRDP sunucusu parolayı yalnızca doğrular, saklamaz." : " BeRDP sunucusuna gönderilmez ve yalnızca bu makine için kullanılır.");

    private async void AcceptButton_OnClick(object sender, RoutedEventArgs e)
    {
        var username = IsOwnAccount ? _ownAccount! : UsernameTextBox.Text.Trim();
        var password = PasswordBox.Password;
        if (username.Length == 0 || password.Length == 0)
        {
            ShowError("Hesap adını ve parolayı yazın.");
            return;
        }
        FormPanel.IsEnabled = AcceptButton.IsEnabled = false;
        ErrorPanel.Visibility = Visibility.Collapsed;
        try
        {
            if (string.Equals(username, _ownAccount, StringComparison.OrdinalIgnoreCase)) await _verify(password, _lifetime.Token);
            Answer = new RdpPasswordAnswer(new RdpLogin(username, password), RememberCheckBox.IsChecked == true);
            DialogResult = true;
        }
        catch (Exception) when (_lifetime.IsCancellationRequested) { /* The window was closed meanwhile. */ }
        catch (Exception ex) when (ClientError.IsExpected(ex))
        {
            ShowError(ClientError.Describe(ex));
            FormPanel.IsEnabled = AcceptButton.IsEnabled = true;
            PasswordBox.Focus();
            PasswordBox.SelectAll();
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }
}
