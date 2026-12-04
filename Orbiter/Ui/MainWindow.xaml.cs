using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Orbiter.Core;

namespace Orbiter.Ui;

public partial class MainWindow : Window
{
    private readonly SessionStore _store = SessionStore.Load();
    private readonly List<OpenTab> _tabs = new();
    private OpenTab? _active;

    private sealed class OpenTab
    {
        public required SessionView View { get; init; }
        public required Border Header { get; init; }
        public required Ellipse Dot { get; init; }
        public required TextBlock Title { get; init; }
    }

    private static readonly Brush DotIdle = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
    private static readonly Brush DotConnecting = new SolidColorBrush(Color.FromRgb(0xE5, 0xA5, 0x0A));
    private static readonly Brush DotConnected = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
    private static readonly Brush DotDisconnected = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));


    public MainWindow()
    {
        InitializeComponent();
        RefreshSessionList();
        Closing += OnClosing;
        PreviewKeyDown += OnPreviewKeyDown;
        ThemeManager.ApplyTitleBar(this);
        ThemeManager.Changed += UpdateThemeButton;
        UpdateThemeButton();
        Loaded += async (_, _) =>
        {
            await Task.Delay(1500);
            await UpdateUi.CheckAsync(this, manual: false);
        };
    }

    // ---------- Liste des sessions ----------

    private SessionProfile? SelectedProfile => SessionList.SelectedItem as SessionProfile;

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshSessionList();
    }

    private void NewSession_Click(object sender, RoutedEventArgs e) => NewSessionIn(CurrentFolder);

    private void NewSessionIn(string? folder)
    {
        var p = SessionEditorWindow.Edit(this, null, folder, AllFolders());
        if (p == null) return;
        _store.Sessions.Add(p);
        SaveStore();
        RefreshSessionList(p);
        if (Dialogs.Confirm(this, "Session enregistrée", $"La session « {p.Name} » a été ajoutée. Se connecter maintenant ?",
                "Se connecter", "Plus tard", DialogKind.Success))
            OpenSession(p, p.Kind);
    }

    private void EditSession_Click(object sender, RoutedEventArgs e)
    {
        var current = SelectedProfile;
        if (current == null) return;
        var edited = SessionEditorWindow.Edit(this, current, null, AllFolders());
        if (edited == null) return;
        var idx = _store.Sessions.FindIndex(s => s.Id == current.Id);
        if (idx >= 0) _store.Sessions[idx] = edited;
        SaveStore();
        RefreshSessionList(edited);
    }

    private void DuplicateSession_Click(object sender, RoutedEventArgs e)
    {
        var current = SelectedProfile;
        if (current == null) return;
        var copy = current.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = current.Name + " (copie)";
        _store.Sessions.Add(copy);
        SaveStore();
        RefreshSessionList(copy);
    }

    private void DeleteSession_Click(object sender, RoutedEventArgs e)
    {
        var current = SelectedProfile;
        if (current == null) return;
        if (!Dialogs.Confirm(this, "Supprimer la session ?", $"La session « {current.Name} » sera retirée de la liste. " +
                "Les fichiers du serveur ne sont pas touchés.", "Supprimer", "Annuler", DialogKind.Danger, danger: true)) return;
        _store.Sessions.RemoveAll(s => s.Id == current.Id);
        SaveStore();
        RefreshSessionList();
    }

    private void SaveStore()
    {
        try { _store.Save(); }
        catch (Exception ex)
        {
            Dialogs.Error(this, "Enregistrement impossible", "Impossible d'enregistrer les sessions : " + ex.Message);
        }
    }

    private void SessionList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is SessionProfile p) OpenSession(p, p.Kind);
    }

    private void SessionList_KeyDown(object sender, KeyEventArgs e)
    {
        if (SelectedFolder is { } f)
        {
            if (e.Key is Key.Enter or Key.Space) { ToggleFolder(f.Name); e.Handled = true; }
            else if (e.Key == Key.Left && !f.Collapsed || e.Key == Key.Right && f.Collapsed) { ToggleFolder(f.Name); e.Handled = true; }
            else if (e.Key == Key.Delete) { DeleteFolder(f.Name); e.Handled = true; }
            else if (e.Key == Key.F2) { RenameFolder(f.Name); e.Handled = true; }
            return;
        }
        if (e.Key == Key.Enter && SelectedProfile is { } p) { OpenSession(p, p.Kind); e.Handled = true; }
        else if (e.Key == Key.Delete) { DeleteSession_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.F2) { EditSession_Click(sender, e); e.Handled = true; }
    }


    // ---------- Connexion rapide ----------

    private static readonly Regex QuickRx = new(@"^(?:(?<u>[^@\s]+)@)?(?<h>\[[^\]]+\]|[^:\s]+)(?::(?<p>\d+))?$");

    private void QuickBox_TextChanged(object sender, TextChangedEventArgs e) =>
        QuickHint.Visibility = QuickBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void QuickBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { QuickConnect(SessionKind.Ssh); e.Handled = true; }
    }

    private void QuickSsh_Click(object sender, RoutedEventArgs e) => QuickConnect(SessionKind.Ssh);
    private void QuickSftp_Click(object sender, RoutedEventArgs e) => QuickConnect(SessionKind.Sftp);

    private static readonly Regex SerialRx = new(@"^(?<c>COM\d{1,3})(?:[:@](?<b>\d{3,7}))?$", RegexOptions.IgnoreCase);
    private const string QuickFormats =
        "Formats acceptés :\n• utilisateur@hôte ou utilisateur@hôte:port (SSH / SFTP)\n• telnet://hôte ou telnet://hôte:port\n• COM3 ou COM3:9600 (port série)";

    /// <summary>
    /// Lit une adresse de connexion rapide : « user@hôte[:port] », « telnet://hôte[:port] », « ssh:// », « sftp:// »
    /// ou « COM3[:9600] ». Demande l'utilisateur si besoin (SSH). Null si annulé ou invalide (message déjà affiché).
    /// </summary>
    private SessionProfile? ParseQuickAddress(string text, SessionKind kind, bool askUser = true)
    {
        text = text.Trim();
        var s = SerialRx.Match(text);
        if (s.Success)
        {
            var port = s.Groups["c"].Value.ToUpperInvariant();
            var baud = s.Groups["b"].Success ? int.Parse(s.Groups["b"].Value) : 115200;
            return new SessionProfile { Name = port, Kind = SessionKind.Serial, ComPort = port, BaudRate = baud, IsTransient = true };
        }
        foreach (var (scheme, k) in new[] { ("telnet://", SessionKind.Telnet), ("ssh://", SessionKind.Ssh), ("sftp://", SessionKind.Sftp) })
            if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) { kind = k; text = text[scheme.Length..].TrimEnd('/'); break; }

        var m = QuickRx.Match(text);
        if (!m.Success)
        {
            Dialogs.Warn(this, "Adresse invalide", QuickFormats);
            return null;
        }
        var host = m.Groups["h"].Value;
        var user = m.Groups["u"].Success ? m.Groups["u"].Value : null;
        if (kind == SessionKind.Telnet)
        {
            // Telnet : l'identifiant se tape dans le terminal, à l'invite du serveur
            return new SessionProfile
            {
                Name = host, Kind = SessionKind.Telnet, Host = host.Trim('[', ']'), Username = "",
                Port = m.Groups["p"].Success ? int.Parse(m.Groups["p"].Value) : 23, IsTransient = true,
            };
        }
        if (user == null && askUser)
            user = PromptWindow.Ask(this, "Connexion rapide", $"Nom d'utilisateur pour {host} :", initial: Environment.UserName.ToLowerInvariant());
        if (string.IsNullOrWhiteSpace(user))
        {
            if (!askUser) Dialogs.Warn(this, "Adresse invalide", QuickFormats);
            return null;
        }
        return new SessionProfile
        {
            Name = $"{user}@{host}",
            Host = host.Trim('[', ']'),
            Port = m.Groups["p"].Success ? int.Parse(m.Groups["p"].Value) : 22,
            Username = user,
            Kind = kind,
            Auth = AuthKind.Password,
            IsTransient = true,
        };
    }

    private void QuickConnect(SessionKind kind)
    {
        if (ParseQuickAddress(QuickBox.Text, kind) is { } p)
            OpenSession(p, p.Kind, alreadyCopied: true);
    }

    // ---------- Onglets ----------

    private void OpenSession(SessionProfile profile, SessionKind kind, bool alreadyCopied = false)
    {
        var p = alreadyCopied ? profile : profile.Clone();
        p.Kind = kind;

        var view = new SessionView(p);
        var dot = new Ellipse { Width = 8, Height = 8, Fill = DotIdle, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        var glyph = new TextBlock
        {
            Text = SessionProfile.GlyphFor(kind),
            FontFamily = (FontFamily)FindResource("Icons"),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,

        };
        var sameName = _tabs.Count(t => t.View.Profile.Name == p.Name && t.View.Profile.Kind == kind);
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var title = new TextBlock
        {
            Text = p.Name + (sameName > 0 ? $" ({sameName + 1})" : ""),
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 220,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var close = new Button
        {
            Content = "",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 9,
            Style = (Style)FindResource("FlatButton"),
            Padding = new Thickness(5),
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "Fermer (Ctrl+W)",
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(dot);
        panel.Children.Add(glyph);
        panel.Children.Add(title);
        panel.Children.Add(close);
        var header = new Border
        {
            Child = panel,

            CornerRadius = new CornerRadius(6, 6, 0, 0),
            Padding = new Thickness(10, 4, 4, 4),
            Margin = new Thickness(0, 0, 3, 0),
            Cursor = Cursors.Hand,
            ToolTip = $"{p.KindLabel} · {p.Endpoint}",
        };

        header.SetResourceReference(Border.BackgroundProperty, "TabBg");
        var tab = new OpenTab { View = view, Header = header, Dot = dot, Title = title };
        _tabs.Add(tab);

        header.MouseLeftButtonDown += (_, _) => Activate(tab);
        header.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseTab(tab); };
        close.Click += (_, _) => CloseTab(tab);
        header.ContextMenu = BuildTabMenu(tab);
        // menu reconstruit à chaque ouverture : il reflète l'état actuel (onglet partagé, connexion…)
        header.ContextMenuOpening += (_, _) => header.ContextMenu = BuildTabMenu(tab);

        view.StateChanged += s =>
        {
            dot.Fill = s switch
            {
                SessionState.Connecting => DotConnecting,
                SessionState.Connected => DotConnected,
                SessionState.Disconnected => DotDisconnected,
                _ => DotIdle,
            };
            if (_active == tab) UpdateToolbar();
        };

        // titre de l'onglet : « Serveur A + Serveur B » quand il est partagé entre deux serveurs
        var suffix = sameName > 0 ? $" ({sameName + 1})" : "";
        void RefreshTitle()
        {
            var v = tab.View;
            title.Text = v.Profile.Name + suffix + (v.IsMultiServer ? " + " + v.Terminal2!.Profile.Name : "");
            header.ToolTip = string.Join("\n", v.Terminals.Select(t => t.Profile).Distinct().Select(x => $"{x.KindLabel} · {x.Endpoint}"))
                is { Length: > 0 } tip ? tip : $"{v.Profile.KindLabel} · {v.Profile.Endpoint}";
            if (_active == tab) Title = $"{title.Text} — Orbiter";
        }
        view.SplitChanged += RefreshTitle;
        view.ProfileChanged += RefreshTitle;

        TabStrip.Children.Add(header);
        view.Visibility = Visibility.Collapsed;
        SessionHost.Children.Add(view);
        Activate(tab);
    }

    private ContextMenu BuildTabMenu(OpenTab tab)
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, Action a)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => a();
            menu.Items.Add(mi);
            return mi;
        }
        Item("Reconnecter", () => tab.View.Reconnect());
        Item("Dupliquer l'onglet", () => OpenSession(tab.View.Profile, tab.View.Profile.Kind));
        var v = tab.View;
        if (v.Terminal != null)
        {
            if (v.CanShowSftp)
                Item("Afficher / masquer le panneau SFTP", () => v.ShowSftpPanel(!v.SftpPanelVisible));
            if (v.Profile.Kind == SessionKind.Ssh)
                Item("Ouvrir un onglet SFTP", () => OpenSession(v.Profile, SessionKind.Sftp));
            menu.Items.Add(new Separator());
            foreach (var mi in SplitMenuItems(v)) menu.Items.Add(mi);
            if (v.Terminals.Any(t => t.Profile.IsSsh))
            {
                menu.Items.Add(new Separator());
                var install = Item("Installer une clé SSH sur ce serveur…", () => InstallKey(v));
                install.IsEnabled = v.Terminals.Any(t => t.Profile.IsSsh && t.State == SessionState.Connected);
            }
            if (v.ActiveTerminal is { } at && !at.Profile.IsSsh)
            {
                menu.Items.Add(new Separator());
                var brk = Item(at.Profile.Kind == SessionKind.Serial ? "Envoyer un signal Break" : "Envoyer Break (Telnet)", () => at.SendBreak());
                brk.IsEnabled = at.State == SessionState.Connected;
            }
        }
        if (tab.View.Profile.IsTransient)
        {
            menu.Items.Add(new Separator());
            Item("Enregistrer comme session…", () => SaveTransient(tab.View.Profile));
        }
        menu.Items.Add(new Separator());
        Item("Fermer", () => CloseTab(tab));
        Item("Fermer les autres onglets", () => { foreach (var t in _tabs.Where(t => t != tab).ToList()) CloseTab(t); });
        return menu;
    }

    private void SaveTransient(SessionProfile p)
    {
        var draft = p.Clone();
        draft.Id = Guid.NewGuid().ToString("N");
        draft.IsTransient = false;
        var saved = SessionEditorWindow.Edit(this, draft, null, AllFolders());
        if (saved == null) return;
        _store.Sessions.Add(saved);
        SaveStore();
        RefreshSessionList(saved);
    }

    private void Activate(OpenTab tab)
    {
        _active = tab;
        foreach (var t in _tabs)
        {
            var on = t == tab;
            t.Header.SetResourceReference(Border.BackgroundProperty, on ? "TabSelectedBg" : "TabBg");
            t.Title.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            t.View.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        Welcome.Visibility = Visibility.Collapsed;
        tab.Header.BringIntoView();
        tab.View.FocusContent();
        UpdateToolbar();
        Title = $"{tab.Title.Text} — Orbiter";
    }

    private void CloseTab(OpenTab tab)
    {
        if (tab.View.State == SessionState.Connected && _tabs.Count > 0 &&
            Keyboard.Modifiers != ModifierKeys.Shift &&
            !Dialogs.Confirm(this, "Fermer la session ?", $"« {tab.Title.Text} » est encore connectée. La connexion sera fermée.",
                "Fermer", "Annuler", DialogKind.Warning))
            return;

        var idx = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        TabStrip.Children.Remove(tab.Header);
        SessionHost.Children.Remove(tab.View);
        tab.View.Dispose();

        if (_tabs.Count == 0)
        {
            _active = null;
            Welcome.Visibility = Visibility.Visible;
            Title = "Orbiter";
            UpdateToolbar();
        }
        else if (_active == tab)
        {
            Activate(_tabs[Math.Min(idx, _tabs.Count - 1)]);
        }
    }

    private void UpdateToolbar()
    {
        ReconnectBtn.IsEnabled = _active != null;
        SftpToggleBtn.IsEnabled = _active?.View.CanShowSftp == true;
        SplitBtn.IsEnabled = _active?.View.Terminal != null;
    }

    // ---------- Installation d'une clé SSH (équivalent de ssh-copy-id) ----------

    private async void InstallKey(SessionView v)
    {
        var term = v.ActiveTerminal is { State: SessionState.Connected, Profile.IsSsh: true } a ? a
            : v.Terminals.FirstOrDefault(t => t.State == SessionState.Connected && t.Profile.IsSsh);
        if (term == null) { Dialogs.Warn(this, "Session déconnectée", "Connectez d'abord l'onglet au serveur."); return; }
        var p = term.Profile; // onglet partagé entre deux serveurs : celui du terminal actif

        var choice = ModernDialog.Show(this, "Installer une clé SSH",
            $"La clé publique sera ajoutée à ~/.ssh/authorized_keys de {p.Username}@{p.Host}. " +
            "Vous pourrez ensuite vous connecter avec la clé, sans mot de passe.",
            DialogKind.Question, null,
            new DialogButton("Annuler", "no"),
            new DialogButton("Clé existante…", "existing"),
            new DialogButton("Générer une nouvelle clé", "new", Primary: true, IsDefault: true));

        string publicLine;
        string? privatePath;
        if (choice == "new")
        {
            var r = KeyGenWindow.Run(this, "Installer sur le serveur");
            if (r == null) return;
            publicLine = r.PublicKeyLine;
            privatePath = r.PrivateKeyPath;
        }
        else if (choice == "existing")
        {
            var sshDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choisir la clé publique à installer",
                Filter = "Clés publiques (*.pub)|*.pub|Tous les fichiers|*.*",
                InitialDirectory = Directory.Exists(sshDir) ? sshDir : null,
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                publicLine = File.ReadLines(dlg.FileName).FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
            }
            catch (Exception ex) { Dialogs.Error(this, "Lecture impossible", ex.Message); return; }
            if (!SshKeyGen.IsValidPublicLine(publicLine))
            {
                Dialogs.Warn(this, "Clé publique non reconnue",
                    "Choisissez un fichier .pub au format OpenSSH (une ligne « ssh-ed25519 AAAA… commentaire »). " +
                    "Le commentaire ne doit contenir ni accent ni apostrophe.");
                return;
            }
            var guess = dlg.FileName.EndsWith(".pub", StringComparison.OrdinalIgnoreCase) ? dlg.FileName[..^4] : null;
            privatePath = guess != null && File.Exists(guess) ? guess : null;
        }
        else return;

        (int Status, string Output, string Error) res;
        try
        {
            Cursor = Cursors.Wait;
            res = await term.RunCommandAsync(SshKeyGen.AuthorizedKeysCommand(publicLine));
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, "Installation impossible", SshConnector.Describe(ex));
            return;
        }
        finally { Cursor = null; }

        var added = res.Output.Contains("ORBITER_KEY_ADDED");
        if (res.Status != 0 || !added && !res.Output.Contains("ORBITER_KEY_PRESENT"))
        {
            Dialogs.Error(this, "Installation impossible",
                "Le serveur n'a pas pu enregistrer la clé." + (res.Error.Trim().Length > 0 ? "\n\n" + res.Error.Trim() : ""));
            return;
        }

        var fp = SshKeyGen.FingerprintOfLine(publicLine) ?? "";
        var saved = p.IsTransient ? null : _store.Sessions.FirstOrDefault(s => s.Id == p.Id);
        var alreadyUsed = saved != null && saved.Auth == AuthKind.PrivateKey &&
                          string.Equals(saved.KeyPath, privatePath, StringComparison.OrdinalIgnoreCase);
        var msg = (added ? "La clé a été ajoutée sur le serveur." : "Cette clé était déjà installée sur le serveur.") + $"\n{fp}";
        if (saved == null || privatePath == null || alreadyUsed)
        {
            Dialogs.Info(this, "Clé installée", msg + (privatePath == null
                ? "\n\nLa clé privée correspondante n'a pas été trouvée à côté du fichier .pub : choisissez-la dans la fenêtre de la session."
                : ""));
            return;
        }
        if (!Dialogs.Confirm(this, "Clé installée",
                msg + $"\n\nUtiliser désormais cette clé pour la session « {saved.Name} » ? " +
                "La passphrase éventuelle vous sera demandée à la connexion.",
                "Utiliser la clé", "Plus tard", DialogKind.Success))
            return;
        saved.Auth = AuthKind.PrivateKey;
        saved.KeyPath = privatePath;
        saved.ProtectedPassphrase = null;
        SaveStore();
        RefreshSessionList(saved);
    }

    // ---------- Onglet partagé ----------

    private void Split_Click(object sender, RoutedEventArgs e)
    {
        if (_active?.View is not { Terminal: not null } v) return;
        var menu = new ContextMenu { PlacementTarget = SplitBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var mi in SplitMenuItems(v)) menu.Items.Add(mi);
        menu.IsOpen = true;
    }

    private IEnumerable<object> SplitMenuItems(SessionView v)
    {
        MenuItem Item(string header, string keys, bool enabled, Action a)
        {
            var mi = new MenuItem { Header = header, InputGestureText = keys, IsEnabled = enabled };
            mi.Click += (_, _) => a();
            return mi;
        }
        var split = v.Split != SplitMode.None;
        yield return Item(split ? "Disposer côte à côte" : "Partager : côte à côte (même serveur)", "Ctrl+Maj+D",
            v.Split != SplitMode.SideBySide, () => v.SplitTerminal(SplitMode.SideBySide));
        yield return Item(split ? "Disposer l'un sous l'autre" : "Partager : l'un sous l'autre (même serveur)", "Ctrl+Maj+E",
            v.Split != SplitMode.Stacked, () => v.SplitTerminal(SplitMode.Stacked));
        yield return OtherSessionMenu(v);
        yield return Item("Fermer le terminal actif du partage", "Ctrl+Maj+W", split, () => v.CloseSplitTerminal());
    }

    /// <summary>Sous-menu « Partager avec une autre session » : sessions enregistrées (par dossier) et connexion rapide.</summary>
    private MenuItem OtherSessionMenu(SessionView v)
    {
        var root = new MenuItem { Header = "Partager avec une autre session" };
        if (v.Split != SplitMode.None)
        {
            root.IsEnabled = false;
            root.ToolTip = "Fermez d'abord un des deux terminaux";
            ToolTipService.SetShowOnDisabled(root, true);
            return root;
        }
        void Open(SessionProfile p)
        {
            var copy = p.Clone();
            if (copy.Kind == SessionKind.Sftp) copy.Kind = SessionKind.Ssh; // une session SFTP s'ouvre ici en terminal
            v.SplitTerminal(SplitMode.SideBySide, copy);
        }
        MenuItem SessionItem(SessionProfile p)
        {
            var mi = new MenuItem { Header = p.Name, InputGestureText = p.IsSsh ? p.Endpoint : $"{p.KindLabel} · {p.Endpoint}" };
            mi.Click += (_, _) => Open(p);
            return mi;
        }
        var sessions = _store.Sessions.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        foreach (var p in sessions.Where(s => string.IsNullOrEmpty(s.Folder))) root.Items.Add(SessionItem(p));
        foreach (var g in sessions.Where(s => !string.IsNullOrEmpty(s.Folder))
                     .GroupBy(s => s.Folder!).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            var folder = new MenuItem { Header = g.Key };
            foreach (var p in g) folder.Items.Add(SessionItem(p));
            root.Items.Add(folder);
        }
        if (sessions.Count > 0) root.Items.Add(new Separator());
        var quick = new MenuItem { Header = "Connexion rapide…" };
        quick.Click += (_, _) =>
        {
            var text = PromptWindow.Ask(this, "Partager avec un autre serveur",
                "Adresse (utilisateur@hôte[:port], telnet://hôte[:port] ou COM3[:9600]) :");
            if (string.IsNullOrWhiteSpace(text)) return;
            if (ParseQuickAddress(text, SessionKind.Ssh, askUser: false) is { } p) Open(p);
        };
        root.Items.Add(quick);
        return root;
    }

    private void Reconnect_Click(object sender, RoutedEventArgs e) => _active?.View.Reconnect();

    private void ToggleSftp_Click(object sender, RoutedEventArgs e)
    {
        if (_active?.View is { } v) v.ShowSftpPanel(!v.SftpPanelVisible);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || _tabs.Count == 0) return;
        if (e.Key == Key.Tab && _active != null)
        {
            var i = (_tabs.IndexOf(_active) + 1) % _tabs.Count;
            Activate(_tabs[i]);
            e.Handled = true;
        }
    }

    private void Theme_Click(object sender, RoutedEventArgs e) =>
        ThemeManager.Set(ThemeManager.IsDark ? ThemeChoice.Light : ThemeChoice.Dark);

    private void UpdateThemeButton()
    {
        ThemeGlyph.Text = ThemeManager.IsDark ? "\uE706" : "\uE708"; // soleil / lune
        ThemeBtn.ToolTip = ThemeManager.IsDark ? "Passer en thème clair" : "Passer en thème sombre";
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        var v = typeof(MainWindow).Assembly.GetName().Version;
        var choice = ModernDialog.Show(this, $"Orbiter {v?.ToString(3)}", "Client SSH / SFTP pour Windows.", DialogKind.Info,
            Dialogs.Details(
                ("Terminal", "SSH xterm-256color en onglets", false),
                ("Fichiers", "Explorateur SFTP, glisser-déposer, édition à distance", false),
                ("Tunnels", "Local (-L), distant (-R), SOCKS (-D)", false),
                ("Sécurité", "Secrets chiffrés avec Windows DPAPI", false),
                ("Données", AppPaths.Roaming, true),
                ("Composants", "SSH.NET (MIT), xterm.js (MIT), Microsoft WebView2", false)),
            new DialogButton("Rechercher les mises à jour", "update"),
            new DialogButton("Fermer", "ok", Primary: true, IsDefault: true));
        if (choice == "update") _ = UpdateUi.CheckAsync(this, manual: true);
    }

    // ---------- Commandes enregistrées ----------

    private bool _sendToAll;

    private void Settings_Click(object sender, RoutedEventArgs e) => SettingsWindow.Open(this);

    private void Commands_Click(object sender, RoutedEventArgs e)
    {
        // menu aligné sur le bord droit du bouton (il ne déborde pas de la fenêtre)
        var menu = new ContextMenu
        {
            PlacementTarget = CommandsBtn,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Custom,
            CustomPopupPlacementCallback = (popup, target, _) => new[]
            {
                new System.Windows.Controls.Primitives.CustomPopupPlacement(
                    new Point(target.Width - popup.Width, target.Height + 2), System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal),
            },
        };
        var targets = CommandTargets();
        var commands = ThemeManager.Settings.CommandList;

        string HeadText(List<(string Name, TerminalView Term)> t) => t.Count == 0 ? "Aucun terminal SSH connecté"
            : _sendToAll ? $"Envoyer à {t.Count} terminal(aux) connecté(s)" : $"Envoyer à « {t[0].Name} »";
        var head = new MenuItem { Header = HeadText(targets), IsEnabled = false };
        menu.Items.Add(head);
        menu.Items.Add(new Separator());
        foreach (var c in commands)
        {
            var mi = new MenuItem
            {
                Header = c.Name, InputGestureText = c.Preview, IsEnabled = targets.Count > 0,
                ToolTip = c.Command + (c.RunImmediately ? "" : "\n(collée sans être exécutée)"),
            };
            var cmd = c;
            mi.Click += (_, _) => { foreach (var t in CommandTargets()) t.Term.SendCommand(cmd.Command, cmd.RunImmediately); };
            menu.Items.Add(mi);
        }
        if (commands.Count == 0) menu.Items.Add(new MenuItem { Header = "Aucune commande enregistrée", IsEnabled = false });
        menu.Items.Add(new Separator());
        var all = new MenuItem { Header = "Envoyer à tous les terminaux connectés", IsCheckable = true, IsChecked = _sendToAll, StaysOpenOnClick = true };
        all.Click += (_, _) =>
        {
            _sendToAll = all.IsChecked;
            head.Header = HeadText(CommandTargets());
        };
        menu.Items.Add(all);
        var manage = new MenuItem { Header = "Gérer les commandes…" };
        manage.Click += (_, _) => SettingsWindow.Open(this);
        menu.Items.Add(manage);
        menu.IsOpen = true;
    }

    /// <summary>
    /// Terminaux qui recevront la commande : le terminal actif de l'onglet actif, ou tous les terminaux connectés
    /// (les deux terminaux d'un onglet partagé compris).
    /// </summary>
    private List<(string Name, TerminalView Term)> CommandTargets()
    {
        if (_sendToAll)
            return _tabs.SelectMany(t => t.View.Terminals.Where(x => x.State == SessionState.Connected).Select(x => (x.Profile.Name, x))).ToList();
        return _active is { } a && a.View.ActiveTerminal is { State: SessionState.Connected } term
            ? new List<(string, TerminalView)> { (term.Profile.Name, term) }
            : new List<(string, TerminalView)>();
    }

    private void Backup_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = BackupBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var export = new MenuItem { Header = "Exporter une sauvegarde chiffrée…" };
        export.Click += (_, _) => BackupUi.Export(this, _store.Sessions);
        var import = new MenuItem { Header = "Restaurer une sauvegarde…" };
        import.Click += (_, _) =>
        {
            if (!BackupUi.Import(this, _store.Sessions)) return;
            SaveStore();
            RefreshSessionList();
        };
        menu.Items.Add(export);
        menu.Items.Add(import);
        menu.IsOpen = true;
    }

    private bool _quitConfirmed;

    /// <summary>Demande confirmation s'il reste des sessions connectées (avant une mise à jour).</summary>
    public bool ConfirmQuit(string title)
    {
        var live = _tabs.Count(t => t.View.State == SessionState.Connected);
        _quitConfirmed = live == 0 || Dialogs.Confirm(this, title,
            $"Orbiter va redémarrer : {live} session(s) encore connectée(s) seront fermées.", "Continuer", "Annuler", DialogKind.Warning);
        return _quitConfirmed;
    }

    /// <summary>Ferme Orbiter sans nouvelle question (la confirmation a déjà eu lieu).</summary>
    public void QuitNow()
    {
        _quitConfirmed = true;
        Close();
        Application.Current.Shutdown();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var live = _tabs.Count(t => t.View.State == SessionState.Connected);
        if (live > 0 && !_quitConfirmed && !Dialogs.Confirm(this, "Quitter Orbiter ?", $"{live} session(s) encore connectée(s) seront fermées.",
                "Quitter", "Annuler", DialogKind.Warning))
        {
            e.Cancel = true;
            return;
        }
        foreach (var t in _tabs) t.View.Dispose();
    }
}
