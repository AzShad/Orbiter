using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Orbiter.Core;

namespace Orbiter.Ui;

/// <summary>Contenu d'un onglet : terminal SSH (+ panneau SFTP) ou explorateur SFTP seul.</summary>
public sealed class SessionView : Grid, IDisposable
{
    public SessionProfile Profile { get; }
    /// <summary>Terminal principal de l'onglet (son état donne la pastille de l'onglet).</summary>
    public TerminalView? Terminal { get; private set; }
    public SftpBrowser? Sftp { get; private set; }
    private readonly ColumnDefinition? _sftpColumn;
    private readonly GridSplitter? _splitter;

    public event Action<SessionState>? StateChanged;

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
        Terminal.StateChanged += s => StateChanged?.Invoke(s);
        _activeTerminal = Terminal;

        _sftpColumn = new ColumnDefinition { Width = new GridLength(0) };
        ColumnDefinitions.Add(_sftpColumn);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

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

        // zone des terminaux : le terminal principal n'en sort jamais (déplacer un WebView2 le recharge)
        _termArea = new Grid();
        _termSplitter = new GridSplitter { ResizeBehavior = GridResizeBehavior.PreviousAndNext, Visibility = Visibility.Collapsed };
        _termSplitter.SetResourceReference(BackgroundProperty, "Border");
        _termArea.Children.Add(Terminal);
        _termArea.Children.Add(_termSplitter);
        SetColumn(_termArea, 2);
        Children.Add(_termArea);
        WireTerminal(Terminal);

        if (profile.AutoSftpPanel)
            Terminal.Connected += () => ShowSftpPanel(true);
    }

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

    private void WireTerminal(TerminalView t)
    {
        t.Focused += () => SetActiveTerminal(t);
        t.DirectoryChanged += _ => { if (t == ActiveTerminal) FollowNow(); };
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
    /// Partage l'onglet : ouvre un second terminal (nouvelle connexion au même serveur) à droite ou en dessous.
    /// Si l'onglet est déjà partagé, change seulement la disposition.
    /// </summary>
    public void SplitTerminal(SplitMode mode)
    {
        if (Terminal == null || _termArea == null || _termSplitter == null || mode == SplitMode.None) return;
        if (Terminal2 == null)
        {
            Terminal2 = new TerminalView(Profile, withTunnels: false);
            WireTerminal(Terminal2);
            _termArea.Children.Add(Terminal2);
        }
        Split = mode;
        Layout();
        SplitChanged?.Invoke();
    }

    /// <summary>Ferme un des deux terminaux de l'onglet partagé ; l'autre reprend toute la place.</summary>
    public void CloseSplitTerminal(TerminalView? which = null)
    {
        if (Terminal2 == null || _termArea == null || Terminal == null) return;
        which ??= ActiveTerminal;
        if (which == Terminal && Profile.Tunnels.Count > 0 && Terminal.State == SessionState.Connected &&
            !Dialogs.Confirm(Window.GetWindow(this), "Fermer ce terminal ?",
                "Les tunnels de la session passent par la connexion de ce terminal : ils seront fermés. " +
                "Fermez plutôt l'autre terminal pour les garder.", "Fermer quand même", "Annuler", DialogKind.Warning))
            return;
        if (which == Terminal)
        {
            // fermer le terminal principal : le second prend sa place (sa connexion reste ouverte)
            Terminal.Dispose();
            _termArea.Children.Remove(Terminal);
            Terminal = Terminal2;
            Terminal.StateChanged += s => StateChanged?.Invoke(s);
            StateChanged?.Invoke(Terminal.State);
        }
        else
        {
            Terminal2.Dispose();
            _termArea.Children.Remove(Terminal2);
        }
        Terminal2 = null;
        _activeTerminal = Terminal;
        Split = SplitMode.None;
        Layout();
        FollowNow();
        SplitChanged?.Invoke();
        ActiveTerminalChanged?.Invoke();
        Terminal?.FocusTerminal();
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
            if (Terminal2 != null) SetColumn(Terminal2, 2);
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
            if (Terminal2 != null) SetRow(Terminal2, 2);
        }
        UpdateFrames();
    }

    // ---------- Le panneau SFTP suit le dossier du terminal ----------

    private bool _follow = ThemeManager.Settings.SftpFollowTerminal;

    private void FollowNow()
    {
        if (!_follow || Sftp is not { State: SessionState.Connected } s || ActiveTerminal?.CurrentDirectory is not { } dir) return;
        if (dir != s.CurrentDir) _ = s.NavigateAsync(dir);
    }

    private async void ToggleFollow()
    {
        var term = ActiveTerminal;
        if (Sftp == null || term == null) return;
        if (_follow) { SetFollow(false); return; }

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
            await Sftp.InstallCwdHookAsync();
        }
        catch (Exception ex)
        {
            Dialogs.Error(owner, "Installation impossible", ex.Message);
            return;
        }
        SetFollow(true);
        // active le suivi tout de suite dans les shells ouverts (les prochaines connexions le chargent toutes seules)
        foreach (var t in Terminals) t.SendCommand(CwdHook.ActivateNow, run: true);
        term.FocusTerminal();
    }

    private void SetFollow(bool on)
    {
        _follow = on;
        Sftp?.ShowFollowing(on);
        ThemeManager.Settings.SftpFollowTerminal = on;
        ThemeManager.Settings.Save();
    }

    public bool SftpPanelVisible => _sftpColumn != null && _sftpColumn.Width.Value > 0;

    /// <summary>Affiche (et connecte si besoin) le panneau SFTP à gauche du terminal.</summary>
    public void ShowSftpPanel(bool show)
    {
        if (Terminal == null || _sftpColumn == null || _splitter == null) return;
        if (show)
        {
            if (Sftp == null)
            {
                Sftp = new SftpBrowser(Profile, linkedToTerminal: true);
                Sftp.ChangeDirectoryInTerminal += path =>
                    ActiveTerminal?.SendInput("cd '" + path.Replace("'", "'\\''") + "'\r");
                Sftp.ShowFollowing(_follow);
                Sftp.FollowClicked += ToggleFollow;
                Sftp.StartDirectoryProvider = () => _follow ? ActiveTerminal?.CurrentDirectory : null;
                SetColumn(Sftp, 0);
                Children.Add(Sftp);
            }
            if (_sftpColumn.Width.Value == 0) _sftpColumn.Width = new GridLength(440);
            _splitter.Visibility = Visibility.Visible;
            Sftp.Visibility = Visibility.Visible;
            if (Sftp.State is SessionState.Idle or SessionState.Disconnected) Sftp.Connect();
        }
        else
        {
            _sftpColumn.Width = new GridLength(0);
            _splitter.Visibility = Visibility.Collapsed;
            if (Sftp != null) Sftp.Visibility = Visibility.Collapsed;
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
        Sftp?.Dispose();
    }
}

public enum SplitMode { None, SideBySide, Stacked }
