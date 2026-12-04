using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Orbiter.Core;

namespace Orbiter.Ui;

/// <summary>Résultat du générateur : fichiers écrits et passphrase choisie (null si aucune).</summary>
public sealed record KeyGenResult(string PrivateKeyPath, string PublicKeyLine, string? Passphrase);

/// <summary>Générateur de clés SSH (Ed25519 ou RSA 4096), au format OpenSSH.</summary>
public sealed class KeyGenWindow : Window
{
    private readonly RadioButton _ed = new() { Content = "Ed25519 (recommandé)", IsChecked = true, Margin = new Thickness(0, 0, 18, 0) };
    private readonly RadioButton _rsa = new() { Content = "RSA 4096 bits (anciens serveurs)" };
    private readonly TextBox _path = new() { Height = 30 };
    private readonly TextBox _comment = new() { Height = 30 };
    private readonly PasswordBox _pass = new() { Height = 30 };
    private readonly PasswordBox _pass2 = new() { Height = 30 };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel _form = new();
    private readonly StackPanel _done = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _fingerprint = new() { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _publicKey = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 86, FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 12, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6, 5, 6, 5),
        VerticalContentAlignment = VerticalAlignment.Top,
    };
    private readonly Button _primary;
    private readonly Button _cancel;
    private readonly string _actionLabel;
    private bool _pathEdited;
    private KeyGenResult? _result;

    private KeyGenWindow(Window owner, string actionLabel, string? hint)
    {
        Width = 560;
        SizeToContent = SizeToContent.Height;
        Owner = owner;
        _actionLabel = actionLabel;

        var root = new DockPanel();
        var footer = new Border { CornerRadius = new CornerRadius(0, 0, 10, 10), Padding = new Thickness(20, 12, 20, 12) };
        footer.SetResourceReference(Border.BackgroundProperty, "DialogFooter");
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        _cancel = new Button { Content = "Annuler", IsCancel = true, MinWidth = 90, Style = (Style)FindResource("SecondaryButton") };
        _primary = new Button { Content = "Générer la clé", IsDefault = true, MinWidth = 130, Margin = new Thickness(8, 0, 0, 0), Style = (Style)FindResource("PrimaryButton") };
        _primary.Click += (_, _) => { if (_result == null) Generate(); else DialogResult = true; };
        bar.Children.Add(_cancel);
        bar.Children.Add(_primary);
        footer.Child = bar;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var body = new StackPanel { Margin = new Thickness(20, 6, 20, 16) };

        // ---- formulaire ----
        _form.Children.Add(Label("Type de clé", top: 0));
        var types = new StackPanel { Orientation = Orientation.Horizontal };
        types.Children.Add(_ed);
        types.Children.Add(_rsa);
        _form.Children.Add(types);

        _form.Children.Add(Label("Fichier de la clé privée (la clé publique est enregistrée à côté, en .pub)"));
        var pathRow = new Grid();
        pathRow.ColumnDefinitions.Add(new ColumnDefinition());
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.Children.Add(_path);
        var browse = new Button { Content = "Parcourir…", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) => Browse();
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(browse);
        _form.Children.Add(pathRow);

        _form.Children.Add(Label("Commentaire (affiché sur le serveur pour reconnaître la clé)"));
        _form.Children.Add(_comment);

        var passGrid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        passGrid.ColumnDefinitions.Add(new ColumnDefinition());
        passGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        passGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var p1 = new StackPanel();
        p1.Children.Add(Label("Passphrase", top: 0));
        p1.Children.Add(_pass);
        var p2 = new StackPanel();
        p2.Children.Add(Label("Confirmation", top: 0));
        p2.Children.Add(_pass2);
        Grid.SetColumn(p2, 2);
        passGrid.Children.Add(p1);
        passGrid.Children.Add(p2);
        _form.Children.Add(passGrid);
        _form.Children.Add(Hint("Facultative mais recommandée : sans elle, toute personne qui copie le fichier peut se connecter à vos serveurs."));
        _error.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        _form.Children.Add(_error);
        body.Children.Add(_form);

        // ---- résultat ----
        var ok = new TextBlock { Text = "Clé générée", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        ok.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _done.Children.Add(ok);
        _done.Children.Add(_fingerprint);
        _done.Children.Add(Label("Clé publique (à ajouter dans ~/.ssh/authorized_keys sur le serveur)"));
        _done.Children.Add(_publicKey);
        var copy = new Button { Content = "Copier la clé publique", Style = (Style)FindResource("SecondaryButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetDataObject(_publicKey.Text, true); copy.Content = "Copiée ✓"; } catch { }
        };
        _done.Children.Add(copy);
        if (hint != null) _done.Children.Add(Hint(hint));
        body.Children.Add(_done);
        root.Children.Add(body);

        _comment.Text = SafeDefaultComment();
        _path.Text = SshKeyGen.SuggestPath(SshKeyType.Ed25519);
        _path.TextChanged += (_, _) => { if (_path.IsKeyboardFocusWithin) _pathEdited = true; };
        // le nom proposé suit le type de clé tant que l'utilisateur ne l'a pas changé
        _rsa.Checked += (_, _) => { if (!_pathEdited) _path.Text = SshKeyGen.SuggestPath(SshKeyType.Rsa4096); };
        _ed.Checked += (_, _) => { if (!_pathEdited && _path != null) _path.Text = SshKeyGen.SuggestPath(SshKeyType.Ed25519); };

        Content = root;
        DialogChrome.Apply(this, "Générer une clé SSH");
        Loaded += (_, _) => { _pass.Focus(); Keyboard.Focus(_pass); };
    }

    private static TextBlock Label(string text, double top = 12) => new() { Text = text, Margin = new Thickness(0, top, 0, 4), TextWrapping = TextWrapping.Wrap };

    private static TextBlock Hint(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return t;
    }

    private static string SafeDefaultComment()
    {
        var c = $"{Environment.UserName}@{Environment.MachineName}".ToLowerInvariant();
        return SshKeyGen.IsValidComment(c) ? c : "orbiter";
    }

    private void Browse()
    {
        var full = _path.Text.Trim();
        var dir = full.Length > 0 ? Path.GetDirectoryName(full) : null;
        var dlg = new SaveFileDialog
        {
            Title = "Enregistrer la clé privée",
            FileName = full.Length > 0 ? Path.GetFileName(full) : "id_ed25519",
            InitialDirectory = dir != null && Directory.Exists(dir) ? dir : null,
            Filter = "Clé privée OpenSSH|*.*",
            OverwritePrompt = false,
        };
        if (dlg.ShowDialog(this) == true) { _path.Text = dlg.FileName; _pathEdited = true; }
    }

    private void ShowError(string message)
    {
        _error.Text = message;
        _error.Visibility = Visibility.Visible;
    }

    private async void Generate()
    {
        var path = _path.Text.Trim();
        var comment = _comment.Text.Trim();
        if (path.Length == 0) { ShowError("Indiquez où enregistrer la clé."); return; }
        try { path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path)); }
        catch { ShowError("Chemin de fichier invalide."); return; }
        if (!SshKeyGen.IsValidComment(comment))
        {
            ShowError("Le commentaire ne peut contenir que des lettres sans accent, des chiffres, des espaces et @ . _ - + : , ( ) [ ].");
            return;
        }
        if (_pass.Password != _pass2.Password) { ShowError("Les deux passphrases ne sont pas identiques."); return; }
        if (File.Exists(path) || File.Exists(path + ".pub"))
        {
            if (!Dialogs.Confirm(this, "Remplacer la clé existante ?",
                    $"{path} existe déjà. Si vous la remplacez, les serveurs qui l'acceptaient refuseront cette nouvelle clé " +
                    "tant qu'elle n'y est pas installée.", "Remplacer", "Annuler", DialogKind.Danger, danger: true))
                return;
        }

        var type = _rsa.IsChecked == true ? SshKeyType.Rsa4096 : SshKeyType.Ed25519;
        var pass = _pass.Password.Length > 0 ? _pass.Password : null;
        _error.Visibility = Visibility.Collapsed;
        _form.IsEnabled = false;
        _primary.IsEnabled = false;
        _primary.Content = "Génération…";
        try
        {
            var key = await Task.Run(() => SshKeyGen.Generate(type, comment, pass));
            SshKeyGen.Save(key, path);
            _result = new KeyGenResult(path, key.PublicKeyLine, pass);
            _fingerprint.Text = $"{path}\n{key.Fingerprint}";
            _publicKey.Text = key.PublicKeyLine;
            _form.Visibility = Visibility.Collapsed;
            _done.Visibility = Visibility.Visible;
            _cancel.Content = "Fermer";
            _primary.Content = _actionLabel;
            _primary.IsEnabled = true;
        }
        catch (Exception ex)
        {
            _form.IsEnabled = true;
            _primary.IsEnabled = true;
            _primary.Content = "Générer la clé";
            ShowError("Génération impossible : " + ex.Message);
        }
    }

    /// <summary>
    /// Ouvre le générateur. Renvoie la clé si l'utilisateur termine par le bouton d'action ;
    /// les fichiers sont écrits dès la génération, même s'il ferme ensuite la fenêtre.
    /// </summary>
    public static KeyGenResult? Run(Window owner, string actionLabel, string? hint = null)
    {
        var w = new KeyGenWindow(owner, actionLabel, hint);
        return w.ShowDialog() == true ? w._result : null;
    }
}
