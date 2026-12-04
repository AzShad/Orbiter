using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Orbiter.Core;

namespace Orbiter.Ui;

/// <summary>
/// Contenu d'un onglet : terminal SSH (+ panneau SFTP) ou explorateur SFTP seul.
/// Un onglet SSH peut être partagé en deux terminaux, sur le même serveur ou sur deux serveurs différents ;
/// le panneau SFTP garde alors un explorateur par serveur et une barre permet de choisir celui qu'on affiche.
/// </summary>
public sealed class SessionView : Grid, IDisposable
{
    /// <summary>Session principale de l'onglet (celle du terminal principal).</summary>
    public SessionProfile Profile { get; private set; }
    /// <summary>Terminal principal de l'onglet (son état donne la pastille de l'onglet).</summary>
    public TerminalView? Terminal { get; private set; }
    /// <summary>Explorateur SFTP affiché (onglet SFTP, ou panneau SFTP du serveur choisi).</summary>
    public SftpBrowser? Sftp { get; private set; }
    private readonly ColumnDefinition? _sftpColumn;
    private readonly GridSplitter? _splitter;

    public event Action<SessionState>? StateChanged;
    /// <summary>La session principale a changé (terminal principal fermé dans un onglet partagé entre deux serveurs).</summary>
    public event Action? ProfileChanged;

    public SessionState State => Terminal?.State ?? Sftp?.State ?? SessionState.Idle;

    public SessionView(SessionProfile profile)
    {
        Profile = profile;

        if (profile.Kind == SessionKind.Sftp)
        {
            Sftp = new SftpBrowser(profile, linkedToTerminal: false);
            Sftp.StateChanged += s => StateChanged?.Invoke(s);
            Children.Add(Sftp);
            return;
        }

        Terminal = new TerminalView(profile);
        Terminal.StateChanged += OnPrimaryState;
        _activeTerminal = Terminal;

        _sftpColumn = new ColumnDefinition { Width = new GridLength(0) };
        ColumnDefinitions.Add(_sftpColumn);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // panneau SFTP : barre de choix du serveur + explorateurs (un par serveur, jamais déplacés)
        _sftpPane = new Grid { Visibility = Visibility.Collapsed };
        _sftpPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _sftpPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _serverBar = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 5, 6, 5), Visibility = Visibility.Collapsed };
        _serverBar.SetResourceReference(Border.BackgroundProperty, "Surface");
        _serverBar.SetResourceReference(Border.BorderBrushProperty, "Border");
        _sftpPane.Children.Add(_serverBar);
        SetColumn(_sftpPane, 0);
        Children.Add(_sftpPane);

        _splitter = new GridSplitter
        {
            Width = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch,

            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Visibility = Visibility.Collapsed,
        };
        _splitter.SetResourceReference(BackgroundProperty, "Border");
        SetColumn(_splitter, 1);
        Children.Add(_splitter);

        // zone des terminaux : un terminal n'en sort jamais (déplacer un WebView2 le recharge)
        _termArea = new Grid();
        _termSplitter = new GridSplitter { ResizeBehavior = GridResizeBehavior.PreviousAndNext, Visibility = Visibility.Collapsed };
        _termSplitter.SetResourceReference(BackgroundProperty, "Border");
        _termArea.Children.Add(Terminal);
        _termArea.Children.Add(_termSplitter);
        SetColumn(_termArea, 2);
        Children.Add(_termArea);
        WireTerminal(Terminal);

        if (profile.IsSsh && profile.AutoSftpPanel)
            Terminal.Connected += () => { if (!SftpPanelVisible) ShowSftpPanel(true); };
    }

    private void OnPrimaryState(SessionState s) => StateChanged?.Invoke(s);

    // ---------- Onglet partagé en deux terminaux ----------

    private readonly Grid? _termArea;
    private readonly GridSplitter? _termSplitter;
    private TerminalView? _activeTerminal;

    /// <summary>Second terminal (onglet partagé), sur sa propre connexion SSH.</summary>
    public TerminalView? Terminal2 { get; private set; }
    public SplitMode Split { get; private set; } = SplitMode.None;

    /// <summary>Terminal qui a le focus (reçoit les commandes, et que le panneau SFTP suit).</summary>
    public TerminalView? ActiveTerminal => _activeTerminal ?? Terminal;

    public IEnumerable<TerminalView> Terminals =>
        new[] { Terminal, Terminal2 }.Where(t => t != null).Cast<TerminalView>();

    /// <summary>Vrai si l'onglet est partagé entre deux serveurs (sessions) différents.</summary>
    public bool IsMultiServer => Terminal2 != null && Terminal2.Profile != Profile;

    private void WireTerminal(TerminalView t)
    {
        t.Focused += () => SetActiveTerminal(t);
        t.DirectoryChanged += _ => { if (t == ActiveTerminal) FollowNow(); };
        t.StateChanged += _ => UpdateServerBar();
        t.Shortcut += k =>
        {
            if (k == "split-v") SplitTerminal(SplitMode.SideBySide);
            else if (k == "split-h") SplitTerminal(SplitMode.Stacked);
            else if (k == "split-close" && Split != SplitMode.None) CloseSplitTerminal(t);
        };
    }

    private void SetActiveTerminal(TerminalView t)
    {
        if (_activeTerminal == t) return;
        _activeTerminal = t;
        UpdateFrames();
        FollowNow();
        ActiveTerminalChanged?.Invoke();
    }

    /// <summary>Le terminal actif de l'onglet a changé (onglet partagé).</summary>
    public event Action? ActiveTerminalChanged;

    private void UpdateFrames()
    {
        foreach (var t in Terminals) t.SetFrame(Split != SplitMode.None, t == ActiveTerminal);
    }

    /// <summary>
    /// Partage l'onglet : ouvre un second terminal à droite ou en dessous, sur le même serveur
    /// (other = null) ou sur une autre session. Si l'onglet est déjà partagé, change seulement la disposition.
    /// </summary>
    public void SplitTerminal(SplitMode mode, SessionProfile? other = null)
    {
        if (Terminal == null || _termArea == null || _termSplitter == null || mode == SplitMode.None) return;
        if (Terminal2 == null)
        {
            var profile = other ?? Profile;
            if (profile.Kind == SessionKind.Serial && Terminals.Any(t => t.Profile.Kind == SessionKind.Serial &&
                    string.Equals(t.Profile.ComPort, profile.ComPort, StringComparison.OrdinalIgnoreCase)))
            {
                Dialogs.Warn(Window.GetWindow(this), "Port déjà utilisé",
                    $"{profile.ComPort} est déjà ouvert dans cet onglet : un port série ne peut être ouvert qu'une seule fois.");
                return;
            }
            // autre serveur : ses propres tunnels ; même serveur : ils sont déjà ouverts par le premier terminal
            Terminal2 = new TerminalView(profile, withTunnels: other != null);
            WireTerminal(Terminal2);
            _termArea.Children.Add(Terminal2);
        }
        Split = mode;
        Layout();
        UpdateServerBar();
        SplitChanged?.Invoke();
    }

    /// <summary>Ferme un des deux terminaux de l'onglet partagé ; l'autre reprend toute la place.</summary>
    public void CloseSplitTerminal(TerminalView? which = null)
    {
        if (Terminal2 == null || _termArea == null || Terminal == null) return;
        which ??= ActiveTerminal;
        var sameServer = Terminal2.Profile == Profile;
        if (which == Terminal && sameServer && Profile.Tunnels.Count > 0 && Terminal.State == SessionState.Connected &&
            !Dialogs.Confirm(Window.GetWindow(this), "Fermer ce terminal ?",
                "Les tunnels de la session passent par la connexion de ce terminal : ils seront fermés. " +
                "Fermez plutôt l'autre terminal pour les garder.", "Fermer quand même", "Annuler", DialogKind.Warning))
            return;

        var closing = which == Terminal ? Terminal : Terminal2;
        var keeping = which == Terminal ? Terminal2 : Terminal;
        closing.Dispose();
        _termArea.Children.Remove(closing);
        // l'explorateur SFTP du serveur fermé n'a plus de terminal : on le ferme aussi
        if (!sameServer) RemoveSftp(closing.Profile);

        if (keeping != Terminal)
        {
            Terminal.StateChanged -= OnPrimaryState;
            Terminal = keeping;
            Terminal.StateChanged += OnPrimaryState;
            if (Terminal.Profile != Profile) { Profile = Terminal.Profile; ProfileChanged?.Invoke(); }
            StateChanged?.Invoke(Terminal.State);
        }
        Terminal2 = null;
        _activeTerminal = Terminal;
        Split = SplitMode.None;
        Layout();
        UpdateServerBar();
        FollowNow();
        SplitChanged?.Invoke();
        ActiveTerminalChanged?.Invoke();
        Terminal.FocusTerminal();
    }

    public event Action? SplitChanged;

    /// <summary>Place les terminaux selon la disposition (sans les retirer de l'arbre visuel).</summary>
    private void Layout()
    {
        if (_termArea == null || _termSplitter == null || Terminal == null) return;
        _termArea.ColumnDefinitions.Clear();
        _termArea.RowDefinitions.Clear();
        foreach (UIElement c in _termArea.Children) { SetRow(c, 0); SetColumn(c, 0); }
        _termSplitter.Visibility = Split == SplitMode.None ? Visibility.Collapsed : Visibility.Visible;
        // le terminal principal à gauche / en haut, même si l'ordre des enfants a changé
        var second = Terminal2;

        if (Split == SplitMode.SideBySide)
        {
            _termArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
            _termArea.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _termArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
            _termSplitter.Width = 5; _termSplitter.Height = double.NaN;
            _termSplitter.HorizontalAlignment = HorizontalAlignment.Stretch;
            _termSplitter.VerticalAlignment = VerticalAlignment.Stretch;
            _termSplitter.ResizeDirection = GridResizeDirection.Columns;
            SetColumn(_termSplitter, 1);
            if (second != null) SetColumn(second, 2);
        }
        else if (Split == SplitMode.Stacked)
        {
            _termArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 80 });
            _termArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _termArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 80 });
            _termSplitter.Height = 5; _termSplitter.Width = double.NaN;
            _termSplitter.HorizontalAlignment = HorizontalAlignment.Stretch;
            _termSplitter.VerticalAlignment = VerticalAlignment.Stretch;
            _termSplitter.ResizeDirection = GridResizeDirection.Rows;
            SetRow(_termSplitter, 1);
            if (second != null) SetRow(second, 2);
        }
        UpdateFrames();
    }

    // ---------- Panneau SFTP : un explorateur par serveur ----------

    private readonly Grid? _sftpPane;
    private readonly Border? _serverBar;
    private readonly Dictionary<SessionProfile, SftpBrowser> _sftps = new();

    /// <summary>Session dont l'explorateur est affiché dans le panneau SFTP.</summary>
    public SessionProfile? SftpProfile => _sftps.FirstOrDefault(kv => kv.Value == Sftp).Key;

    private SftpBrowser GetOrCreateSftp(SessionProfile profile)
    {
        if (_sftps.TryGetValue(profile, out var b)) return b;
        b = new SftpBrowser(profile, linkedToTerminal: true);
        b.ChangeDirectoryInTerminal += path =>
            TerminalFor(profile)?.SendInput("cd '" + path.Replace("'", "'\\''") + "'\r");
        b.ShowFollowing(_follow);
        b.FollowClicked += ToggleFollow;
        b.StartDirectoryProvider = () => _follow ? TerminalFor(profile)?.CurrentDirectory : null;
        b.StateChanged += _ => UpdateServerBar();
        b.Visibility = Visibility.Collapsed;
        SetRow(b, 1);
        _sftpPane!.Children.Add(b);
        _sftps[profile] = b;
        return b;
    }

    private void RemoveSftp(SessionProfile profile)
    {
        if (!_sftps.Remove(profile, out var b)) return;
        _sftpPane?.Children.Remove(b);
        b.Dispose();
        if (Sftp == b)
        {
            Sftp = null;
            if (SftpPanelVisible && Terminals.FirstOrDefault(t => t.Profile.IsSsh) is { } other) SelectSftp(other.Profile);
            else if (SftpPanelVisible) ShowSftpPanel(false);
        }
    }

    /// <summary>Terminal ouvert sur cette session : le terminal actif s'il en fait partie, sinon l'autre.</summary>
    private TerminalView? TerminalFor(SessionProfile profile) =>
        ActiveTerminal?.Profile == profile ? ActiveTerminal : Terminals.FirstOrDefault(t => t.Profile == profile);

    /// <summary>Affiche dans le panneau l'explorateur SFTP de cette session (connecté au besoin).</summary>
    public void SelectSftp(SessionProfile profile)
    {
        if (_sftpPane == null || !profile.IsSsh) return;
        var b = GetOrCreateSftp(profile);
        foreach (var x in _sftps.Values) x.Visibility = x == b ? Visibility.Visible : Visibility.Collapsed;
        Sftp = b;
        if (b.State is SessionState.Idle or SessionState.Disconnected) b.Connect();
        UpdateServerBar();
        FollowNow();
    }

    /// <summary>Barre « Fichiers de : » visible quand l'onglet est partagé entre deux serveurs.</summary>
    private void UpdateServerBar()
    {
        if (_serverBar == null) return;
        if (!IsMultiServer || Terminal == null || Terminal2 == null || !Terminal.Profile.IsSsh || !Terminal2.Profile.IsSsh)
        {
            _serverBar.Visibility = Visibility.Collapsed;
            return;
        }
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var label = new TextBlock { Text = "Fichiers de", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0), FontSize = 12 };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        row.Children.Add(label);
        var col = 1;
        foreach (var t in new[] { Terminal, Terminal2 })
        {
            var p = t.Profile;
            var selected = SftpProfile == p;
            var dot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.Fill = t.State switch
            {
                SessionState.Connected => MainWindowDots.Connected,
                SessionState.Connecting => MainWindowDots.Connecting,
                SessionState.Disconnected => MainWindowDots.Disconnected,
                _ => MainWindowDots.Idle,
            };
            var text = new TextBlock { Text = p.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(dot);
            content.Children.Add(text);
            var btn = new Button
            {
                Content = content, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(col == 1 ? 0 : 4, 0, 0, 0),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Style = (Style)FindResource(selected ? "PrimaryButton" : "SecondaryButton"),
                ToolTip = $"Afficher les fichiers de {p.Name} ({p.Endpoint})" + (_follow ? "\nLe panneau suit aussi le terminal actif." : ""),
            };
            btn.Click += (_, _) => SelectSftp(p);
            SetColumn(btn, col++);
            row.Children.Add(btn);
        }
        _serverBar.Child = row;
        _serverBar.Visibility = Visibility.Visible;
    }

    // ---------- Le panneau SFTP suit le dossier du terminal ----------

    private bool _follow = ThemeManager.Settings.SftpFollowTerminal;

    private void FollowNow()
    {
        if (!_follow || !SftpPanelVisible || ActiveTerminal is not { } term || !term.Profile.IsSsh) return;
        // en mode suivi, le panneau affiche aussi le serveur du terminal actif
        if (SftpProfile != term.Profile) { SelectSftp(term.Profile); return; }
        if (Sftp is not { State: SessionState.Connected } s || term.CurrentDirectory is not { } dir) return;
        if (dir != s.CurrentDir) _ = s.NavigateAsync(dir);
    }

    private async void ToggleFollow()
    {
        var sftp = Sftp;
        var profile = SftpProfile;
        if (sftp == null || profile == null) return;
        if (_follow) { SetFollow(false); return; }
        var term = TerminalFor(profile);
        if (term == null) return;

        // le shell annonce déjà son dossier : rien à installer
        if (term.CurrentDirectory != null || term.State != SessionState.Connected) { SetFollow(true); FollowNow(); return; }

        var owner = Window.GetWindow(this);
        var choice = ModernDialog.Show(owner, "Suivre le dossier du terminal",
            "Ce serveur n'indique pas encore à Orbiter dans quel dossier se trouve le terminal. Orbiter peut y installer un petit script " +
            $"(~/{CwdHook.FileName}), chargé par ~/.bashrc (et ~/.zshrc s'il existe). Il ne change rien à l'affichage du terminal " +
            "et fonctionne avec bash et zsh. Pour le désactiver plus tard, supprimez ce fichier.",
            DialogKind.Question, Dialogs.Details(("Ajouté à ~/.bashrc", CwdHook.RcLine, true)),
            new DialogButton("Annuler", "no"),
            new DialogButton("Installer sur ce serveur", "yes", Primary: true, IsDefault: true));
        if (choice != "yes") return;
        try
        {
            await sftp.InstallCwdHookAsync();
        }
        catch (Exception ex)
        {
            Dialogs.Error(owner, "Installation impossible", ex.Message);
            return;
        }
        SetFollow(true);
        // active le suivi tout de suite dans les shells ouverts sur ce serveur (les prochaines connexions le chargent toutes seules)
        foreach (var t in Terminals.Where(t => t.Profile == profile)) t.SendCommand(CwdHook.ActivateNow, run: true);
        term.FocusTerminal();
    }

    private void SetFollow(bool on)
    {
        _follow = on;
        foreach (var b in _sftps.Values) b.ShowFollowing(on);
        ThemeManager.Settings.SftpFollowTerminal = on;
        ThemeManager.Settings.Save();
        UpdateServerBar();
    }

    /// <summary>Au moins un terminal SSH dans l'onglet (Telnet et série n'ont pas d'explorateur de fichiers).</summary>
    public bool CanShowSftp => Terminals.Any(t => t.Profile.IsSsh);

    public bool SftpPanelVisible =>_sftpColumn != null && _sftpColumn.Width.Value > 0;

    /// <summary>Affiche (et connecte si besoin) le panneau SFTP à gauche des terminaux.</summary>
    public void ShowSftpPanel(bool show)
    {
        if (Terminal == null || _sftpColumn == null || _splitter == null || _sftpPane == null) return;
        // serveur affiché : celui déjà choisi, sinon le terminal actif, sinon un autre terminal SSH de l'onglet
        var target = SftpProfile ?? new[] { ActiveTerminal?.Profile, Profile, Terminal2?.Profile }.FirstOrDefault(p => p?.IsSsh == true);
        if (show && target == null) return;
        if (show)
        {
            if (_sftpColumn.Width.Value == 0) _sftpColumn.Width = new GridLength(440);
            _splitter.Visibility = Visibility.Visible;
            _sftpPane.Visibility = Visibility.Visible;
            // par défaut : le serveur déjà affiché, sinon celui du terminal actif
            SelectSftp(target!);
        }
        else
        {
            _sftpColumn.Width = new GridLength(0);
            _splitter.Visibility = Visibility.Collapsed;
            _sftpPane.Visibility = Visibility.Collapsed;
        }
    }

    public void Reconnect()
    {
        if (ActiveTerminal is { } t) t.Reconnect();
        else Sftp?.Connect();
    }

    public void FocusContent()
    {
        if (ActiveTerminal is { } t) Dispatcher.BeginInvoke(t.FocusTerminal);
    }

    public void Dispose()
    {
        Terminal?.Dispose();
        Terminal2?.Dispose();
        foreach (var b in _sftps.Values) b.Dispose();
        if (Terminal == null) Sftp?.Dispose();
    }
}

public enum SplitMode { None, SideBySide, Stacked }

/// <summary>Couleurs des pastilles d'état (onglets, barre de choix du serveur SFTP).</summary>
public static class MainWindowDots
{
    public static readonly Brush Idle = Frozen(0x9C, 0xA3, 0xAF);
    public static readonly Brush Connecting = Frozen(0xE5, 0xA5, 0x0A);
    public static readonly Brush Connected = Frozen(0x16, 0xA3, 0x4A);
    public static readonly Brush Disconnected = Frozen(0xDC, 0x26, 0x26);

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}
