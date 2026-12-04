using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Orbiter.Core;

namespace Orbiter.Ui;

public partial class SessionEditorWindow : Window
{
    private readonly SessionProfile _profile;
    private readonly ObservableCollection<TunnelDef> _tunnels;

    private readonly List<string> _folders;

    private SessionEditorWindow(SessionProfile profile, bool isNew, IEnumerable<string>? folders)
    {
        InitializeComponent();
        _profile = profile;
        _folders = folders?.ToList() ?? new();
        FolderBox.Text = profile.Folder ?? "";
        FolderPick.IsEnabled = _folders.Count > 0;
        DialogChrome.Apply(this, isNew ? "Nouvelle session" : $"Modifier « {profile.Name} »");

        NameBox.Text = profile.Name;
        HostBox.Text = profile.Host;
        PortBox.Text = profile.Port.ToString();
        UserBox.Text = profile.Username;
        _lastKind = profile.Kind;
        KindSsh.IsChecked = profile.Kind == SessionKind.Ssh;
        KindSftp.IsChecked = profile.Kind == SessionKind.Sftp;
        KindTelnet.IsChecked = profile.Kind == SessionKind.Telnet;
        KindSerial.IsChecked = profile.Kind == SessionKind.Serial;

        RefreshPorts(profile.ComPort);
        foreach (var b in new[] { 300, 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600 })
            BaudBox.Items.Add(b.ToString());
        BaudBox.Text = profile.BaudRate.ToString();
        DataBitsBox.SelectedIndex = Math.Clamp(8 - profile.DataBits, 0, 3);
        ParityBox.SelectedIndex = (int)profile.Parity;
        StopBitsBox.SelectedIndex = (int)profile.StopBits;
        FlowBox.SelectedIndex = (int)profile.FlowControl;
        LocalEchoBox.IsChecked = profile.LocalEcho;
        AuthPassword.IsChecked = profile.Auth == AuthKind.Password;
        AuthKey.IsChecked = profile.Auth == AuthKind.PrivateKey;

        var pwd = Secret.Unprotect(profile.ProtectedPassword);
        PasswordBox.Password = pwd ?? profile.RuntimePassword ?? "";
        RememberPassword.IsChecked = pwd != null || isNew;
        KeyPathBox.Text = profile.KeyPath ?? "";
        var pass = Secret.Unprotect(profile.ProtectedPassphrase);
        PassphraseBox.Password = pass ?? "";
        RememberPassphrase.IsChecked = pass != null;

        AutoSftpBox.IsChecked = profile.AutoSftpPanel;
        RemoteDirBox.Text = profile.InitialRemoteDir ?? "";
        _tunnels = new ObservableCollection<TunnelDef>(profile.Clone().Tunnels);
        TunnelList.ItemsSource = _tunnels;

        UpdateEnabled();
        TunnelKind_Changed(this, null!);
        MaxHeight = SystemParameters.WorkArea.Height - 20;
        Loaded += (_, _) => (string.IsNullOrEmpty(HostBox.Text) && profile.Kind != SessionKind.Serial ? HostBox : NameBox).Focus();
    }

    private SessionKind _lastKind;

    private SessionKind SelectedKind =>
        KindSftp?.IsChecked == true ? SessionKind.Sftp :
        KindTelnet?.IsChecked == true ? SessionKind.Telnet :
        KindSerial?.IsChecked == true ? SessionKind.Serial : SessionKind.Ssh;

    private static int DefaultPort(SessionKind k) => k == SessionKind.Telnet ? 23 : 22;

    private void RefreshPorts(string? select = null)
    {
        var current = select ?? ComPortBox.Text;
        ComPortBox.Items.Clear();
        foreach (var p in SerialIo.PortNames()) ComPortBox.Items.Add(p);
        ComPortBox.Text = !string.IsNullOrWhiteSpace(current) ? current
            : ComPortBox.Items.Count > 0 ? (string)ComPortBox.Items[0] : "";
    }

    private void RefreshPorts_Click(object sender, RoutedEventArgs e) => RefreshPorts();

    /// <summary>Ouvre l'éditeur. Renvoie le profil modifié, ou null si annulé.</summary>
    /// <param name="folder">Dossier proposé pour une nouvelle session.</param>
    /// <param name="folders">Dossiers existants, proposés par le bouton à côté du champ.</param>
    public static SessionProfile? Edit(Window owner, SessionProfile? existing, string? folder = null, IEnumerable<string>? folders = null)
    {
        var isNew = existing == null;
        var draft = existing?.Clone() ?? new SessionProfile
        {
            Username = Environment.UserName.ToLowerInvariant(),
            Folder = folder,
        };
        var w = new SessionEditorWindow(draft, isNew, folders) { Owner = owner };
        return w.ShowDialog() == true ? w._profile : null;
    }

    private void FolderPick_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = FolderPick, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var none = new MenuItem { Header = "Hors dossier", IsCheckable = true, IsChecked = FolderBox.Text.Trim().Length == 0 };
        none.Click += (_, _) => FolderBox.Text = "";
        menu.Items.Add(none);
        foreach (var f in _folders)
        {
            var mi = new MenuItem { Header = f, IsCheckable = true, IsChecked = string.Equals(f, FolderBox.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) };
            mi.Click += (_, _) => FolderBox.Text = f;
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    private void Kind_Changed(object sender, RoutedEventArgs e)
    {
        if (PortBox == null) return; // pendant InitializeComponent
        var kind = SelectedKind;
        // port encore à sa valeur par défaut : on prend celle du nouveau type (22 <-> 23)
        if (PortBox.Text.Trim() == DefaultPort(_lastKind).ToString()) PortBox.Text = DefaultPort(kind).ToString();
        _lastKind = kind;
        UpdateEnabled();
    }

    private void Auth_Changed(object sender, RoutedEventArgs e) => UpdateEnabled();

    private void UpdateEnabled()
    {
        if (KeyPanel == null || PasswordPanel == null || TunnelSection == null || AutoSftpBox == null ||
            SerialSection == null || AuthSection == null || OptionsSection == null || HostRow == null) return;
        var key = AuthKey.IsChecked == true;
        KeyPanel.IsEnabled = key;
        PasswordPanel.IsEnabled = !key;
        var kind = SelectedKind;
        var isSsh = kind is SessionKind.Ssh or SessionKind.Sftp;
        var serial = kind == SessionKind.Serial;

        static Visibility Show(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        HostRow.Height = new GridLength(serial ? 0 : 34);
        foreach (UIElement el in new UIElement[] { HostLabel, HostBox, PortLabel, PortBox }) el.Visibility = Show(!serial);
        // Telnet : l'identifiant se tape dans le terminal, à l'invite du serveur
        UserRow.Height = new GridLength(isSsh ? 34 : 0);
        UserLabel.Visibility = UserBox.Visibility = Show(isSsh);
        SerialSection.Visibility = Show(serial);
        AuthSection.Visibility = Show(isSsh);
        OptionsSection.Visibility = Show(isSsh);
        TunnelSection.Visibility = Show(isSsh);
        TunnelSection.IsEnabled = kind == SessionKind.Ssh;
        AutoSftpBox.IsEnabled = kind == SessionKind.Ssh;
    }

    private void TunnelKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (TunnelHelp == null || TunnelDestHost == null) return;
        var idx = TunnelKind.SelectedIndex;
        TunnelDestHost.IsEnabled = TunnelDestPort.IsEnabled = idx != 2;
        TunnelHelp.Text = idx switch
        {
            0 => "Local : un port de votre PC (ex. 127.0.0.1:8080) est relayé vers hôte:port vu depuis le serveur (ex. localhost:80).",
            1 => "Distant : un port ouvert sur le serveur SSH est relayé vers hôte:port vu depuis votre PC.",
            _ => "SOCKS : proxy SOCKS4/5 local ; configurez votre navigateur sur 127.0.0.1:port pour sortir par le serveur.",
        };
    }

    private void BrowseKey_Click(object sender, RoutedEventArgs e)
    {
        var sshDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        var dlg = new OpenFileDialog
        {
            Title = "Choisir une clé privée",
            Filter = "Clés privées|*.*",
            InitialDirectory = Directory.Exists(sshDir) ? sshDir : null,
        };
        if (dlg.ShowDialog(this) == true) KeyPathBox.Text = dlg.FileName;
    }

    private void GenerateKey_Click(object sender, RoutedEventArgs e)
    {
        var r = KeyGenWindow.Run(this, "Utiliser cette clé",
            "La clé doit être installée sur le serveur avant de pouvoir s'y connecter : copiez la clé publique dans " +
            "~/.ssh/authorized_keys. Plus simple : depuis un onglet déjà connecté à ce serveur, clic droit sur l'onglet › " +
            "« Installer une clé SSH sur ce serveur » le fait pour vous.");
        if (r == null) return;
        KeyPathBox.Text = r.PrivateKeyPath;
        PassphraseBox.Password = r.Passphrase ?? "";
    }

    private static bool TryPort(string text, out uint port) =>
        uint.TryParse(text.Trim(), out port) && port is > 0 and < 65536;

    private void AddTunnel_Click(object sender, RoutedEventArgs e)
    {
        var kind = (TunnelKind)TunnelKind.SelectedIndex;
        if (!TryPort(TunnelBindPort.Text, out var bindPort))
        {
            Dialogs.Warn(this, "Vérifiez la session", "Port d'écoute invalide.");
            return;
        }
        uint destPort = 0;
        if (kind != Core.TunnelKind.Dynamic &&
            (string.IsNullOrWhiteSpace(TunnelDestHost.Text) || !TryPort(TunnelDestPort.Text, out destPort)))
        {
            Dialogs.Warn(this, "Vérifiez la session", "Hôte ou port de destination invalide.");
            return;
        }
        _tunnels.Add(new TunnelDef
        {
            Kind = kind,
            BindHost = string.IsNullOrWhiteSpace(TunnelBindHost.Text) ? "127.0.0.1" : TunnelBindHost.Text.Trim(),
            BindPort = bindPort,
            DestHost = TunnelDestHost.Text.Trim(),
            DestPort = destPort,
        });
        TunnelBindPort.Clear();
        TunnelDestHost.Clear();
        TunnelDestPort.Clear();
    }

    private void RemoveTunnel_Click(object sender, RoutedEventArgs e)
    {
        if (TunnelList.SelectedItem is TunnelDef t) _tunnels.Remove(t);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var kind = SelectedKind;
        if (kind == SessionKind.Serial) { SaveSerial(); return; }
        if (kind == SessionKind.Telnet) { SaveTelnet(); return; }
        var host = HostBox.Text.Trim();
        var user = UserBox.Text.Trim();
        if (host.Length == 0) { Dialogs.Warn(this, "Vérifiez la session", "Indiquez l'hôte."); HostBox.Focus(); return; }
        if (user.Length == 0) { Dialogs.Warn(this, "Vérifiez la session", "Indiquez le nom d'utilisateur."); UserBox.Focus(); return; }
        if (!int.TryParse(PortBox.Text.Trim(), out var port) || port is <= 0 or > 65535)
        {
            Dialogs.Warn(this, "Vérifiez la session", "Port invalide."); PortBox.Focus(); return;
        }
        var useKey = AuthKey.IsChecked == true;
        if (useKey && !File.Exists(KeyPathBox.Text.Trim()))
        {
            Dialogs.Warn(this, "Vérifiez la session", "Fichier de clé privée introuvable."); KeyPathBox.Focus(); return;
        }

        var p = _profile;
        p.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? $"{user}@{host}" : NameBox.Text.Trim();
        p.Host = host;
        p.Port = port;
        var folder = FolderBox.Text.Trim();
        // même casse qu'un dossier existant, pour ne pas créer « Prod » et « prod »
        p.Folder = folder.Length == 0 ? null
            : _folders.FirstOrDefault(f => string.Equals(f, folder, StringComparison.CurrentCultureIgnoreCase)) ?? (folder.Length > 60 ? folder[..60] : folder);
        p.Username = user;
        p.Kind = KindSftp.IsChecked == true ? SessionKind.Sftp : SessionKind.Ssh;
        p.Auth = useKey ? AuthKind.PrivateKey : AuthKind.Password;
        p.ProtectedPassword = !useKey && RememberPassword.IsChecked == true ? Secret.Protect(PasswordBox.Password) : null;
        p.KeyPath = KeyPathBox.Text.Trim().Length > 0 ? KeyPathBox.Text.Trim() : null;
        p.ProtectedPassphrase = useKey && RememberPassphrase.IsChecked == true ? Secret.Protect(PassphraseBox.Password) : null;
        p.RuntimePassword = null;
        p.RuntimePassphrase = useKey && PassphraseBox.Password.Length > 0 ? PassphraseBox.Password : null;
        p.IgnoreStoredSecrets = false;
        p.AutoSftpPanel = AutoSftpBox.IsChecked == true;
        p.InitialRemoteDir = RemoteDirBox.Text.Trim().Length > 0 ? RemoteDirBox.Text.Trim() : null;
        p.Tunnels = _tunnels.ToList();
        p.IsTransient = false;
        DialogResult = true;
    }

    private string? NormalizedFolder()
    {
        var folder = FolderBox.Text.Trim();
        return folder.Length == 0 ? null
            : _folders.FirstOrDefault(f => string.Equals(f, folder, StringComparison.CurrentCultureIgnoreCase)) ?? (folder.Length > 60 ? folder[..60] : folder);
    }

    private void SaveTelnet()
    {
        var host = HostBox.Text.Trim();
        if (host.Length == 0) { Dialogs.Warn(this, "Vérifiez la session", "Indiquez l'hôte."); HostBox.Focus(); return; }
        if (!int.TryParse(PortBox.Text.Trim(), out var port) || port is <= 0 or > 65535)
        {
            Dialogs.Warn(this, "Vérifiez la session", "Port invalide."); PortBox.Focus(); return;
        }
        var p = _profile;
        p.Kind = SessionKind.Telnet;
        p.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? host : NameBox.Text.Trim();
        p.Host = host;
        p.Port = port;
        p.Username = "";
        p.Folder = NormalizedFolder();
        // aucun secret pour Telnet : on ne garde pas ceux d'une ancienne configuration SSH
        p.ProtectedPassword = p.ProtectedPassphrase = null;
        p.RuntimePassword = p.RuntimePassphrase = null;
        p.IsTransient = false;
        DialogResult = true;
    }

    private void SaveSerial()
    {
        var com = ComPortBox.Text.Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(com, @"^COM\d{1,3}$"))
        {
            Dialogs.Warn(this, "Vérifiez la session", "Indiquez le port série, par exemple COM3." +
                (ComPortBox.Items.Count == 0 ? "\n\nAucun port n'est détecté : branchez l'adaptateur puis cliquez sur Actualiser." : ""));
            ComPortBox.Focus();
            return;
        }
        if (!int.TryParse(BaudBox.Text.Trim(), out var baud) || baud is < 50 or > 4_000_000)
        {
            Dialogs.Warn(this, "Vérifiez la session", "Vitesse invalide (en bauds, par exemple 9600 ou 115200)."); BaudBox.Focus(); return;
        }
        var p = _profile;
        p.Kind = SessionKind.Serial;
        p.ComPort = com;
        p.BaudRate = baud;
        p.DataBits = 8 - Math.Max(0, DataBitsBox.SelectedIndex);
        p.Parity = (SerialParity)Math.Max(0, ParityBox.SelectedIndex);
        p.StopBits = (SerialStopBits)Math.Max(0, StopBitsBox.SelectedIndex);
        p.FlowControl = (SerialFlow)Math.Max(0, FlowBox.SelectedIndex);
        p.LocalEcho = LocalEchoBox.IsChecked == true;
        p.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? com : NameBox.Text.Trim();
        p.Folder = NormalizedFolder();
        p.ProtectedPassword = p.ProtectedPassphrase = null;
        p.RuntimePassword = p.RuntimePassphrase = null;
        p.IsTransient = false;
        DialogResult = true;
    }
}
