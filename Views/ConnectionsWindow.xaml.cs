using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using NovaCommander.Services;
using NovaCommander.Services.Vfs;

namespace NovaCommander.Views;

/// <summary>Ctrl+N: saved connections (FTP, FTPS, SFTP)</summary>
public partial class ConnectionsWindow : ToolWindow
{
    private readonly Settings _settings;
    private readonly ObservableCollection<ServerProfile> _list;
    private ServerProfile? _current;
    private bool _loading;

    public ServerProfile? Result { get; private set; }

    public ConnectionsWindow(Settings settings)
    {
        InitializeComponent();
        _settings = settings;
        _list = new ObservableCollection<ServerProfile>(settings.Servers);
        ServerList.ItemsSource = _list;
        if (_list.Count > 0) ServerList.SelectedIndex = 0; else OnNew(this, new RoutedEventArgs());
    }

    private void Load(ServerProfile p)
    {
        _loading = true;
        _current = p;
        NameBox.Text = p.Name;
        ProtocolBox.SelectedIndex = (int)p.Protocol;
        HostBox.Text = p.Host;
        PortBox.Text = p.Port.ToString();
        UserBox.Text = p.User;
        PasswordBox.Password = p.Password;
        SavePasswordCheck.IsChecked = p.SavePassword;
        DirBox.Text = p.RemoteDir;
        KeyBox.Text = p.KeyFile ?? "";
        IgnoreCertCheck.IsChecked = p.IgnoreCertificateErrors;
        DeleteButton.IsEnabled = _settings.Servers.Contains(p);
        UpdateVisibility();
        _loading = false;
    }

    private bool Store(ServerProfile p)
    {
        if (string.IsNullOrWhiteSpace(HostBox.Text)) { StatusText.Text = "⚠ Enter the server address."; return false; }
        p.Protocol = (ServerProtocol)Math.Max(0, ProtocolBox.SelectedIndex);
        p.Host = HostBox.Text.Trim();
        p.Port = int.TryParse(PortBox.Text, out var port) && port is > 0 and < 65536 ? port : p.DefaultPort;
        p.User = UserBox.Text.Trim();
        p.SavePassword = SavePasswordCheck.IsChecked == true;
        p.Password = PasswordBox.Password;
        p.RemoteDir = string.IsNullOrWhiteSpace(DirBox.Text) ? "/" : DirBox.Text.Trim();
        p.KeyFile = string.IsNullOrWhiteSpace(KeyBox.Text) ? null : KeyBox.Text.Trim();
        p.IgnoreCertificateErrors = IgnoreCertCheck.IsChecked == true;
        p.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? p.Host : NameBox.Text.Trim();
        return true;
    }

    private void UpdateVisibility()
    {
        bool sftp = ProtocolBox.SelectedIndex == (int)ServerProtocol.Sftp;
        bool tls = ProtocolBox.SelectedIndex is 1 or 2;
        KeyPanel.Visibility = sftp ? Visibility.Visible : Visibility.Collapsed;
        IgnoreCertCheck.Visibility = tls ? Visibility.Visible : Visibility.Collapsed;
        PasswordLabel.Text = sftp && KeyBox.Text.Length > 0 ? "Key passphrase" : "Password";
    }

    private void OnProtocolChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateVisibility();
        if (_loading || _current is null) return;
        // keep default port in sync with the protocol
        if (!int.TryParse(PortBox.Text, out var port) || port is 21 or 22 or 990)
            PortBox.Text = ((ServerProtocol)ProtocolBox.SelectedIndex switch
            {
                ServerProtocol.Sftp => 22,
                ServerProtocol.FtpsImplicit => 990,
                _ => 21
            }).ToString();
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (ServerList.SelectedItem is ServerProfile p) Load(p);
    }

    private void OnNew(object sender, RoutedEventArgs e)
    {
        ServerList.SelectedItem = null;
        Load(new ServerProfile());
        NameBox.Focus();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_current is null || !Store(_current)) return;
        if (!_settings.Servers.Contains(_current))
        {
            _settings.Servers.Add(_current);
            _list.Add(_current);
        }
        ServerList.Items.Refresh();
        ServerList.SelectedItem = _current;
        _settings.Save();
        StatusText.Text = "Saved ✓";
        DeleteButton.IsEnabled = true;
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_current is null || !_settings.Servers.Contains(_current)) return;
        if (ModernDialog.Show(this, "Delete connection", $"Delete \"{_current.Name}\"?", null, 1, 1, "Delete", "Cancel").Index != 0) return;
        _settings.Servers.Remove(_current);
        _list.Remove(_current);
        _settings.Save();
        if (_list.Count > 0) ServerList.SelectedIndex = 0; else OnNew(this, e);
    }

    private void OnConnect(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        OnSave(sender, e);
        if (!_settings.Servers.Contains(_current)) return;
        Result = _current;
        DialogResult = true;
    }

    private void OnBrowseKey(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Private key",
            Filter = "Keys (*.pem;*.key;*.ppk;id_*)|*.pem;*.key;*.ppk;id_*|All files|*.*",
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh")
        };
        if (dlg.ShowDialog(this) == true)
        {
            KeyBox.Text = dlg.FileName;
            UpdateVisibility();
        }
    }
}
